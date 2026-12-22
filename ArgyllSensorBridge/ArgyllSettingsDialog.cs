using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Modal dialog shown inside JVC AutoCal's workflow when the user clicks the dedicated ArgyllCMS button.
    /// Supports i1Display Pro, Calibrite Display Plus HL, ColorMunki, i1Pro2/3, SpyderX/X2, JETI, Klein, and any ArgyllCMS meter.
    /// </summary>
    public sealed class ArgyllSettingsDialog : Form
    {
        private const int LabelWidth = 120;
        private const int FieldWidth = 380;
        private const int SideWidth = 104;

        private const string ColorimeterNote =
            "Corrections are for colorimeters (i1Display Pro, Calibrite, SpyderX); pick the one for your projector. " +
            "Display type is only used when no correction is picked.";
        private const string SpectrometerNote =
            "This meter is a spectrometer (JETI, i1Pro, ColorMunki): it measures the light's spectrum directly, " +
            "so it doesn't use a correction or display type.";
        private const string KleinNote =
            "Klein meters take .ccmx correction matrices, not .ccss. Load one made for your projector, or leave None.";

        private readonly ArgyllConfig _initialConfig;
        private volatile SpotreadSession _activeTestSession;
        // Set when the dialog closes, so a Test Reading still putting up the white pattern doesn't go on to
        // start spotread (and hold the meter) with no dialog behind it.
        private readonly object _testLock = new object();
        private volatile bool _testCancelled;
        private Task _testTask;          // the running Test Reading, if any
        private bool _closeAfterTest;

        // Meter name for each port value ("0" = Auto, the meter on port 1), from the last scan
        private readonly System.Collections.Generic.Dictionary<string, string> _portNames =
            new System.Collections.Generic.Dictionary<string, string>();
        // The correction the user picked; kept while a meter that can't use it is selected
        private string _userCorrection = "";
        private bool _suppressCorrectionEvents;
        private Label _lblCorrNote;

        private ComboBox _cmbPort;
        private Button _btnRefreshMeters;
        private ComboBox _cmbMode;
        private ComboBox _cmbCorrection;
        private Button _btnBrowseCorrection;
        private ComboBox _cmbDisplayType;
        private ComboBox _cmbObserver;
        private Label _lblObserverNote;
        private string _replacedObserverNote;
        private bool _loadingConfig;
        private NumericUpDown _numYScale;
        private CheckBox _chkHighRes;
        private CheckBox _chkDisableAutoCal;
        private CheckBox _chkNonAdaptive;
        private CheckBox _chkEnableLog;
        private TextBox _txtExtraArgs;
        private TextBox _txtUnlock;
        private Label _lblStatus;

        private CheckBox _chkWhite;
        private ComboBox _cmbWhiteTarget;
        private NumericUpDown _numWhiteX;
        private NumericUpDown _numWhiteY;
        private Label _lblWhiteStatus;
        private Label _lblWhiteAbout;
        private TableLayoutPanel _whiteGrid;
        private Button _btnWhiteRemeasure;
        private bool _whiteRemeasure;
        private Button _btnWhiteReset;
        private GroupBox _moreBox;
        private FlowLayoutPanel _whiteActions;
        private Label _whiteActionsSpacer;
        private Label _lblWhiteX;
        private Label _lblWhiteY;
        private LinkLabel _lnkMore;
        private bool _suppressWhiteEvents;

        private Button _btnTest;
        private Button _btnOk;
        private Button _btnCancel;

        private bool _busy;

        public ArgyllConfig ResultConfig { get; private set; }

        private sealed class ComboItem
        {
            public string Text { get; }
            public string Value { get; }
            public ComboItem(string text, string value) { Text = text; Value = value; }
            public override string ToString() => Text;
        }

        public ArgyllSettingsDialog(ArgyllConfig initial)
        {
            _initialConfig = initial ?? new ArgyllConfig();
            Text = "ArgyllCMS Meter Setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.FromArgb(246, 248, 250);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            BuildUi();
            LoadFromConfig(_initialConfig);
            Shown += (s, e) => RefreshMetersAsync();
            FormClosing += (s, e) =>
            {
                SpotreadSession active;
                lock (_testLock)
                {
                    _testCancelled = true;
                    active = _activeTestSession;
                }
                active?.ForceStop();

                // A Test Reading still has the projector: it is putting up or taking down the white pattern and
                // switching laser dynamic control. Stay open until it has finished, so its cleanup can't run at the
                // same time as AutoCal's next screen setting the projector up for calibration.
                var test = _testTask;
                if (test != null && !test.IsCompleted)
                {
                    e.Cancel = true;
                    if (!_closeAfterTest)
                    {
                        _closeAfterTest = true;
                        SetStatus("Stopping the test reading...", Color.FromArgb(40, 90, 160));
                        _btnCancel.Enabled = false;
                        test.ContinueWith(_ =>
                        {
                            try { BeginInvoke((Action)Close); }
                            catch (InvalidOperationException) { /* already gone */ }
                        });
                    }
                }
            };
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Padding = new Padding(14, 12, 14, 12)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Header
            var hdr = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 50,
                BackColor = Color.FromArgb(24, 34, 52),
                Margin = new Padding(0, 0, 0, 10)
            };
            hdr.Controls.Add(new Label
            {
                Text = "ArgyllCMS Meter Settings",
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(12, 6)
            });
            hdr.Controls.Add(new Label
            {
                Text = "i1Display Pro, Calibrite, SpyderX, i1Pro, JETI, Klein and any other ArgyllCMS meter",
                ForeColor = Color.FromArgb(190, 206, 228),
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(13, 28)
            });
            root.Controls.Add(hdr);

            // Meter
            var meter = NewSection("Meter", out var meterGrid);
            _cmbPort = NewCombo();
            _btnRefreshMeters = NewSideButton("Refresh");
            _btnRefreshMeters.Click += (s, e) => RefreshMetersAsync();
            _cmbPort.SelectedIndexChanged += (s, e) => { ApplyMeterKind(); RefreshWhiteStatus(); };
            AddRow(meterGrid, "Meter", _cmbPort, _btnRefreshMeters);

            _cmbMode = NewCombo();
            _cmbMode.Items.AddRange(new object[]
            {
                new ComboItem("Projector", "p"),
                new ComboItem("Display / screen", "e"),
                new ComboItem("Ambient (reads lux, not cd/m²)", "a")
            });
            new ToolTip().SetToolTip(_cmbMode,
                "Projector: aim the meter at the screen (or the lens), the usual choice.\n" +
                "Display / screen: the meter against a screen; the same absolute readings.\n" +
                "Ambient: diffuser over the sensor, facing the projector. Only for Gamma calibration, since it measures\n" +
                "the projector, not the screen. White point correction is off. It reads lux, so AutoCal's brightness\n" +
                "numbers come out about π ÷ screen gain too high.");
            _cmbMode.SelectedIndexChanged += (s, e) => RefreshWhiteStatus();
            AddRow(meterGrid, "Reading mode", _cmbMode);
            root.Controls.Add(meter);

            // Correction
            var corr = NewSection("Correction", out var corrGrid);
            _cmbCorrection = NewCombo();
            _cmbCorrection.DropDownWidth = FieldWidth + 60;
            _cmbCorrection.SelectedIndexChanged += (s, e) =>
            {
                if (!_suppressCorrectionEvents && _cmbCorrection.Enabled)
                    _userCorrection = GetComboValue(_cmbCorrection, "");
                UpdateDisplayTypeEnabled();
                UpdateObserverNote();
                RefreshWhiteStatus();
            };
            _btnBrowseCorrection = NewSideButton("Load CCSS...");
            new ToolTip().SetToolTip(_btnBrowseCorrection, "Load a different .ccss (or .ccmx) correction file from your PC.");
            _btnBrowseCorrection.Click += BtnBrowseCorrection_Click;
            AddRow(corrGrid, "Correction", _cmbCorrection, _btnBrowseCorrection);

            _cmbDisplayType = NewCombo();
            _cmbDisplayType.Items.AddRange(new object[]
            {
                new ComboItem("Auto (meter default)", ""),
                new ComboItem("LCD / LCoS (non-refresh)", "l"),
                new ComboItem("CRT / DLP (refresh)", "c")
            });
            AddRow(corrGrid, "Display type", _cmbDisplayType);

            _lblCorrNote = new Label
            {
                Text = ColorimeterNote,
                AutoSize = true,
                MaximumSize = new Size(LabelWidth + FieldWidth, 0),
                ForeColor = Color.DimGray,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(3, 4, 3, 0)
            };
            corrGrid.Controls.Add(_lblCorrNote);
            corrGrid.SetColumnSpan(_lblCorrNote, 2);
            var openFolder = new LinkLabel
            {
                Text = "Open CCSS folder",
                AutoSize = true,
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(3, 4, 3, 0)
            };
            new ToolTip().SetToolTip(openFolder, "Opens the folder where the correction files are stored. Copy your own .ccss files there and they appear in the Correction list.");
            openFolder.LinkClicked += (s, e) => OpenCorrectionsFolder();
            corrGrid.Controls.Add(openFolder);
            root.Controls.Add(corr);

            // Observer: part of how the meter reads, so it sits with the correction.
            _cmbObserver = NewCombo();
            _cmbObserver.Items.AddRange(new object[]
            {
                new ComboItem("CIE 1931 2° (standard)", ArgyllConfig.Observer1931),
                new ComboItem("CIE 2015 2°", ArgyllConfig.Observer2015),
                new ComboItem("CIE 2015 10°", ArgyllConfig.Observer2015_10)
            });
            new ToolTip().SetToolTip(_cmbObserver,
                "CIE 1931 2°: the standard. Matches other people's meters and calibrations.\n" +
                "CIE 2015 2°: the meter reads with the newer CIE 2015 observer, which narrow-band (laser) light fools less\n" +
                "than 1931, mostly in white and blue.\n" +
                "CIE 2015 10°: the same with the large-field (10°) observer, which sees colors across a wider part of the eye.\n" +
                "With either 2015 observer, AutoCal gets the readings as that observer measures them, the way Calman and HCFR\n" +
                "use them: its targets (D65, BT.709) are reached in that observer's numbers.\n" +
                "Both need a recognized spectrometer, or a .ccss correction the meter accepts.");
            _cmbObserver.SelectedIndexChanged += (s, e) =>
            {
                if (!_loadingConfig) _replacedObserverNote = null;
                UpdateObserverNote();
                RefreshWhiteStatus();
            };
            AddRow(corrGrid, "Observer", _cmbObserver);
            _lblObserverNote = new Label
            {
                AutoSize = true,
                Visible = false,
                MaximumSize = new Size(LabelWidth + FieldWidth, 0),
                ForeColor = Color.DarkOrange,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(3, 0, 3, 4)
            };
            corrGrid.Controls.Add(_lblObserverNote);
            corrGrid.SetColumnSpan(_lblObserverNote, 3);

            root.Controls.Add(BuildWhiteTargetSection());

            // More options: rarely needed, hidden until asked for (or until one of them isn't at its default).
            _lnkMore = new LinkLabel
            {
                Text = "Show more options",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(2, 0, 2, 8)
            };
            _lnkMore.LinkClicked += (s, e) => SetMoreOptionsVisible(!_moreBox.Visible);
            root.Controls.Add(_lnkMore);

            _moreBox = NewSection("More options", out var advGrid);
            _moreBox.Visible = false;

            _numYScale = new NumericUpDown
            {
                DecimalPlaces = 2,
                Minimum = 0.01M,
                Maximum = 1000M,
                Increment = 0.1M,
                Value = 1.00M,
                Width = 80,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 3, 3, 3)
            };
            AddRow(advGrid, "Luminance scale", _numYScale);

            _txtUnlock = new TextBox { Dock = DockStyle.Fill, MinimumSize = new Size(FieldWidth, 0), Margin = new Padding(3, 3, 3, 0) };
            AddRow(advGrid, "Unlock code", _txtUnlock);
            var unlockHint = new Label
            {
                Text = "Only for locked meters, like the Calman C6. Paste the code here.",
                AutoSize = true,
                MaximumSize = new Size(FieldWidth, 0),
                ForeColor = Color.DimGray,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(3, 0, 3, 4)
            };
            AddRow(advGrid, "", unlockHint);

            var flags = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 2), WrapContents = true, MaximumSize = new Size(FieldWidth + 10, 0) };
            _chkHighRes = NewCheck("High-resolution spectral");
            _chkDisableAutoCal = NewCheck("Skip meter self-calibration");
            _chkNonAdaptive = NewCheck("Fixed integration time");
            _chkEnableLog = NewCheck("Debug log");
            flags.Controls.AddRange(new Control[] { _chkHighRes, _chkDisableAutoCal, _chkNonAdaptive, _chkEnableLog });
            AddRow(advGrid, "Options", flags);

            _txtExtraArgs = new TextBox { Dock = DockStyle.Fill, MinimumSize = new Size(FieldWidth, 0), Margin = new Padding(3, 3, 3, 3) };
            _txtExtraArgs.TextChanged += (s, e) => UpdateObserverNote();
            AddRow(advGrid, "Extra spotread args", _txtExtraArgs);
            root.Controls.Add(_moreBox);

            // Status
            _lblStatus = new Label
            {
                Text = "Scanning for connected meters...",
                AutoSize = true,
                MaximumSize = new Size(LabelWidth + FieldWidth + 120, 0),
                ForeColor = Color.FromArgb(40, 90, 160),
                Margin = new Padding(2, 4, 2, 8)
            };
            root.Controls.Add(_lblStatus);

            // Buttons
            var btnBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true, Margin = new Padding(0) };
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _btnTest = new Button { Text = "Test Reading", AutoSize = true, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0) };
            new ToolTip().SetToolTip(_btnTest, "Puts 100% white on the projector, takes one reading, then removes the pattern.");
            _btnTest.Click += BtnTest_Click;

            _btnOk = new Button
            {
                Text = "Connect Meter",
                BackColor = Color.FromArgb(24, 114, 210),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                AutoSize = true,
                Padding = new Padding(16, 4, 16, 4),
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnOk.FlatAppearance.BorderSize = 0;
            _btnOk.Click += BtnOk_Click;

            _btnCancel = new Button { Text = "Cancel", AutoSize = true, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(0), DialogResult = DialogResult.Cancel };

            btnBar.Controls.Add(_btnTest, 0, 0);
            btnBar.Controls.Add(_btnOk, 2, 0);
            btnBar.Controls.Add(_btnCancel, 3, 0);
            root.Controls.Add(btnBar);

            AcceptButton = _btnOk;
            CancelButton = _btnCancel;
            Controls.Add(root);
        }

        private static GroupBox NewSection(string title, out TableLayoutPanel grid)
        {
            var box = new GroupBox
            {
                Text = title,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10, 6, 10, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelWidth));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SideWidth));
            box.Controls.Add(grid);
            return box;
        }

        private static void AddRow(TableLayoutPanel grid, string label, Control field, Control side = null)
        {
            grid.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 4)
            });
            grid.Controls.Add(field);
            if (side != null)
                grid.Controls.Add(side);
            else
                grid.Controls.Add(new Label { AutoSize = true, Margin = new Padding(0) });
        }

        private static ComboBox NewCombo() => new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            MinimumSize = new Size(FieldWidth, 0),
            Margin = new Padding(3, 3, 3, 3)
        };

        private static Button NewSideButton(string text) => new Button
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(6, 2, 0, 2)
        };

        private static CheckBox NewCheck(string text) => new CheckBox
        {
            Text = text,
            AutoSize = true,
            Margin = new Padding(0, 2, 14, 2)
        };

        private void LoadFromConfig(ArgyllConfig cfg)
        {
            _loadingConfig = true;
            try { LoadFromConfigCore(cfg); }
            finally { _loadingConfig = false; }
            UpdateObserverNote();
            RefreshWhiteStatus();
        }

        private void LoadFromConfigCore(ArgyllConfig cfg)
        {
            _replacedObserverNote = string.IsNullOrEmpty(cfg.ReplacedObserver)
                ? null
                : "The saved observer \"" + cfg.ReplacedObserver + "\" is no longer offered, so CIE 1931 2° is selected.";
            // Until the first scan finishes, assume the saved meter is still on its saved port
            _portNames.Clear();
            _portNames[cfg.PortIndex.ToString(CultureInfo.InvariantCulture)] = cfg.MeterName ?? "";
            _userCorrection = cfg.ResolveCorrectionPath() ?? "";

            _cmbPort.Items.Clear();
            _cmbPort.Items.Add(new ComboItem("Auto (first meter found)", "0"));
            for (int i = 1; i <= 4; i++)
                _cmbPort.Items.Add(new ComboItem($"Port {i}", i.ToString(CultureInfo.InvariantCulture)));
            SelectComboValue(_cmbPort, cfg.PortIndex.ToString(CultureInfo.InvariantCulture));

            SelectComboValue(_cmbMode, cfg.MeasureMode ?? "p");
            SelectComboValue(_cmbDisplayType, cfg.DisplayType ?? "");
            SelectComboValue(_cmbObserver, ArgyllConfig.NormalizeObserver(cfg.Observer));

            ApplyMeterKind();

            _chkHighRes.Checked = cfg.HighRes;
            _chkDisableAutoCal.Checked = cfg.DisableAutoCal;
            _chkNonAdaptive.Checked = cfg.NonAdaptive;
            _chkEnableLog.Checked = cfg.EnableLog;
            _txtExtraArgs.Text = cfg.ExtraArgs ?? "";
            _txtUnlock.Text = cfg.UnlockCode ?? "";
            if (cfg.YScale >= 0.01 && cfg.YScale <= 1000)
                _numYScale.Value = (decimal)cfg.YScale;

            _suppressWhiteEvents = true;
            try
            {
                _chkWhite.Checked = cfg.WhiteTargetEnabled;
                _whiteRemeasure = cfg.WhiteTargetRemeasure;
                bool d65 = !string.IsNullOrEmpty(WhiteTarget.TargetName(cfg.WhiteTargetX, cfg.WhiteTargetY));
                _numWhiteX.Value = ClampWhite(d65 ? WhiteCorrection.D65X : cfg.WhiteTargetX);
                _numWhiteY.Value = ClampWhite(d65 ? WhiteCorrection.D65Y : cfg.WhiteTargetY);
                _cmbWhiteTarget.SelectedIndex = d65 ? 0 : 1;
            }
            finally
            {
                _suppressWhiteEvents = false;
            }

            // Show the hidden options when one of them was changed, so nothing set there goes unseen.
            SetMoreOptionsVisible(cfg.HighRes || cfg.DisableAutoCal || cfg.NonAdaptive || !cfg.EnableLog ||
                                  !string.IsNullOrWhiteSpace(cfg.ExtraArgs) || !string.IsNullOrWhiteSpace(cfg.UnlockCode) ||
                                  Math.Abs(cfg.YScale - 1.0) > 1e-9);
        }

        private void SetMoreOptionsVisible(bool visible)
        {
            if (_moreBox == null) return;
            _moreBox.Visible = visible;
            _lnkMore.Text = visible ? "Hide more options" : "Show more options";
        }

        private string CurrentMeterName() =>
            _portNames.TryGetValue(GetComboValue(_cmbPort, "0"), out var name) ? name ?? "" : "";

        private MeterKind CurrentMeterKind() => MeterKinds.Classify(CurrentMeterName());

        /// <summary>
        /// Fits the Correction section to the selected meter: spectrometers get no correction or display type,
        /// Klein meters only .ccmx files. The user's own pick is kept and comes back for a meter that can use it.
        /// </summary>
        private void ApplyMeterKind()
        {
            if (_lblCorrNote == null) return;
            var kind = CurrentMeterKind();
            bool usesUserCorrection = MeterKinds.UsesCorrection(kind, _userCorrection);

            _suppressCorrectionEvents = true;
            try
            {
                _cmbCorrection.Items.Clear();
                _cmbCorrection.Items.Add(new ComboItem("None", ""));
                foreach (var p in CorrectionLibrary.GetPresets())
                    if (kind != MeterKind.Klein || MeterKinds.UsesCorrection(kind, p.Path))
                        _cmbCorrection.Items.Add(new ComboItem(p.DisplayName, p.Path));

                if (usesUserCorrection && !HasComboValue(_cmbCorrection, _userCorrection))
                    _cmbCorrection.Items.Add(new ComboItem(Path.GetFileName(_userCorrection) + " (loaded file)", _userCorrection));

                SelectComboValue(_cmbCorrection, usesUserCorrection ? _userCorrection : "");
            }
            finally
            {
                _suppressCorrectionEvents = false;
            }

            bool spectro = kind == MeterKind.Spectrometer;
            _cmbCorrection.Enabled = !spectro;
            _btnBrowseCorrection.Enabled = !spectro;
            _btnBrowseCorrection.Text = kind == MeterKind.Klein ? "Load CCMX..." : "Load CCSS...";
            _lblCorrNote.Text = spectro ? SpectrometerNote : kind == MeterKind.Klein ? KleinNote : ColorimeterNote;
            UpdateDisplayTypeEnabled();
            UpdateObserverNote();
        }

        /// <summary>
        /// Says under the Observer list how to set AutoCal's white with a 2015 observer, and when the setting
        /// won't take effect as picked: the 2015 observer without a spectrometer or .ccss, a -Q typed into the extra
        /// arguments, or a saved observer that was replaced.
        /// </summary>
        private void UpdateObserverNote()
        {
            if (_lblObserverNote == null || _cmbObserver == null || _loadingConfig) return;
            var notes = new System.Collections.Generic.List<string>();
            if (_replacedObserverNote != null)
                notes.Add(_replacedObserverNote);
            if (ArgyllConfig.Is2015Observer(GetComboValue(_cmbObserver, ArgyllConfig.Observer1931)))
            {
                var kind = CurrentMeterKind();
                var corr = GetComboValue(_cmbCorrection, "");
                if (!ArgyllConfig.ObserverCanChange(kind, MeterKinds.UsesCorrection(kind, corr) ? corr : null))
                    notes.Add(kind == MeterKind.Klein ? SpotreadSession.ObserverKleinNote : SpotreadSession.ObserverNotUsedNote);
                else
                    notes.Add(WhitePointNote);
            }
            ArgyllConfig.StripObserverArg(_txtExtraArgs?.Text, out bool hasQ);
            if (hasQ)
                notes.Add(SpotreadSession.ExtraObserverNote);
            _lblObserverNote.Text = string.Join("\n", notes);
            _lblObserverNote.Visible = notes.Count > 0;
        }

        /// <summary>
        /// Says what a 2015 observer means for AutoCal's targets: readings are used as that observer measures them, so
        /// the targets are reached in its numbers, and a custom white is entered in its numbers too.
        /// </summary>
        internal const string WhitePointNote =
            "AutoCal gets the readings as this observer measures them, so its targets (D65 at x 0.3127, y 0.3290, and " +
            "BT.709) are reached in this observer's numbers. HCFR or Calman set to the same observer show them on target. " +
            "For a different white, enter it in Create Profile in this observer's numbers.";

        private void UpdateDisplayTypeEnabled()
        {
            _cmbDisplayType.Enabled = MeterKinds.UsesDisplayType(CurrentMeterKind()) &&
                                      string.IsNullOrEmpty(GetComboValue(_cmbCorrection, ""));
        }

        private ArgyllConfig BuildConfig()
        {
            int.TryParse(GetComboValue(_cmbPort, "0"), out int portIdx);
            return new ArgyllConfig
            {
                Enabled = true,
                SpotreadPath = string.IsNullOrWhiteSpace(_initialConfig.SpotreadPath)
                    ? @"ArgyllCMS\spotread.exe"
                    : _initialConfig.SpotreadPath,
                MeasureMode = GetComboValue(_cmbMode, "p"),
                DisplayType = GetComboValue(_cmbDisplayType, ""),
                CorrectionFile = _userCorrection ?? "",
                MeterName = CurrentMeterName(),
                Observer = GetComboValue(_cmbObserver, ArgyllConfig.Observer1931),
                HighRes = _chkHighRes.Checked,
                DisableAutoCal = _chkDisableAutoCal.Checked,
                NonAdaptive = _chkNonAdaptive.Checked,
                PortIndex = portIdx,
                ExtraArgs = _txtExtraArgs.Text.Trim(),
                UnlockCode = _txtUnlock.Text.Trim(),
                YScale = (double)_numYScale.Value,
                TimeoutMs = _initialConfig.TimeoutMs > 0 ? _initialConfig.TimeoutMs : 30000,
                EnableLog = _chkEnableLog.Checked,
                WhiteTargetEnabled = _chkWhite.Checked,
                WhiteTargetX = (double)_numWhiteX.Value,
                WhiteTargetY = (double)_numWhiteY.Value,
                WhiteTargetRemeasure = _whiteRemeasure
            };
        }

        // ---------- White target ----------

        private GroupBox BuildWhiteTargetSection()
        {
            var box = NewSection("White point", out var grid);
            _whiteGrid = grid;

            _lblWhiteAbout = new Label
            {
                Text = "AutoCal doesn't always hit its white point, and it misses by about the same amount every time. " +
                       "Turn this on and run AutoCal once (a Color-only calibration is enough), then click Save " +
                       "when it finishes. Every calibration after that is adjusted so it lands on the target.\n\n" +
                       "To aim for a different white, pick Custom and enter its x and y. Either way this moves the white " +
                       "for every Color Temp setting in the calibrated picture mode, not just a custom profile.",
                AutoSize = true,
                MaximumSize = new Size(LabelWidth + FieldWidth + SideWidth, 0),
                ForeColor = Color.DimGray,
                Margin = new Padding(3, 2, 3, 6)
            };
            grid.Controls.Add(_lblWhiteAbout);
            grid.SetColumnSpan(_lblWhiteAbout, 3);

            _chkWhite = NewCheck("Correct AutoCal's white point");
            _chkWhite.CheckedChanged += (s, e) => RefreshWhiteStatus();
            AddRow(grid, "Correction", _chkWhite);
            AddRow(grid, "Target", BuildWhiteTargetPicker());

            _lblWhiteStatus = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(LabelWidth + FieldWidth + SideWidth, 0),
                ForeColor = Color.FromArgb(70, 70, 70),
                Margin = new Padding(3, 2, 3, 6)
            };
            grid.Controls.Add(_lblWhiteStatus);
            grid.SetColumnSpan(_lblWhiteStatus, 3);

            _btnWhiteRemeasure = new Button { AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            new ToolTip().SetToolTip(_btnWhiteRemeasure,
                "Measure the miss again on the next calibration, e.g. after many laser hours or a lens or firmware change.");
            _btnWhiteRemeasure.Click += (s, e) => { _whiteRemeasure = !_whiteRemeasure; RefreshWhiteStatus(); };
            _btnWhiteReset = new Button { Text = "Reset...", AutoSize = true, Margin = new Padding(0) };
            new ToolTip().SetToolTip(_btnWhiteReset, "Deletes the saved correction.");
            _btnWhiteReset.Click += (s, e) => ResetWhiteCorrection();
            _whiteActions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _whiteActions.Controls.Add(_btnWhiteRemeasure);
            _whiteActions.Controls.Add(_btnWhiteReset);
            _whiteActionsSpacer = new Label { AutoSize = true, Margin = new Padding(0) };
            grid.Controls.Add(_whiteActionsSpacer);
            grid.Controls.Add(_whiteActions);
            grid.SetColumnSpan(_whiteActions, 2);
            return box;
        }

        /// <summary>The target white (D65 or custom x, y), shown under More options.</summary>
        private Control BuildWhiteTargetPicker()
        {
            _cmbWhiteTarget = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 190,
                Margin = new Padding(0, 3, 10, 3)
            };
            _cmbWhiteTarget.Items.AddRange(new object[] { "D65 (x 0.3127, y 0.3290)", "Custom x, y" });
            _numWhiteX = NewWhiteNumber();
            _numWhiteY = NewWhiteNumber();
            _cmbWhiteTarget.SelectedIndexChanged += (s, e) =>
            {
                if (_cmbWhiteTarget.SelectedIndex == 0)
                {
                    _suppressWhiteEvents = true;
                    try
                    {
                        _numWhiteX.Value = (decimal)WhiteCorrection.D65X;
                        _numWhiteY.Value = (decimal)WhiteCorrection.D65Y;
                    }
                    finally { _suppressWhiteEvents = false; }
                }
                RefreshWhiteStatus();
            };
            _numWhiteX.ValueChanged += (s, e) => RefreshWhiteStatus();
            _numWhiteY.ValueChanged += (s, e) => RefreshWhiteStatus();
            new ToolTip().SetToolTip(_cmbWhiteTarget, "The white AutoCal should land on. D65 is the standard for SDR and HDR video.");
            var target = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _lblWhiteX = new Label { Text = "x", AutoSize = true, Margin = new Padding(0, 6, 3, 0) };
            _lblWhiteY = new Label { Text = "y", AutoSize = true, Margin = new Padding(8, 6, 3, 0) };
            target.Controls.Add(_cmbWhiteTarget);
            target.Controls.Add(_lblWhiteX);
            target.Controls.Add(_numWhiteX);
            target.Controls.Add(_lblWhiteY);
            target.Controls.Add(_numWhiteY);
            return target;
        }

        private static NumericUpDown NewWhiteNumber() => new NumericUpDown
        {
            DecimalPlaces = 4,
            Minimum = 0.2000M,
            Maximum = 0.5000M,
            Increment = 0.0005M,
            Width = 72,
            Margin = new Padding(0, 3, 0, 3)
        };

        private static decimal ClampWhite(double v)
        {
            var d = (decimal)Math.Round(v, 4);
            return d < 0.2000M ? 0.2000M : d > 0.5000M ? 0.5000M : d;
        }

        /// <summary>The picks the saved corrections are looked up by: projector, meter, correction file, observer, Color Temp.</summary>
        private sealed class WhiteLookup
        {
            public string Serial, Meter, Correction, Observer, ColorTemp;
        }

        private WhiteLookup WhiteKey() => new WhiteLookup
        {
            Serial = WhiteTarget.ProjectorSerial(),
            Meter = CurrentMeterName(),
            Correction = WhiteCorrection.FileNameOf(_userCorrection),
            Observer = ArgyllConfig.NormalizeObserver(GetComboValue(_cmbObserver, ArgyllConfig.Observer1931)),
            ColorTemp = WhiteTarget.PictureSetting("colorTemp")
        };

        private void RefreshWhiteStatus()
        {
            if (_lblWhiteStatus == null || _suppressWhiteEvents || _loadingConfig) return;
            // Ambient measures the projector, not the screen's white. The picks stay as they are for the other modes.
            bool ambient = GetComboValue(_cmbMode, "p") == "a";
            foreach (Control c in _whiteGrid.Controls)
                if (c != _lblWhiteStatus)
                    c.Enabled = !ambient;
            bool on = _chkWhite.Checked && !ambient;
            bool custom = _cmbWhiteTarget.SelectedIndex == 1;
            _cmbWhiteTarget.Enabled = on;
            _numWhiteX.Enabled = _numWhiteY.Enabled = on && custom;
            _numWhiteX.Visible = _numWhiteY.Visible = _lblWhiteX.Visible = _lblWhiteY.Visible = custom;

            var tx = (double)_numWhiteX.Value;
            var ty = (double)_numWhiteY.Value;
            var target = custom ? string.Format(CultureInfo.InvariantCulture, "x {0:0.0000}, y {1:0.0000}", tx, ty) : "D65";

            var key = WhiteKey();
            var saved = WhiteCorrectionStore.Find(key.Serial, key.Meter, key.Correction, key.Observer);
            var problem = saved?.Problem(tx, ty);
            bool usable = saved != null && problem == null;

            _btnWhiteReset.Visible = on && saved != null;
            _btnWhiteRemeasure.Visible = on && usable;
            _btnWhiteRemeasure.Text = _whiteRemeasure ? "Use the saved correction" : "Measure again";
            _whiteActions.Visible = _whiteActionsSpacer.Visible = _btnWhiteReset.Visible || _btnWhiteRemeasure.Visible;

            string text;
            if (ambient)
                text = "Off in Ambient. Your settings are kept for Projector.";
            else if (!on)
                text = "Off.";
            else if (saved == null)
                text = "Not set up yet: run AutoCal once and click Save when it finishes.";
            else if (problem != null)
                text = "The saved correction can't reach " + target + ". The next calibration measures a new one; " +
                       "click Save when it finishes.";
            else if (_whiteRemeasure)
                text = "The next calibration measures the miss again; click Save when it finishes.";
            else
            {
                text = "Ready. Correction measured " + saved.Updated + ".";
                if (saved.LastCheck != null && saved.LastCheck.Length == 2)
                {
                    var miss = WhiteCorrection.Miss(saved.LastCheck[0], saved.LastCheck[1], tx, ty);
                    text += miss <= WhiteCorrection.GoodEnough
                        ? " The last calibration landed on target."
                        : string.Format(CultureInfo.InvariantCulture,
                            " The last calibration landed {0:0.0000} off; the next one offers to refine it.", miss);
                }
            }
            _lblWhiteStatus.Text = text;

            var detail = "Saved per projector, meter, correction file and observer.\nNow: " +
                         DescribeWhiteKey(key.Meter, key.Correction, null) + ".";
            if (saved != null)
                detail += string.Format(CultureInfo.InvariantCulture,
                    "\nAutoCal's own white (what the correction cancels): x {0:0.0000}, y {1:0.0000}, about {2:0} K.",
                    saved.LandingX, saved.LandingY, WhiteCorrection.Cct(saved.LandingX, saved.LandingY));
            new ToolTip().SetToolTip(_lblWhiteStatus, detail);
        }

        private static string DescribeWhiteKey(string meter, string correction, string colorTemp)
        {
            var m = string.IsNullOrEmpty(meter) ? "this meter" : meter;
            var c = string.IsNullOrEmpty(correction) ? "no correction file" : correction;
            var t = string.IsNullOrEmpty(colorTemp) ? "" : " at Color Temp. " + colorTemp;
            return m + " with " + c + t;
        }

        private void ResetWhiteCorrection()
        {
            var key = WhiteKey();
            if (!Prompt.Confirm(this, "White Point", "Delete the saved white correction?",
                    "The next calibration measures AutoCal's white again.", "Delete"))
                return;
            try
            {
                WhiteCorrectionStore.Remove(key.Serial, key.Meter, key.Correction, key.Observer);
            }
            catch (Exception ex)
            {
                Prompt.Tell(this, "White Point", "Couldn't delete the white correction", ex.Message, PromptIcon.Error);
            }
            RefreshWhiteStatus();
        }

        // spotread lists meters as e.g. "hid:/31 (X-Rite i1 DisplayPro, ColorMunki Display)" or
        // "COM3 (JETI specbos 1211)"; show the name.
        private static string FriendlyMeterName(DetectedMeter d)
        {
            var name = MeterKinds.NameFromDescription(d.Description) ?? d.Description ?? "Meter";
            return $"{name} (port {d.PortIndex})";
        }

        // USB meters, plus serial-port meters spotread identified (JETI, Klein); a bare "COM3" is just a port.
        private static bool IsMeter(DetectedMeter d) =>
            !d.IsSerialPort || MeterKinds.NameFromDescription(d.Description) != null;

        private async void RefreshMetersAsync()
        {
            if (_busy) return;
            var spotread = _initialConfig.ResolveSpotreadPath();
            if (!File.Exists(spotread))
            {
                SetStatus("spotread.exe not found at " + spotread + ". Re-run JVC AutoCal Betterer Patch to install ArgyllCMS.", Color.Firebrick);
                return;
            }

            SetBusy(true);
            SetStatus("Scanning for connected meters...", Color.FromArgb(40, 90, 160));
            try
            {
                string prevVal = GetComboValue(_cmbPort, "0");
                string prevName = _portNames.TryGetValue(prevVal, out var pn) ? pn : "";
                var devices = await Task.Run(() => SpotreadSession.DetectDevices(spotread, out _));

                if (IsDisposed) return;

                var meters = devices.Where(IsMeter).ToList();
                var otherPorts = devices.Where(d => !IsMeter(d)).ToList();

                _portNames.Clear();
                foreach (var d in devices)
                    _portNames[d.PortIndex.ToString(CultureInfo.InvariantCulture)] = MeterKinds.NameFromDescription(d.Description) ?? "";
                // Auto means spotread's default, port 1
                _portNames["0"] = _portNames.TryGetValue("1", out var first) ? first : "";

                _cmbPort.Items.Clear();
                _cmbPort.Items.Add(new ComboItem("Auto (first meter found)", "0"));
                foreach (var d in meters)
                    _cmbPort.Items.Add(new ComboItem(FriendlyMeterName(d), d.PortIndex.ToString(CultureInfo.InvariantCulture)));
                foreach (var d in otherPorts)
                    _cmbPort.Items.Add(new ComboItem($"{d.Description} (serial port {d.PortIndex})", d.PortIndex.ToString(CultureInfo.InvariantCulture)));

                SelectComboValue(_cmbPort, prevVal);
                if (meters.Count > 0 && prevVal == "0")
                    SelectComboValue(_cmbPort, meters[0].PortIndex.ToString(CultureInfo.InvariantCulture));
                // spotread numbers ports in the order it finds them, so another meter or a USB-serial adapter can move
                // the saved meter to a different number: follow the meter by name, not by its old number.
                else if (prevVal != "0" && prevName.Length > 0 &&
                         !string.Equals(_portNames.TryGetValue(prevVal, out var nowName) ? nowName : "", prevName, StringComparison.Ordinal))
                {
                    var same = meters.FirstOrDefault(d => string.Equals(MeterKinds.NameFromDescription(d.Description), prevName, StringComparison.Ordinal));
                    if (same != null)
                        SelectComboValue(_cmbPort, same.PortIndex.ToString(CultureInfo.InvariantCulture));
                }
                ApplyMeterKind();

                if (meters.Count > 0)
                    SetStatus(meters.Count == 1
                        ? "Found " + FriendlyMeterName(meters[0]) + "."
                        : $"Found {meters.Count} meters.", Color.DarkGreen);
                else if (otherPorts.Count > 0)
                    SetStatus("No meter identified. A JETI or Klein meter shows up as a COM port once its FTDI serial driver is installed; " +
                              "pick its serial port, or plug in your meter and click Refresh.", Color.DarkOrange);
                else
                    SetStatus("No meter found. Plug in your meter and click Refresh.", Color.DarkOrange);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    SetStatus("Meter scan error: " + ex.Message, Color.Firebrick);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private void BtnBrowseCorrection_Click(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                bool klein = CurrentMeterKind() == MeterKind.Klein;
                dlg.Title = klein ? "Load a CCMX correction file" : "Load a CCSS correction file";
                dlg.Filter = klein
                    ? "Correction matrices (*.ccmx)|*.ccmx"
                    : "Meter corrections (*.ccss;*.ccmx)|*.ccss;*.ccmx|All files (*.*)|*.*";
                var current = GetComboValue(_cmbCorrection, "");
                var dir = string.IsNullOrEmpty(current) ? CorrectionLibrary.GetFolder() : Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    dlg.InitialDirectory = dir;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _userCorrection = dlg.FileName;
                    ApplyMeterKind();
                }
            }
        }

        private void OpenCorrectionsFolder()
        {
            try
            {
                var dir = CorrectionLibrary.GetFolder();
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                SetStatus("Could not open the corrections folder: " + ex.Message, Color.Firebrick);
            }
        }

        /// <summary>False, after saying so, if what's in the Unlock code box can't be one.</summary>
        private bool CheckUnlockCode()
        {
            if (ArgyllConfig.TryParseUnlockCode(_txtUnlock.Text, out _)) return true;
            SetMoreOptionsVisible(true);
            Prompt.Tell(this, "Unlock Code", "Check the unlock code",
                "It should be 16 characters, or two groups of 8, using only 0-9 and A-F. Spaces, commas, brackets and 0x are fine.",
                PromptIcon.Warning);
            _txtUnlock.Focus();
            _txtUnlock.SelectAll();
            return false;
        }

        private async void BtnTest_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            if (!CheckUnlockCode()) return;
            var cfg = BuildConfig();
            if (!File.Exists(cfg.ResolveSpotreadPath()))
            {
                Prompt.Tell(this, "ArgyllCMS", "Can't find ArgyllCMS",
                    "spotread.exe isn't at " + cfg.ResolveSpotreadPath() + ". Run the patcher again to reinstall it.", PromptIcon.Error);
                return;
            }

            SetBusy(true);
            SetStatus("Putting 100% white on the projector...", Color.FromArgb(40, 90, 160));
            try
            {
                SpotreadReading reading = null;
                string err = null;
                bool showedWhite = false;
                string whyNoWhite = null;
                SpotreadFallbacks learned = null;
                string switchedMode = null;
                string[] notes = new string[0];
                await (_testTask = Task.Run(() =>
                {
                    try
                    {
                        showedWhite = ProjectorPattern.ShowWhite(out whyNoWhite);
                        if (_testCancelled) return; // closed while the pattern went up: clean up straight away
                        if (showedWhite)
                            System.Threading.Thread.Sleep(1500); // let the pattern and laser settle
                        var msg = showedWhite
                            ? "Reading 100% white..."
                            : "Taking a reading of whatever is on screen (" + whyNoWhite + ")...";
                        try { BeginInvoke((Action)(() => SetStatus(msg, Color.FromArgb(40, 90, 160)))); }
                        catch (InvalidOperationException) { /* dialog closed */ }

                        using (var s = new SpotreadSession(cfg))
                        {
                            lock (_testLock)
                            {
                                if (_testCancelled) return;
                                _activeTestSession = s;
                            }
                            try
                            {
                                if (!s.Start()) { err = s.LastError; return; }
                                if (!s.TakeReading(out reading)) err = s.LastError;
                            }
                            finally
                            {
                                _activeTestSession = null;
                                learned = s.Fallbacks;
                                switchedMode = s.SwitchedToMode;
                                notes = s.AdjustmentNotes.ToArray();
                            }
                        }
                    }
                    finally
                    {
                        if (showedWhite)
                            ProjectorPattern.Clear();
                    }
                }));

                if (IsDisposed) return;

                // Save AutoCal a failed start each time: set what spotread refused to what it accepted.
                ApplyLearnedFallbacks(learned);
                // The user switched modes to match the diffuser.
                if (switchedMode != null)
                    SelectComboValue(_cmbMode, switchedMode);
                var noteText = notes.Length > 0
                    ? "\n" + string.Join("\n", notes) + (learned != null && learned.ChangesSettings ? " Settings updated to match." : "")
                    : "";

                if (reading != null)
                {
                    var what = showedWhite ? "100% white" : "Test OK";
                    var observerText = reading.Observer != null
                        ? $"\nRead with the CIE 2015 {(reading.Observer == ArgyllConfig.Observer2015_10 ? "10°" : "2°")} observer; AutoCal gets these values as they are."
                        : "";
                    SetStatus($"{what}: {reading.Y:F2} cd/m², xy {reading.ChromaticityX:F4}, {reading.ChromaticityY:F4}  (XYZ {reading.X:F3}, {reading.Y:F3}, {reading.Z:F3}){observerText}{noteText}", Color.DarkGreen);
                }
                else
                {
                    SetStatus("Test reading failed." + noteText, Color.Firebrick);
                    if (!ArgyllBridge.TellLocked(this, err, cfg))
                        Prompt.Tell(this, "Test Reading", "The test reading failed", ArgyllBridge.Shorten(err, 600), PromptIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                // async void: an escaping exception would take AutoCal down with it
                SetStatus("Test reading error: " + ex.Message, Color.Firebrick);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private void ApplyLearnedFallbacks(SpotreadFallbacks learned)
        {
            if (learned == null) return;
            if (learned.UseDisplayMode && GetComboValue(_cmbMode, "p") == "p")
                SelectComboValue(_cmbMode, "e");
            if (learned.DropCorrection)
            {
                _userCorrection = "";
                ApplyMeterKind();
            }
            if (learned.DropDisplayType)
                SelectComboValue(_cmbDisplayType, "");
            if (learned.ObserverUnavailable)
                SelectComboValue(_cmbObserver, ArgyllConfig.Observer1931);
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            if (!CheckUnlockCode()) return;

            // Calibration Type can only be changed from AutoCal's main menu, so it's settled by now.
            if (GetComboValue(_cmbMode, "p") == "a" && SpotreadSession.AutoCalRunsColorStage())
            {
                if (!Prompt.Confirm(this, "Reading Mode", "Ambient can't calibrate Color",
                        "Switch to Projector to measure the screen. To use Ambient, set Calibration Type to Gamma in " +
                        "AutoCal's Settings first.", "Switch to Projector", PromptIcon.Warning))
                    return;
                SelectComboValue(_cmbMode, "p");
            }

            var cfg = BuildConfig();
            var spotread = cfg.ResolveSpotreadPath();
            if (!File.Exists(spotread))
            {
                ArgyllBridge.TellNoArgyll(this, spotread);
                return;
            }
            // Only a correction the picked meter will be given must exist. A spectrometer (or a Klein with a .ccss)
            // ignores it, and its correction controls are greyed out, so the user couldn't clear it anyway.
            var corr = cfg.ResolveCorrectionPath();
            if (MeterKinds.UsesCorrection(CurrentMeterKind(), corr) && !File.Exists(corr))
            {
                Prompt.Tell(this, "Correction", "Can't find the selected correction",
                    "It isn't at " + corr + ". Pick another one.", PromptIcon.Warning);
                return;
            }

            try { cfg.SaveUserConfig(); } catch { }
            ResultConfig = cfg;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void SetStatus(string text, Color color)
        {
            if (IsDisposed) return;
            _lblStatus.Text = text;
            _lblStatus.ForeColor = color;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnTest.Enabled = !busy;
            _btnOk.Enabled = !busy;
            _btnRefreshMeters.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        private static bool HasComboValue(ComboBox cmb, string val) =>
            cmb.Items.OfType<ComboItem>().Any(i => string.Equals(i.Value, val, StringComparison.OrdinalIgnoreCase));

        private static void SelectComboValue(ComboBox cmb, string val)
        {
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                if (cmb.Items[i] is ComboItem item && string.Equals(item.Value, val, StringComparison.OrdinalIgnoreCase))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private static string GetComboValue(ComboBox cmb, string fallback = "")
        {
            return (cmb.SelectedItem as ComboItem)?.Value ?? fallback;
        }
    }
}
