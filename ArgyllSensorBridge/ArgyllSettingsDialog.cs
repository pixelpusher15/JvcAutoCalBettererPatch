using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Modal dialog shown inside JVC AutoCal's workflow when the user clicks the dedicated ArgyllCMS button.
    /// Supports i1Display Pro, Calibrite Display Plus HL, ColorMunki, i1Pro2/3, SpyderX/X2, and any ArgyllCMS meter.
    /// </summary>
    public sealed class ArgyllSettingsDialog : Form
    {
        private readonly ArgyllConfig _initialConfig;
        private volatile SpotreadSession _activeTestSession;

        private ComboBox _cmbPort;
        private Button _btnRefreshMeters;
        private ComboBox _cmbMode;
        private ComboBox _cmbObserver;
        private TextBox _txtCorrection;
        private Button _btnBrowseCorrection;
        private Button _btnClearCorrection;
        private ComboBox _cmbDisplayType;
        private CheckBox _chkHighRes;
        private CheckBox _chkDisableAutoCal;
        private CheckBox _chkNonAdaptive;
        private CheckBox _chkEnableLog;
        private TextBox _txtExtraArgs;
        private NumericUpDown _numYScale;
        private Label _lblStatus;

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
            ClientSize = new Size(645, 470);
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.FromArgb(246, 248, 250);

            BuildUi();
            LoadFromConfig(_initialConfig);
            Shown += (s, e) => RefreshMetersAsync();
            FormClosing += (s, e) => _activeTestSession?.ForceStop();
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(14, 10, 14, 12)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Header
            var hdr = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 50,
                BackColor = Color.FromArgb(24, 34, 52),
                Margin = new Padding(0, 0, 0, 8)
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
                Text = "Supports i1Display Pro, Calibrite, ColorMunki, i1Pro2/3, SpyderX/X2, and all ArgyllCMS instruments",
                ForeColor = Color.FromArgb(190, 206, 228),
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(13, 28)
            });
            root.Controls.Add(hdr, 0, 0);

            // Settings grid
            var grp = new GroupBox
            {
                Text = "Instrument && Calibration Options (spotread)",
                Dock = DockStyle.Fill,
                Padding = new Padding(10, 8, 10, 8)
            };

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

            int r = 0;

            // Row 0: Instrument Port + Refresh
            grid.Controls.Add(MakeLabel("Instrument (-c):"), 0, r);
            _cmbPort = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            grid.Controls.Add(_cmbPort, 1, r);
            grid.SetColumnSpan(_cmbPort, 2);
            _btnRefreshMeters = new Button { Text = "Refresh Meters", AutoSize = true, Anchor = AnchorStyles.Right, Padding = new Padding(6, 1, 6, 1) };
            _btnRefreshMeters.Click += (s, e) => RefreshMetersAsync();
            grid.Controls.Add(_btnRefreshMeters, 3, r);
            r++;

            // Row 1: Measurement Mode + Observer
            grid.Controls.Add(MakeLabel("Mode:"), 0, r);
            _cmbMode = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbMode.Items.AddRange(new object[]
            {
                new ComboItem("Emissive / Screen (-e) [Recommended for 10% window]", "e"),
                new ComboItem("Projector / Telephoto (-p)", "p"),
                new ComboItem("Ambient / Facing Lens (-a)", "a")
            });
            grid.Controls.Add(_cmbMode, 1, r);

            grid.Controls.Add(MakeLabel("Observer (-Q):"), 2, r);
            _cmbObserver = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbObserver.Items.AddRange(new object[]
            {
                new ComboItem("CIE 1931 2° (Default)", "1931_2"),
                new ComboItem("CIE 1964 10°", "1964_10"),
                new ComboItem("CIE 2015 2°", "2015_2"),
                new ComboItem("CIE 2015 10°", "2015_10"),
                new ComboItem("Stiles & Burch 1955 2°", "1955_2"),
                new ComboItem("Judd & Vos 1978 2°", "1978_2")
            });
            grid.Controls.Add(_cmbObserver, 3, r);
            r++;

            // Row 2: Correction (.ccss / .ccmx)
            grid.Controls.Add(MakeLabel("Correction (-X):"), 0, r);
            var corrPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, Margin = new Padding(0) };
            corrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            corrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            corrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _txtCorrection = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 4, 2) };
            _txtCorrection.TextChanged += (s, e) => _cmbDisplayType.Enabled = string.IsNullOrWhiteSpace(_txtCorrection.Text);
            _btnBrowseCorrection = new Button { Text = "Browse...", AutoSize = true, Padding = new Padding(5, 1, 5, 1) };
            _btnBrowseCorrection.Click += BtnBrowseCorrection_Click;
            _btnClearCorrection = new Button { Text = "Clear", AutoSize = true, Padding = new Padding(5, 1, 5, 1) };
            _btnClearCorrection.Click += (s, e) => _txtCorrection.Text = "";
            corrPanel.Controls.Add(_txtCorrection, 0, 0);
            corrPanel.Controls.Add(_btnBrowseCorrection, 1, 0);
            corrPanel.Controls.Add(_btnClearCorrection, 2, 0);
            grid.Controls.Add(corrPanel, 1, r);
            grid.SetColumnSpan(corrPanel, 3);
            r++;

            // Row 3: Display Type (-y) + XYZ Scale
            grid.Controls.Add(MakeLabel("Display Type (-y):"), 0, r);
            _cmbDisplayType = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbDisplayType.Items.AddRange(new object[]
            {
                new ComboItem("Auto / Instrument Default (Recommended)", ""),
                new ComboItem("Non-refresh / LCD / LCoS (-y l)", "l"),
                new ComboItem("Refresh / CRT / DLP (-y c)", "c")
            });
            grid.Controls.Add(_cmbDisplayType, 1, r);

            grid.Controls.Add(MakeLabel("XYZ Scale:"), 2, r);
            _numYScale = new NumericUpDown
            {
                DecimalPlaces = 2,
                Minimum = 0.01M,
                Maximum = 1000M,
                Increment = 0.1M,
                Value = 1.00M,
                Width = 80
            };
            grid.Controls.Add(_numYScale, 3, r);
            r++;

            // Row 4: Flags
            var flagsPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
            _chkHighRes = new CheckBox { Text = "High-Res Spectral (-H)", AutoSize = true, Margin = new Padding(0, 2, 12, 2) };
            _chkDisableAutoCal = new CheckBox { Text = "Skip Auto-Cal (-N)", AutoSize = true, Margin = new Padding(0, 2, 12, 2) };
            _chkNonAdaptive = new CheckBox { Text = "Non-Adaptive (-Y A)", AutoSize = true, Margin = new Padding(0, 2, 12, 2) };
            _chkEnableLog = new CheckBox { Text = "Debug Log", Checked = true, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            flagsPanel.Controls.AddRange(new Control[] { _chkHighRes, _chkDisableAutoCal, _chkNonAdaptive, _chkEnableLog });
            grid.Controls.Add(flagsPanel, 0, r);
            grid.SetColumnSpan(flagsPanel, 4);
            r++;

            // Row 5: Extra args
            grid.Controls.Add(MakeLabel("Extra CLI args:"), 0, r);
            _txtExtraArgs = new TextBox { Dock = DockStyle.Fill };
            grid.Controls.Add(_txtExtraArgs, 1, r);
            grid.SetColumnSpan(_txtExtraArgs, 3);
            r++;

            // Row 6: Hints
            var lblHint = new Label
            {
                Text = "Tips:\n" +
                       "• For i1Display Pro / Calibrite Display Plus HL: select a JVC Laser .ccss/.ccmx above and point at the screen (Emissive -e).\n" +
                       "• AutoCal's placement bar expects 60–2200 cd/m²; you can still click Next on dimmer SDR screens as long as Test Reading works.",
                AutoSize = true,
                MaximumSize = new Size(585, 0),
                ForeColor = Color.DimGray,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(0, 6, 0, 0)
            };
            grid.Controls.Add(lblHint, 0, r);
            grid.SetColumnSpan(lblHint, 4);

            grp.Controls.Add(grid);
            root.Controls.Add(grp, 0, 1);

            // Live status line
            _lblStatus = new Label
            {
                Text = "Scanning for connected instruments...",
                AutoSize = true,
                ForeColor = Color.FromArgb(40, 90, 160),
                Margin = new Padding(2, 6, 2, 6)
            };
            root.Controls.Add(_lblStatus, 0, 2);

            // Bottom buttons
            var btnBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true };
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _btnTest = new Button { Text = "Test Reading", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };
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

            _btnCancel = new Button { Text = "Cancel", AutoSize = true, Padding = new Padding(12, 4, 12, 4), DialogResult = DialogResult.Cancel };

            btnBar.Controls.Add(_btnTest, 0, 0);
            btnBar.Controls.Add(_btnOk, 2, 0);
            btnBar.Controls.Add(_btnCancel, 3, 0);
            root.Controls.Add(btnBar, 0, 3);

            AcceptButton = _btnOk;
            CancelButton = _btnCancel;
            Controls.Add(root);
        }

        private static Label MakeLabel(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 8, 4)
        };

        private void LoadFromConfig(ArgyllConfig cfg)
        {
            _cmbPort.Items.Clear();
            _cmbPort.Items.Add(new ComboItem("Auto (First Detected Meter)", "0"));
            for (int i = 1; i <= 4; i++)
                _cmbPort.Items.Add(new ComboItem($"Port #{i} (-c {i})", i.ToString(CultureInfo.InvariantCulture)));
            SelectComboValue(_cmbPort, cfg.PortIndex.ToString(CultureInfo.InvariantCulture));

            SelectComboValue(_cmbMode, cfg.MeasureMode ?? "e");
            SelectComboValue(_cmbDisplayType, cfg.DisplayType ?? "");
            SelectComboValue(_cmbObserver, cfg.Observer ?? "1931_2");

            _txtCorrection.Text = cfg.CorrectionFile ?? "";
            _cmbDisplayType.Enabled = string.IsNullOrWhiteSpace(_txtCorrection.Text);
            _chkHighRes.Checked = cfg.HighRes;
            _chkDisableAutoCal.Checked = cfg.DisableAutoCal;
            _chkNonAdaptive.Checked = cfg.NonAdaptive;
            _chkEnableLog.Checked = cfg.EnableLog;
            _txtExtraArgs.Text = cfg.ExtraArgs ?? "";
            if (cfg.YScale >= 0.01 && cfg.YScale <= 1000)
                _numYScale.Value = (decimal)cfg.YScale;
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
                MeasureMode = GetComboValue(_cmbMode, "e"),
                DisplayType = GetComboValue(_cmbDisplayType, ""),
                CorrectionFile = _txtCorrection.Text.Trim(),
                Observer = GetComboValue(_cmbObserver, "1931_2"),
                HighRes = _chkHighRes.Checked,
                DisableAutoCal = _chkDisableAutoCal.Checked,
                NonAdaptive = _chkNonAdaptive.Checked,
                PortIndex = portIdx,
                ExtraArgs = _txtExtraArgs.Text.Trim(),
                YScale = (double)_numYScale.Value,
                TimeoutMs = _initialConfig.TimeoutMs > 0 ? _initialConfig.TimeoutMs : 30000,
                EnableLog = _chkEnableLog.Checked
            };
        }

        private async void RefreshMetersAsync()
        {
            if (_busy) return;
            var spotread = _initialConfig.ResolveSpotreadPath();
            if (!File.Exists(spotread))
            {
                _lblStatus.Text = "Warning: spotread.exe not found at " + spotread + ". Re-run JVC AutoCal Betterer Patch to install ArgyllCMS.";
                _lblStatus.ForeColor = Color.Firebrick;
                return;
            }

            SetBusy(true);
            _lblStatus.Text = "Scanning for connected instruments...";
            _lblStatus.ForeColor = Color.FromArgb(40, 90, 160);
            try
            {
                string prevVal = GetComboValue(_cmbPort, "0");
                string raw = null;
                var devices = await Task.Run(() => SpotreadSession.DetectDevices(spotread, out raw));

                if (IsDisposed) return;

                var usbDevices = devices.Where(d => !d.IsSerialPort).ToList();
                var serialDevices = devices.Where(d => d.IsSerialPort).ToList();

                _cmbPort.Items.Clear();
                _cmbPort.Items.Add(new ComboItem("Auto (First Detected Meter)", "0"));
                foreach (var d in usbDevices)
                    _cmbPort.Items.Add(new ComboItem(d.ToString(), d.PortIndex.ToString(CultureInfo.InvariantCulture)));
                foreach (var d in serialDevices)
                    _cmbPort.Items.Add(new ComboItem(d.ToString() + " [Serial]", d.PortIndex.ToString(CultureInfo.InvariantCulture)));

                SelectComboValue(_cmbPort, prevVal);
                if (usbDevices.Count > 0 && prevVal == "0")
                    SelectComboValue(_cmbPort, usbDevices[0].PortIndex.ToString(CultureInfo.InvariantCulture));

                if (usbDevices.Count > 0)
                {
                    _lblStatus.Text = $"Detected {usbDevices.Count} USB meter(s): " + usbDevices[0].Description;
                    _lblStatus.ForeColor = Color.DarkGreen;
                }
                else if (serialDevices.Count > 0)
                {
                    _lblStatus.Text = $"No USB meter detected ({serialDevices.Count} serial port(s) listed). Plug in your USB meter and click Refresh.";
                    _lblStatus.ForeColor = Color.DarkOrange;
                }
                else
                {
                    _lblStatus.Text = "No meter detected yet. Plug in your meter and click Refresh Meters.";
                    _lblStatus.ForeColor = Color.DarkOrange;
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _lblStatus.Text = "Meter scan error: " + ex.Message;
                    _lblStatus.ForeColor = Color.Firebrick;
                }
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
                dlg.Title = "Select ArgyllCMS Meter Correction (.ccss or .ccmx)";
                dlg.Filter = "Meter Correction Files (*.ccss;*.ccmx)|*.ccss;*.ccmx|Spectral Samples (*.ccss)|*.ccss|Correction Matrices (*.ccmx)|*.ccmx|All Files (*.*)|*.*";
                if (!string.IsNullOrWhiteSpace(_txtCorrection.Text))
                {
                    var dir = Path.GetDirectoryName(_txtCorrection.Text);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        dlg.InitialDirectory = dir;
                }
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    _txtCorrection.Text = dlg.FileName;
            }
        }

        private async void BtnTest_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            var cfg = BuildConfig();
            if (!File.Exists(cfg.ResolveSpotreadPath()))
            {
                MessageBox.Show(this, "spotread.exe not found at:\n" + cfg.ResolveSpotreadPath(), "ArgyllCMS Missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SetBusy(true);
            _lblStatus.Text = "Taking test reading via spotread...";
            _lblStatus.ForeColor = Color.FromArgb(40, 90, 160);
            try
            {
                SpotreadReading reading = null;
                string err = null;
                await Task.Run(() =>
                {
                    using (var s = new SpotreadSession(cfg))
                    {
                        _activeTestSession = s;
                        try
                        {
                            if (!s.Start()) { err = s.LastError; return; }
                            if (!s.TakeReading(out reading)) err = s.LastError;
                        }
                        finally
                        {
                            _activeTestSession = null;
                        }
                    }
                });

                if (IsDisposed) return;

                if (reading != null)
                {
                    _lblStatus.Text = $"Test OK — XYZ=({reading.X:F3}, {reading.Y:F3}, {reading.Z:F3}) | xy=({reading.ChromaticityX:F4}, {reading.ChromaticityY:F4}) | {reading.Y:F2} cd/m²";
                    _lblStatus.ForeColor = Color.DarkGreen;
                }
                else
                {
                    _lblStatus.Text = "Test reading failed (see message).";
                    _lblStatus.ForeColor = Color.Firebrick;
                    MessageBox.Show(this, "Meter test failed:\n\n" + err, "ArgyllCMS Test", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            var cfg = BuildConfig();
            var spotread = cfg.ResolveSpotreadPath();
            if (!File.Exists(spotread))
            {
                MessageBox.Show(this, "ArgyllCMS spotread.exe was not found at:\n" + spotread + "\n\nPlease re-run JVC AutoCal Betterer Patch to download ArgyllCMS.", "ArgyllCMS Missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            var corr = cfg.ResolveCorrectionPath();
            if (!string.IsNullOrEmpty(corr) && !File.Exists(corr))
            {
                MessageBox.Show(this, "The selected correction file does not exist:\n" + corr, "Invalid Correction File", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try { cfg.SaveUserConfig(); } catch { }
            ResultConfig = cfg;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnTest.Enabled = !busy;
            _btnOk.Enabled = !busy;
            _btnRefreshMeters.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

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
