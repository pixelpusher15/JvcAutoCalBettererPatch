using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace JvcAutoCalBettererPatch
{
    public sealed class MainForm : Form
    {
        private ComboBox _cmbAutoCalDir;
        private Button _btnBrowseDir;
        private Label _lblDirStatus;

        private CheckBox _chkScorpioWindows;
        private CheckBox _chkUnlockAllModes;
        private CheckBox _chkEnableArgyll;
        private Label _lblArgyllStatus;
        private Button _btnUpdateArgyll;

        private Button _btnApplyPatch;
        private Button _btnRestore;
        private Button _btnLaunchAutoCal;
        private ProgressBar _progress;
        private TextBox _txtLog;

        private TableLayoutPanel _root;
        private bool _busy;
        private string _lastAcceptedDir = "";
        private bool _revertingDir;
        private DateTime _lastLaunchUtc = DateTime.MinValue;

        public MainForm(string initialDir = null, bool windows = true, bool allModes = true, bool argyll = true)
        {
            SuspendLayout();
            // All pixel sizes below are written for 96 DPI. The app is DPI-aware (app.manifest),
            // so fonts already render larger on scaled displays; Dpi auto-scaling grows the
            // window, fixed heights and offsets to match instead of clipping the layout.
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;

            Text = "JVC AutoCal Betterer Patch — 10% Windows (AutoCal 13 & 14) + ArgyllCMS";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(700, 560);
            ClientSize = new Size(720, 580);
            Font = new Font("Segoe UI", 9f, FontStyle.Regular);
            BackColor = Color.FromArgb(246, 248, 250);

            BuildUi();
            // All modes first: ticking or unticking the window patch then sets whether it is enabled.
            _chkUnlockAllModes.Checked = allModes;
            _chkScorpioWindows.Checked = windows;
            _chkEnableArgyll.Checked = argyll;
            ResumeLayout(false);
            PopulateDefaults(initialDir);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            FitToContent();
        }

        // Grow the window so nothing is clipped at the current DPI and font size
        // (the labels and button row don't wrap), capped to the screen's working area.
        private void FitToContent()
        {
            var pref = _root.GetPreferredSize(Size.Empty);
            var frame = Size - ClientSize;
            var work = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(Math.Max(ClientSize.Width, pref.Width), work.Width - frame.Width);
            int h = Math.Min(Math.Max(ClientSize.Height, pref.Height), work.Height - frame.Height);
            ClientSize = new Size(w, h);
            MinimumSize = new Size(Width, Math.Min(Height, MinimumSize.Height));
            CenterToScreen();
        }

        private void BuildUi()
        {
            var root = _root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(14, 12, 14, 12)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Header
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // AutoCal dir
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Patches
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Actions + progress
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Log

            // Header banner
            var headerPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 56,
                BackColor = Color.FromArgb(24, 34, 52),
                Margin = new Padding(0, 0, 0, 10)
            };
            headerPanel.Controls.Add(new Label
            {
                Text = "JVC AutoCal Betterer Patch",
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(12, 7)
            });
            headerPanel.Controls.Add(new Label
            {
                Text = "10% measurement windows, ArgyllCMS meters and white point correction for JVC AutoCal 13 and 14",
                ForeColor = Color.FromArgb(190, 206, 228),
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(13, 31)
            });
            root.Controls.Add(headerPanel, 0, 0);

            // Section 1: AutoCal Install Directory
            var grpDir = new GroupBox
            {
                Text = "1. JVC AutoCal (pick an installed version, or Browse to its folder)",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(10, 6, 10, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            var dirLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                AutoSize = true
            };
            dirLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            dirLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Editable: the list holds the installs found on this PC, and any folder can still be typed or browsed to.
            _cmbAutoCalDir = new ComboBox
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 6, 2),
                DropDownStyle = ComboBoxStyle.DropDown,
                DrawMode = DrawMode.OwnerDrawFixed
            };
            _cmbAutoCalDir.DrawItem += CmbAutoCalDir_DrawItem;
            _cmbAutoCalDir.TextChanged += CmbAutoCalDir_TextChanged;
            _cmbAutoCalDir.SelectionChangeCommitted += CmbAutoCalDir_SelectionChangeCommitted;
            _btnBrowseDir = new Button { Text = "Browse...", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            _btnBrowseDir.Click += BtnBrowseDir_Click;

            _lblDirStatus = new Label { AutoSize = true, Margin = new Padding(0, 4, 0, 0), ForeColor = Color.DimGray };

            dirLayout.Controls.Add(_cmbAutoCalDir, 0, 0);
            dirLayout.Controls.Add(_btnBrowseDir, 1, 0);
            dirLayout.Controls.Add(_lblDirStatus, 0, 1);
            dirLayout.SetColumnSpan(_lblDirStatus, 2);
            grpDir.Controls.Add(dirLayout);
            root.Controls.Add(grpDir, 0, 1);

            // Section 2: Patches to Install
            var grpPatches = new GroupBox
            {
                Text = "2. Features to Patch into AutoCal",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(10, 8, 10, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            var patchLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5,
                AutoSize = true
            };
            patchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            patchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _chkScorpioWindows = new CheckBox
            {
                Text = "Enable 10%–50% test pattern windows on NZ500 && NZ700 (unlocks DD mask registers 304–311)",
                Checked = true,
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Margin = new Padding(2, 2, 2, 2)
            };
            _chkScorpioWindows.CheckedChanged += (s, e) => _chkUnlockAllModes.Enabled = _chkScorpioWindows.Checked;

            _chkUnlockAllModes = new CheckBox
            {
                Text = "Show 10%–100% window size selector in ALL modes (Gamma, Color, Gamma+Color, Log — defaults to 10%)",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(22, 2, 2, 10)
            };

            _chkEnableArgyll = new CheckBox
            {
                Text = "Enable ArgyllCMS meter workflow inside AutoCal (asks for meter, mode && correction on sensor select)",
                Checked = true,
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Margin = new Padding(2, 2, 2, 4)
            };
            _chkEnableArgyll.CheckedChanged += (s, e) => _btnUpdateArgyll.Enabled = _chkEnableArgyll.Checked;

            _lblArgyllStatus = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(40, 90, 160),
                Margin = new Padding(22, 4, 8, 4),
                Anchor = AnchorStyles.Left
            };

            _btnUpdateArgyll = new Button
            {
                Text = "Reinstall ArgyllCMS 3.5.0",
                AutoSize = true,
                Padding = new Padding(8, 2, 8, 2),
                Anchor = AnchorStyles.Right
            };
            _btnUpdateArgyll.Click += BtnUpdateArgyll_Click;
            new ToolTip().SetToolTip(_btnUpdateArgyll,
                "Downloads ArgyllCMS 3.5.0, the release this patcher was tested with, from argyllcms.com, checks it,\n" +
                "and puts its spotread.exe in the AutoCal folder, replacing the one there (even a newer one).");

            var lblWorkflowHint = new Label
            {
                Text = "How it works after patching:\n" +
                       "  • Open JVC AutoCal normally — on the Select Sensor screen you will see a new 'ArgyllCMS' button.\n" +
                       "  • Clicking 'ArgyllCMS' pops up a setup dialog for any ArgyllCMS meter (i1Display Pro, Calibrite, ColorMunki, i1Pro, etc.)\n" +
                       "    to choose your meter, reading mode and meter correction (corrections for the NZ series and NP5 are included).\n" +
                       "  • The same dialog can correct AutoCal's white point: run AutoCal once, save the correction, and later runs land on D65.",
                AutoSize = true,
                ForeColor = Color.DimGray,
                Font = new Font("Segoe UI", 8.5f),
                Margin = new Padding(22, 6, 2, 2)
            };

            patchLayout.Controls.Add(_chkScorpioWindows, 0, 0);
            patchLayout.SetColumnSpan(_chkScorpioWindows, 2);
            patchLayout.Controls.Add(_chkUnlockAllModes, 0, 1);
            patchLayout.SetColumnSpan(_chkUnlockAllModes, 2);
            patchLayout.Controls.Add(_chkEnableArgyll, 0, 2);
            patchLayout.SetColumnSpan(_chkEnableArgyll, 2);
            patchLayout.Controls.Add(_lblArgyllStatus, 0, 3);
            patchLayout.Controls.Add(_btnUpdateArgyll, 1, 3);
            patchLayout.Controls.Add(lblWorkflowHint, 0, 4);
            patchLayout.SetColumnSpan(lblWorkflowHint, 2);

            grpPatches.Controls.Add(patchLayout);
            root.Controls.Add(grpPatches, 0, 2);

            // Section 3: Primary Action Buttons + Progress Bar
            var actionLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 3,
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 8)
            };
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var lblAdmin = new Label
            {
                Text = IsAdministrator() ? "Running as Administrator" : "Will request Administrator (UAC) if patching Program Files",
                AutoSize = true,
                ForeColor = IsAdministrator() ? Color.DarkGreen : Color.DimGray,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 0, 0)
            };

            _btnLaunchAutoCal = new Button
            {
                Text = "Launch AutoCal",
                BackColor = Color.FromArgb(32, 140, 80),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                AutoSize = true,
                Padding = new Padding(14, 6, 14, 6),
                Anchor = AnchorStyles.Left,
                Cursor = Cursors.Hand,
                Visible = false
            };
            _btnLaunchAutoCal.FlatAppearance.BorderSize = 0;
            _btnLaunchAutoCal.Click += (s, e) => LaunchAutoCal();

            _btnApplyPatch = new Button
            {
                Text = "Apply Patch to AutoCal",
                BackColor = Color.FromArgb(24, 114, 210),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                AutoSize = true,
                Padding = new Padding(18, 6, 18, 6),
                Cursor = Cursors.Hand
            };
            _btnApplyPatch.FlatAppearance.BorderSize = 0;
            _btnApplyPatch.Click += BtnApplyPatch_Click;

            _btnRestore = new Button
            {
                Text = "Restore Original AutoCal",
                AutoSize = true,
                Padding = new Padding(12, 6, 12, 6),
                Margin = new Padding(8, 3, 0, 3)
            };
            _btnRestore.Click += BtnRestore_Click;

            _progress = new ProgressBar
            {
                Dock = DockStyle.Fill,
                Height = 16,
                Margin = new Padding(0, 8, 0, 0),
                Style = ProgressBarStyle.Continuous
            };

            actionLayout.Controls.Add(_btnLaunchAutoCal, 0, 0);
            actionLayout.Controls.Add(_btnApplyPatch, 1, 0);
            actionLayout.Controls.Add(_btnRestore, 2, 0);
            actionLayout.Controls.Add(_progress, 0, 1);
            actionLayout.SetColumnSpan(_progress, 3);
            actionLayout.Controls.Add(lblAdmin, 0, 2);
            actionLayout.SetColumnSpan(lblAdmin, 3);
            root.Controls.Add(actionLayout, 0, 3);

            // Section 4: Log
            _txtLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5f),
                BackColor = Color.White
            };
            root.Controls.Add(_txtLog, 0, 4);

            Controls.Add(root);
        }

        private void PopulateDefaults(string initialDir)
        {
            var installs = AutoCalInstall.FindAll();
            _cmbAutoCalDir.Items.AddRange(installs.Cast<object>().ToArray());
            _cmbAutoCalDir.ItemHeight = Math.Max(_cmbAutoCalDir.ItemHeight, Font.Height + 4);
            using (var g = _cmbAutoCalDir.CreateGraphics())
            {
                int widest = installs.Select(i => TextRenderer.MeasureText(g, i.Label, _cmbAutoCalDir.Font).Width).DefaultIfEmpty(0).Max();
                _cmbAutoCalDir.DropDownWidth = Math.Max(_cmbAutoCalDir.Width, widest + SystemInformation.VerticalScrollBarWidth + 12);
            }

            var firstSupported = installs.FirstOrDefault(i => i.IsSupported);
            if (!string.IsNullOrEmpty(initialDir))
                _cmbAutoCalDir.Text = initialDir;
            else if (firstSupported != null)
                _cmbAutoCalDir.SelectedItem = firstSupported;
            else
                _cmbAutoCalDir.Text = AutoCalPatcher.FindDefaultInstallDir();

            if (installs.Count > 0)
                Log("Found " + string.Join(", ", installs.Select(i => i.Name + (i.IsSupported ? "" : " (not supported)"))) + ".");
            else
                Log("No AutoCal found in the usual JVCKENWOOD folders. Click Browse to locate it.");
            RefreshDirStatus();
            RefreshArgyllStatus();
            Log("Ready. Click '" + _btnApplyPatch.Text + "' to set up 10% windows and ArgyllCMS.");
        }

        private void RefreshDirStatus()
        {
            var dir = _cmbAutoCalDir.Text.Trim();
            var target = AutoCalTarget.Detect(dir);
            if (target != null && AutoCalPatcher.IsValidAutoCalDir(dir))
            {
                bool hasBak = AutoCalPatcher.HasBackups(dir);
                _lblDirStatus.Text = hasBak
                    ? "Valid " + target.Name + " detected (original .orig backups present — safe to re-patch or restore)."
                    : "Valid " + target.Name + " detected (automatic .orig backups will be created before patching).";
                _lblDirStatus.ForeColor = Color.DarkGreen;
                _btnRestore.Enabled = hasBak && !_busy;
                _btnApplyPatch.Enabled = !_busy;
                _btnLaunchAutoCal.Visible = hasBak; // patched (or patched before): ready to run
            }
            else
            {
                var other = AutoCalInstall.Identify(dir);
                _lblDirStatus.Text = other != null
                    ? other.Name + " found here. This patch supports only " +
                      string.Join(" and ", AutoCalTarget.All.Select(t => t.Name)) + "."
                    : "No supported AutoCal in this folder. Pick one from the list, or click Browse to locate " +
                      "Projector Calibration Software 14.exe (v2.0) or 13.exe (v1.20).";
                _lblDirStatus.ForeColor = Color.Firebrick;
                _btnRestore.Enabled = false;
                _btnApplyPatch.Enabled = false; // nothing here this patch can be applied to
                _btnLaunchAutoCal.Visible = false;
            }
            ApplyTargetText(target);
            RefreshArgyllStatus();
        }

        /// <summary>Names the AutoCal version and its projectors in the window's labels.</summary>
        private void ApplyTargetText(AutoCalTarget target)
        {
            if (_chkScorpioWindows == null || _chkUnlockAllModes == null || _chkEnableArgyll == null || _btnApplyPatch == null)
                return;
            bool v13 = target == AutoCalTarget.V13;
            _chkScorpioWindows.Text = v13
                ? "Add 10% / 25% test pattern windows for NZ7, NZ8 && NZ9 (AutoCal 14's window mask, DD registers 304–311)"
                : "Enable 10%–50% test pattern windows on NZ500 && NZ700 (unlocks DD mask registers 304–311)";
            // AutoCal 13 gets AutoCal 14's selector, which it always shows; this option is AutoCal 14 only.
            _chkUnlockAllModes.Visible = !v13;
            _chkEnableArgyll.Text = v13
                ? "Enable ArgyllCMS meter workflow inside AutoCal (also switches AutoCal 13 from .NET 3.5 to .NET 4)"
                : "Enable ArgyllCMS meter workflow inside AutoCal (prompts for meter, mode && .ccss/.ccmx on sensor select)";
            _btnApplyPatch.Text = target == null ? "Apply Patch to AutoCal" : "Apply Patch to " + target.Name;
        }

        private string GetTargetArgyllDir() => Path.Combine(_cmbAutoCalDir.Text.Trim(), "ArgyllCMS");

        private void RefreshArgyllStatus()
        {
            var dir = _cmbAutoCalDir.Text.Trim();
            var inAutoCal = AutoCalTarget.IsUsableDir(dir) ? Path.Combine(GetTargetArgyllDir(), "spotread.exe") : null;
            var bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ArgyllCMS", "spotread.exe");

            if (inAutoCal != null && File.Exists(inAutoCal))
            {
                _lblArgyllStatus.Text = "ArgyllCMS status: Installed in AutoCal folder (spotread.exe ready)";
                _lblArgyllStatus.ForeColor = Color.DarkGreen;
            }
            else if (File.Exists(bundled))
            {
                _lblArgyllStatus.Text = "ArgyllCMS status: Bundled next to patcher (will be copied automatically)";
                _lblArgyllStatus.ForeColor = Color.DarkGreen;
            }
            else
            {
                _lblArgyllStatus.Text = "ArgyllCMS status: Will auto-download from argyllcms.com during patch (no manual install)";
                _lblArgyllStatus.ForeColor = Color.FromArgb(40, 90, 160);
            }
        }

        /// <summary>
        /// Typing, Browse and the starting folder are taken as given: the status line says what is there, and Apply
        /// is disabled unless it is a supported AutoCal. The text is not matched against the list's selection,
        /// which the combo box updates after raising this event.
        /// </summary>
        private void CmbAutoCalDir_TextChanged(object sender, EventArgs e)
        {
            if (_revertingDir) return;
            if (AutoCalTarget.Detect(_cmbAutoCalDir.Text.Trim()) != null)
                _lastAcceptedDir = _cmbAutoCalDir.Text;
            RefreshDirStatus();
        }

        /// <summary>
        /// An AutoCal this patch doesn't support stays in the list, greyed out, so it's clear it was found, but
        /// picking it from the list (mouse or arrow keys) is refused: the last supported folder comes back and the
        /// status line says why. Only a full pick counts; Windows also selects list entries while a path is typed.
        /// </summary>
        private void CmbAutoCalDir_SelectionChangeCommitted(object sender, EventArgs e)
        {
            if (!(_cmbAutoCalDir.SelectedItem is AutoCalInstall picked) || picked.IsSupported)
                return;
            // Changing the text from inside the combo box's own events confuses it; do it right after.
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed) return;
                if (!string.Equals(_cmbAutoCalDir.Text.Trim(), picked.Dir, StringComparison.OrdinalIgnoreCase))
                    return; // the user typed on past the entry Windows had matched
                RejectUnsupported(picked);
            }));
        }

        private void RejectUnsupported(AutoCalInstall picked)
        {
            _revertingDir = true;
            try
            {
                _cmbAutoCalDir.SelectedIndex = -1;
                _cmbAutoCalDir.Text = _lastAcceptedDir; // selects the matching list entry again, if any
            }
            finally
            {
                _revertingDir = false;
            }
            RefreshDirStatus();

            var why = picked.Name + " can't be patched: this patch supports only " +
                      string.Join(" and ", AutoCalTarget.All.Select(t => t.Name)) + ".";
            var kept = AutoCalTarget.Detect(_lastAcceptedDir.Trim());
            _lblDirStatus.Text = why + (kept != null ? " Still using " + kept.Name + "." : "");
            _lblDirStatus.ForeColor = Color.Firebrick;
            Log(why);
        }

        /// <summary>The list shows each install's version next to its folder; the edit field holds only the folder.</summary>
        private void CmbAutoCalDir_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index >= 0)
            {
                var item = _cmbAutoCalDir.Items[e.Index];
                var install = item as AutoCalInstall;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                var color = selected ? SystemColors.HighlightText
                    : install != null && !install.IsSupported ? SystemColors.GrayText
                    : e.ForeColor;
                TextRenderer.DrawText(e.Graphics, install?.Label ?? item.ToString(), e.Font, e.Bounds, color,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            e.DrawFocusRectangle();
        }

        private void BtnBrowseDir_Click(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Select the JVC Projector Calibration Software 14 v2.0 or 13 v1.20 folder";
                if (Directory.Exists(_cmbAutoCalDir.Text))
                    dlg.SelectedPath = _cmbAutoCalDir.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    _cmbAutoCalDir.Text = dlg.SelectedPath;
            }
        }

        private async void BtnUpdateArgyll_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            var dir = _cmbAutoCalDir.Text.Trim();
            if (!AutoCalPatcher.IsValidAutoCalDir(dir))
            {
                MessageBox.Show(this, "Please select a valid AutoCal 14 v2.0 or 13 v1.20 folder first.", "Invalid Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // Elevate first: an elevated patcher can also close an AutoCal or spotread running as Administrator.
            if (!EnsureWritableOrElevate(dir)) return;
            if (!EnsureAutoCalClosed()) return;
            if (File.Exists(Path.Combine(GetTargetArgyllDir(), "spotread.exe")) &&
                MessageBox.Show(this,
                    "This replaces the ArgyllCMS in the AutoCal folder with ArgyllCMS 3.5.0, the release this patcher was tested " +
                    "with, even if the one there is newer.\n\nReinstall ArgyllCMS 3.5.0?",
                    "Reinstall ArgyllCMS", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            SetBusy(true);
            try
            {
                var prog = new Progress<DownloadProgressInfo>(p =>
                {
                    _progress.Value = Math.Max(0, Math.Min(100, p.Percent));
                    if (p.LogLine) Log(p.Status);
                });
                var path = await ArgyllDownloader.EnsureArgyllInstalledAsync(GetTargetArgyllDir(), forceDownload: true, prog, CancellationToken.None);
                Log("ArgyllCMS reinstalled; spotread.exe at: " + path);
                RefreshArgyllStatus();
            }
            catch (Exception ex)
            {
                Log("[ERROR] ArgyllCMS download failed: " + ex.Message);
                MessageBox.Show(this, "Failed to download ArgyllCMS:\n" + ex.Message, "Download Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void BtnApplyPatch_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            var dir = _cmbAutoCalDir.Text.Trim();
            if (!AutoCalPatcher.IsValidAutoCalDir(dir))
            {
                MessageBox.Show(this, "Please select a valid AutoCal 14 v2.0 or 13 v1.20 folder first.", "Invalid Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // Elevate first: an elevated patcher can also close an AutoCal or spotread running as Administrator.
            if (!EnsureWritableOrElevate(dir)) return;
            if (!EnsureAutoCalClosed()) return;

            SetBusy(true);
            _progress.Value = 0;
            bool launchAfter = false;
            try
            {
                if (_chkEnableArgyll.Checked)
                {
                    var prog = new Progress<DownloadProgressInfo>(p =>
                    {
                        _progress.Value = Math.Max(0, Math.Min(80, p.Percent * 80 / 100));
                        if (p.LogLine) Log(p.Status);
                    });
                    await ArgyllDownloader.EnsureArgyllInstalledAsync(GetTargetArgyllDir(), forceDownload: false, prog, CancellationToken.None);
                }

                _progress.Value = 85;
                var options = new PatchOptions
                {
                    AutoCalDir = dir,
                    EnableScorpioWindows = _chkScorpioWindows.Checked,
                    UnlockWindowsAllModes = _chkUnlockAllModes.Checked,
                    EnableArgyllCms = _chkEnableArgyll.Checked
                };

                var report = await Task.Run(() => AutoCalPatcher.Apply(options));
                foreach (var step in report.Steps)
                    Log("[OK] " + step);

                if (report.Success)
                {
                    _progress.Value = 100;
                    RefreshDirStatus();
                    RefreshArgyllStatus();
                    Log("PATCH COMPLETE!");

                    var target = AutoCalTarget.Detect(dir);
                    string msg = "JVC " + (target?.Name ?? "AutoCal") + " has been patched successfully!\n\nNext steps inside AutoCal:";
                    if (options.EnableArgyllCms)
                        msg += "\n• On the Sensor screen, click the new 'ArgyllCMS' button to pick your meter, mode, and .ccss/.ccmx correction.";
                    if (options.EnableScorpioWindows)
                        msg += target == AutoCalTarget.V13
                            ? "\n• On the Install the Sensor screen (NZ7/NZ8/NZ9), choose the window size: 10% (default), 25% or 100%. Aim the meter at the window shown."
                            : "\n• On the Placement screen, choose your window size (defaults to 10%).";

                    msg += "\n\nLaunch AutoCal now?";
                    launchAfter = MessageBox.Show(this, msg, "Patch Succeeded", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes;
                }
                else
                {
                    Log("[ERROR] " + report.Error);
                    MessageBox.Show(this, "Patch failed:\n\n" + report.Error, "Patch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                Log("[ERROR] " + ex.Message);
                MessageBox.Show(this, "Patch failed:\n\n" + ex.Message, "Patch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false);
                RefreshDirStatus(); // also after a failure: .orig backups may already have been made
            }

            // Only once no longer busy: LaunchAutoCal ignores clicks while a patch is in progress.
            if (launchAfter)
                LaunchAutoCal();
        }

        private void BtnRestore_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            var dir = _cmbAutoCalDir.Text.Trim();
            if (!EnsureWritableOrElevate(dir)) return;
            if (!EnsureAutoCalClosed()) return;

            var confirm = MessageBox.Show(this,
                "Restore the original, unpatched AutoCal files from the .orig backups?",
                "Confirm Restore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            var report = AutoCalPatcher.RestoreOriginals(dir);
            foreach (var s in report.Steps) Log("[OK] " + s);

            RefreshDirStatus(); // also after a failure: some files may already have been put back
            if (report.Success)
            {
                MessageBox.Show(this, "The original AutoCal files have been restored.", "Restore Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                Log("[ERROR] " + report.Error);
                MessageBox.Show(this, "Restore failed:\n" + report.Error, "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Makes sure AutoCal and spotread aren't running before files are replaced. An AutoCal with a window must be
        /// closed by the user; one left running without a window, or a leftover spotread, can be closed from here.
        /// </summary>
        private bool EnsureAutoCalClosed()
        {
            var autocal = AutoCalProcesses.GetAutoCal();
            try
            {
                if (autocal.Length > 0)
                {
                    foreach (var p in autocal)
                    {
                        // Still starting up counts as open: its window may simply not be shown yet.
                        if (!AutoCalProcesses.IsHidden(p) || AutoCalProcesses.IsStarting(p))
                        {
                            MessageBox.Show(this, "Please close AutoCal (Projector Calibration Software) before modifying its files.",
                                "AutoCal Running", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return false;
                        }
                    }
                    if (!CloseHiddenAutoCal(autocal, "continue"))
                        return false;
                }
            }
            finally
            {
                AutoCalProcesses.DisposeAll(autocal);
            }

            var spotread = AutoCalProcesses.GetSpotread();
            try
            {
                if (spotread.Length > 0)
                {
                    var answer = MessageBox.Show(this,
                        "spotread.exe (the ArgyllCMS meter reader) is still running, most likely left over from AutoCal. " +
                        "It must be stopped before AutoCal's files can be changed.\n\n" +
                        "If another calibration program (DisplayCAL, HCFR) is using your meter right now, click No and close that first.\n\n" +
                        "End spotread.exe now?",
                        "spotread Running", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes)
                        return false;
                    bool allEnded = true;
                    foreach (var p in spotread)
                        if (!AutoCalProcesses.ForceQuit(p, 3000)) allEnded = false;
                    if (!allEnded)
                    {
                        Log("Could not end spotread.exe.");
                        MessageBox.Show(this,
                            "spotread.exe could not be ended" + (IsAdministrator() ? "." : ": it may be running as Administrator.") +
                            "\n\nEnd it in Task Manager (Details tab, spotread.exe, End task), then try again.",
                            "spotread Running", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                    Log("Ended leftover spotread.exe.");
                }
            }
            finally
            {
                AutoCalProcesses.DisposeAll(spotread);
            }

            var stillRunning = AutoCalPatcher.CheckRunningProcesses();
            if (stillRunning != null)
            {
                MessageBox.Show(this, stillRunning, "AutoCal Running", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        /// <summary>Offers to close AutoCal instances that have no window; graceful first, force only if the user agrees.</summary>
        private bool CloseHiddenAutoCal(Process[] hidden, string thenWhat)
        {
            if (hidden.Any(p => !AutoCalProcesses.CanControl(p)))
            {
                MessageBox.Show(this,
                    "AutoCal is still running in the background with no window, " +
                    (IsAdministrator() ? "under another Windows account" : "as Administrator") +
                    ", so this patcher can't close it.\n\n" +
                    "End it in Task Manager (Details tab, \"Projector Calibration Software\", End task)" +
                    (IsAdministrator() ? "" : ", or run this patcher as Administrator") + ", then try again.",
                    "AutoCal Running in the Background", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            var answer = MessageBox.Show(this,
                "AutoCal is still running in the background with no window. This happens when an AutoCal screen is closed " +
                "with its X button instead of AutoCal's own back arrow.\n\n" +
                "Close it now and " + thenWhat + "?",
                "AutoCal Running in the Background", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return false;

            foreach (var p in hidden)
            {
                if (AutoCalProcesses.CloseGracefully(p, 8000))
                {
                    Log("Closed AutoCal that was running in the background.");
                    continue;
                }
                var force = MessageBox.Show(this,
                    "AutoCal didn't close on its own.\n\nForce it to quit? Any settings changed in that AutoCal session may not be saved.",
                    "AutoCal Not Responding", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (force != DialogResult.Yes || !AutoCalProcesses.ForceQuit(p, 5000))
                {
                    Log("AutoCal is still running.");
                    return false;
                }
                Log("Forced AutoCal to quit.");
            }
            return true;
        }

        private void LaunchAutoCal()
        {
            if (_busy) return;
            var dir = _cmbAutoCalDir.Text.Trim();
            var target = AutoCalTarget.Detect(dir);
            var exe = Path.Combine(dir, (target ?? AutoCalTarget.V14).ExeName);
            if (!File.Exists(exe))
            {
                MessageBox.Show(this, "AutoCal was not found at:\n" + exe, "Launch AutoCal", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // Through Explorer, AutoCal's process appears a moment after the launch: don't start a second one.
            if (DateTime.UtcNow - _lastLaunchUtc < TimeSpan.FromSeconds(10))
            {
                Log("AutoCal is starting.");
                return;
            }

            var running = AutoCalProcesses.GetAutoCal();
            try
            {
                if (running.Length > 0)
                {
                    if (running.Any(p => AutoCalProcesses.IsStarting(p)))
                    {
                        Log("AutoCal is starting.");
                        return;
                    }
                    if (running.Any(p => !AutoCalProcesses.IsHidden(p)))
                    {
                        Log("AutoCal is already open.");
                        return;
                    }
                    // Only a windowless leftover: close it so a fresh AutoCal can start.
                    if (!CloseHiddenAutoCal(running, "start a fresh one"))
                        return;
                }
            }
            finally
            {
                AutoCalProcesses.DisposeAll(running);
            }

            try
            {
                if (IsAdministrator())
                {
                    // This window was elevated to patch Program Files. Start AutoCal through Explorer so it
                    // runs as the normal signed-in user, not as Administrator. Full path: an elevated process
                    // must not pick up some other explorer.exe from the patcher's own folder.
                    var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    using (Process.Start(new ProcessStartInfo(explorer, "\"" + exe + "\"") { UseShellExecute = false })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true })) { }
                }
                _lastLaunchUtc = DateTime.UtcNow;
                Log("Launched AutoCal.");
            }
            catch (Exception ex)
            {
                Log("[ERROR] Could not launch AutoCal: " + ex.Message);
                MessageBox.Show(this, "Could not launch AutoCal:\n" + ex.Message, "Launch AutoCal", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private bool EnsureWritableOrElevate(string dir)
        {
            if (CanWriteToDirectory(dir))
                return true;

            var ask = MessageBox.Show(this,
                "Modifying files in:\n" + dir + "\nrequires Administrator privileges.\n\nRelaunch JVC AutoCal Betterer Patch as Administrator?",
                "Administrator Privileges Required",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (ask != DialogResult.Yes)
                return false;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = QuoteArgument(dir) +
                        (_chkScorpioWindows.Checked ? "" : " --no-windows") +
                        (_chkUnlockAllModes.Checked ? "" : " --no-all-modes") +
                        (_chkEnableArgyll.Checked ? "" : " --no-argyll"),
                    UseShellExecute = true,
                    Verb = "runas"
                });
                Close();
            }
            catch (Exception ex)
            {
                Log("Elevation cancelled or failed: " + ex.Message);
            }
            return false;
        }

        /// <summary>
        /// Quotes a path for a command line. Backslashes right before the closing quote are doubled, as Windows'
        /// argument parsing requires, so "C:\" stays C:\ instead of turning into an escaped quote (or into "C:").
        /// </summary>
        private static string QuoteArgument(string path)
        {
            int trailing = path.Length - path.TrimEnd('\\').Length;
            return "\"" + path + new string('\\', trailing) + "\"";
        }

        private static bool CanWriteToDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            try
            {
                var testFile = Path.Combine(dir, ".patcher_write_test_" + Guid.NewGuid().ToString("N"));
                using (File.Create(testFile, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnApplyPatch.Enabled = !busy && AutoCalPatcher.IsValidAutoCalDir(_cmbAutoCalDir.Text.Trim());
            _btnRestore.Enabled = !busy && AutoCalPatcher.HasBackups(_cmbAutoCalDir.Text.Trim());
            _btnUpdateArgyll.Enabled = !busy && _chkEnableArgyll.Checked;
            _btnLaunchAutoCal.Enabled = !busy;
            // The folder and options are fixed for the run: the patch, its success message and "Launch now?"
            // all use what was chosen when Apply was clicked.
            _cmbAutoCalDir.Enabled = !busy;
            _btnBrowseDir.Enabled = !busy;
            _chkScorpioWindows.Enabled = !busy;
            _chkUnlockAllModes.Enabled = !busy && _chkScorpioWindows.Checked;
            _chkEnableArgyll.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        private void Log(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)(() => Log(message)));
                return;
            }
            _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        }
    }
}
