using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Static entry points invoked by patched JVC AutoCal (SelectItem + Sensor_Library.SensorLib).
    /// </summary>
    public static class ArgyllBridge
    {
        private static readonly object Sync = new object();
        private static volatile SpotreadSession _session;
        private static SpotreadReading _lastReading;
        private static bool _hasPendingReading;
        // Read without the lock by IsActive, which AutoCal's UI thread calls while a reading holds the lock.
        private static volatile ArgyllConfig _activeConfig;

        /// <summary>The settings of the ArgyllCMS meter picked in this AutoCal session, or null.</summary>
        internal static ArgyllConfig ActiveConfig => _activeConfig;
        // The connect warning last shown, so reconnecting with the same result doesn't ask again.
        private static string _lastConnectWarning;

        static ArgyllBridge()
        {
            // Ensure spotread.exe is never orphaned locking the USB meter if AutoCal exits abnormally
            AppDomain.CurrentDomain.ProcessExit += (s, e) => CloseDevice();
        }

        /// <summary>
        /// Called from patched AppCtrl.SelectItem..ctor.
        /// Shifts JVC's Spyder tile slightly left and adds a dedicated, visible "ArgyllCMS" sensor button
        /// right next to it so users can pick any ArgyllCMS-supported meter (i1Display Pro, Calibrite,
        /// ColorMunki, i1Pro2/3, SpyderX/X2, etc.) without touching JVC's native Spyder flow.
        /// </summary>
        public static void AttachArgyllButton(Form selectItemForm)
        {
            if (selectItemForm == null) return;

            try
            {
                ShiftControl(selectItemForm, "icon6PRO", -120);
                ShiftControl(selectItemForm, "icon6PRO_name", -120);
                ShiftControl(selectItemForm, "icon6PRO_ref", -120);

                // JVC's own i1Pro tile: give the I1PRO slot back to JVC's driver when it is pressed.
                // MouseDown runs before JVC's MouseUp handler, which is where JVC connects the sensor.
                var nativeI1Pro = selectItemForm.GetType()
                    .GetField("icon8", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(selectItemForm) as Control;
                if (nativeI1Pro != null)
                    nativeI1Pro.MouseDown += (s, e) => ReleaseForNativeI1Pro(selectItemForm);

                int tileX = 485;
                int tileY = 321;
                const int tileSize = 80;
                int labelWidth = 190;
                string subText = "i1Display Pro / Calibrite\ni1Pro / Any Argyll Meter";

                // AutoCal 13 has no SpyderPRO tile: its row is SpyderX, SpyderX2, i1Pro, 100 px apart.
                // Take the next slot after i1Pro, with labels narrow enough to clear i1Pro's.
                bool hasSpyderPro = selectItemForm.GetType().GetField("icon6PRO",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null;
                if (!hasSpyderPro && nativeI1Pro != null)
                {
                    tileX = nativeI1Pro.Left + 100;
                    tileY = nativeI1Pro.Top;
                    labelWidth = 120;
                    subText = "i1Display Pro\nAny Argyll Meter";
                }
                int labelX = tileX + tileSize / 2 - labelWidth / 2;

                var lblName = new Label
                {
                    Name = "argyll_name",
                    Text = "ArgyllCMS",
                    ForeColor = Color.White,
                    BackColor = Color.Transparent,
                    Font = new Font("Arial", 12f, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Size = new Size(labelWidth, 25),
                    Location = new Point(labelX, tileY - 31)
                };

                var lblSub = new Label
                {
                    Name = "argyll_sub",
                    Text = subText,
                    ForeColor = Color.FromArgb(185, 200, 220),
                    BackColor = Color.Transparent,
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                    TextAlign = ContentAlignment.TopCenter,
                    Size = new Size(labelWidth, 38),
                    Location = new Point(labelX, tileY + tileSize + 8)
                };

                var imgNormal = CreateArgyllTileBitmap(tileSize, hovered: false);
                var imgHover = CreateArgyllTileBitmap(tileSize, hovered: true);

                var btnTile = new PictureBox
                {
                    Name = "argyll_icon",
                    Size = new Size(tileSize, tileSize),
                    Location = new Point(tileX, tileY),
                    BackColor = Color.Transparent,
                    Image = imgNormal,
                    SizeMode = PictureBoxSizeMode.Normal,
                    Cursor = Cursors.Hand
                };

                btnTile.MouseEnter += (s, e) => btnTile.Image = imgHover;
                btnTile.MouseLeave += (s, e) => btnTile.Image = imgNormal;
                btnTile.MouseUp += (s, e) => OnArgyllTileClicked(selectItemForm, btnTile);
                lblName.Cursor = Cursors.Hand;
                lblName.Click += (s, e) => OnArgyllTileClicked(selectItemForm, btnTile);
                lblSub.Cursor = Cursors.Hand;
                lblSub.Click += (s, e) => OnArgyllTileClicked(selectItemForm, btnTile);

                // Properly dispose GDI bitmaps when SelectItem closes
                selectItemForm.Disposed += (s, e) =>
                {
                    try { imgNormal.Dispose(); } catch { }
                    try { imgHover.Dispose(); } catch { }
                };

                selectItemForm.Controls.Add(lblName);
                selectItemForm.Controls.Add(btnTile);
                selectItemForm.Controls.Add(lblSub);
                lblName.BringToFront();
                btnTile.BringToFront();
                lblSub.BringToFront();
            }
            catch
            {
                // Never crash SelectItem form construction
            }
        }

        private static void OnArgyllTileClicked(Form selectItemForm, Control tileControl)
        {
            var selType = selectItemForm.GetType();
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            var clickFlagField = selType.GetField("click_flag", flags);
            if (clickFlagField != null && clickFlagField.GetValue(selectItemForm) is bool busy && busy)
                return;

            var asm = selType.Assembly;
            var progType = asm.GetType("AppCtrl.Program");
            var mainCtrl = progType?.GetField("mainCtrl", flags)?.GetValue(null);
            if (mainCtrl == null) return;
            var acType = mainCtrl.GetType();

            // Close any previously connected sensor session BEFORE opening ArgyllSettingsDialog
            // so "Refresh Meters" and "Test Reading" never collide with an open spotread.exe from a previous run!
            try
            {
                if (acType.GetMethod("get_OkConnectSensor", flags)?.Invoke(mainCtrl, null) is bool connected && connected)
                    acType.GetMethod("shutDownSensor", flags)?.Invoke(mainCtrl, null);
                else
                    CloseDevice();
            }
            catch
            {
                CloseDevice();
            }

            // Prompt user for ArgyllCMS meter, mode, .ccss/.ccmx, observer, etc.
            if (!PromptSettings(selectItemForm))
                return;

            if (clickFlagField != null) clickFlagField.SetValue(selectItemForm, true);
            tileControl.Cursor = Cursors.WaitCursor;

            try
            {
                // Connect using AutoCal's SensorType.I1PRO (3) slot — supports Gamma, Color, Log,
                // ReferenceMeterEmulating, and standard cd/m² luminance values.
                var sensorTypeField = acType.GetField("sensor_type", flags);
                if (sensorTypeField != null)
                {
                    var enumVal = Enum.ToObject(sensorTypeField.FieldType, 3); // SensorType.I1PRO
                    sensorTypeField.SetValue(mainCtrl, enumVal);
                }

                acType.GetMethod("initSensor", flags)?.Invoke(mainCtrl, null);

                bool okConnect = acType.GetMethod("get_OkConnectSensor", flags)?.Invoke(mainCtrl, null) is bool ok && ok;
                if (okConnect)
                {
                    // Route to the right next form for ALL focusForm values:
                    //   1 = SetItem (Calibration), 4 = envStep (Environment), 8 = ReferenceMeterEmulating
                    int focusForm = Convert.ToInt32(acType.GetField("focusForm", flags)?.GetValue(mainCtrl) ?? 1);
                    string nextTypeName = focusForm == 4 ? "AppCtrl.envStep"
                                        : focusForm == 8 ? "AppCtrl.ReferenceMeterEmulating"
                                        : "AppCtrl.SetItem";

                    var nextType = asm.GetType(nextTypeName);
                    if (nextType != null && Activator.CreateInstance(nextType) is Form nextForm)
                    {
                        nextForm.ShowInTaskbar = true;
                        nextForm.Left = selectItemForm.Left;
                        nextForm.Top = selectItemForm.Top;
                        nextForm.Visible = true;

                        selectItemForm.Visible = false;
                        selectItemForm.ShowInTaskbar = false;
                        selectItemForm.Close();
                        return;
                    }
                }

                // Connection failed — show AutoCal's warning banner and re-enable clicks
                ShowSelectItemWarning(selectItemForm, selType, mainCtrl, acType, flags);
                if (clickFlagField != null) clickFlagField.SetValue(selectItemForm, false);
            }
            catch (Exception ex)
            {
                Prompt.Tell(selectItemForm, "ArgyllCMS", "Couldn't open the ArgyllCMS meter setup", ex.Message, PromptIcon.Error);
                if (clickFlagField != null) clickFlagField.SetValue(selectItemForm, false);
            }
            finally
            {
                if (!tileControl.IsDisposed)
                    tileControl.Cursor = Cursors.Hand;
            }
        }

        private static void ShowSelectItemWarning(Form selectItemForm, Type selType, object mainCtrl, Type acType, BindingFlags flags)
        {
            try
            {
                var warnCtrl = selType.GetField("warning_help", flags)?.GetValue(selectItemForm) as Control;
                var rm = acType.GetField("rm", flags)?.GetValue(mainCtrl) as ResourceManager;
                if (warnCtrl != null)
                {
                    warnCtrl.Text = rm?.GetString("str_warning4") ?? "Failed to connect to ArgyllCMS meter.";
                    warnCtrl.Visible = true;
                }
                var helpIcon = selType.GetField("help_icon", flags)?.GetValue(selectItemForm) as Control;
                if (helpIcon != null) helpIcon.Visible = true;
            }
            catch { }
        }

        private static void ShiftControl(Form form, string fieldName, int dx)
        {
            var fld = form.GetType().GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (fld?.GetValue(form) is Control ctrl)
            {
                ctrl.Left += dx;
            }
        }

        private static Bitmap CreateArgyllTileBitmap(int size, bool hovered)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                var rect = new Rectangle(2, 2, size - 5, size - 5);
                using (var path = CreateRoundedRect(rect, 14))
                using (var bgBrush = new LinearGradientBrush(
                    rect,
                    hovered ? Color.FromArgb(48, 128, 224) : Color.FromArgb(36, 56, 86),
                    hovered ? Color.FromArgb(28, 86, 172) : Color.FromArgb(24, 34, 52),
                    LinearGradientMode.Vertical))
                using (var borderPen = new Pen(hovered ? Color.FromArgb(140, 200, 255) : Color.FromArgb(95, 130, 175), 1.8f))
                {
                    g.FillPath(bgBrush, path);
                    g.DrawPath(borderPen, path);
                }

                int cx = size / 2;
                int cy = size / 2 - 7;
                int r = 13;
                using (var bR = new SolidBrush(Color.FromArgb(215, 235, 78, 78)))
                using (var bG = new SolidBrush(Color.FromArgb(215, 72, 205, 112)))
                using (var bB = new SolidBrush(Color.FromArgb(215, 76, 148, 245)))
                {
                    g.FillEllipse(bR, cx - r, cy - r - 5, r * 2, r * 2);
                    g.FillEllipse(bG, cx - r - 7, cy - r + 6, r * 2, r * 2);
                    g.FillEllipse(bB, cx - r + 7, cy - r + 6, r * 2, r * 2);
                }

                using (var font = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                using (var textBrush = new SolidBrush(Color.White))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("ARGYLL", font, textBrush, new RectangleF(4, size - 23, size - 8, 18), sf);
                }
            }
            return bmp;
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static bool PromptSettings(IWin32Window owner)
        {
            ResultFix.FinishBrokenOff(owner);
            var current = ArgyllConfig.Load();
            current.Enabled = true;
            using (var dlg = new ArgyllSettingsDialog(current))
            {
                var dr = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                if (dr != DialogResult.OK || dlg.ResultConfig == null)
                    return false;

                lock (Sync)
                {
                    _activeConfig = dlg.ResultConfig;
                }
                return true;
            }
        }

        /// <summary>
        /// True only after the user picked the ArgyllCMS tile in this AutoCal session. The saved config file
        /// alone does not count, so JVC's own i1Pro tile keeps using JVC's native i1Pro driver.
        /// </summary>
        public static bool IsActive()
        {
            // No lock: DoMeasurement holds Sync for a whole reading, and every Sensor_Library hook asks this first,
            // so taking the lock here would freeze AutoCal's UI (Back, closing the screen) until the reading ends.
            var cfg = _activeConfig;
            return cfg != null && cfg.Enabled;
        }

        /// <summary>
        /// Called when the user presses JVC's own i1Pro tile: closes any ArgyllCMS session and hands the
        /// I1PRO slot back to JVC's native driver before JVC's MouseUp handler connects the real i1Pro.
        /// </summary>
        private static void ReleaseForNativeI1Pro(Form selectItemForm)
        {
            if (!IsActive()) return;

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            var selType = selectItemForm.GetType();
            if (selType.GetField("click_flag", flags)?.GetValue(selectItemForm) is bool busy && busy)
                return;

            try
            {
                var mainCtrl = selType.Assembly.GetType("AppCtrl.Program")?.GetField("mainCtrl", flags)?.GetValue(null);
                var acType = mainCtrl?.GetType();
                // Shut down through AutoCal while ArgyllCMS is still active, so SLCloseDevice reaches the bridge
                // and AutoCal clears its "i1Pro already connected" flag. Without this, JVC's i1Pro tile would
                // think the real i1Pro is open and skip opening it.
                if (acType != null &&
                    Convert.ToInt32(acType.GetField("sensor_type", flags)?.GetValue(mainCtrl) ?? -1) == 3) // SensorType.I1PRO
                {
                    acType.GetMethod("shutDownSensor", flags)?.Invoke(mainCtrl, null);
                }
            }
            catch { }

            CloseDevice();
            lock (Sync)
            {
                _activeConfig = null;
            }
        }

        /// <summary>
        /// True when AutoCal's current sensor is the ArgyllCMS meter: the ArgyllCMS tile was picked in this AutoCal
        /// session and AutoCal's sensor is the I1PRO slot (3) the bridge stands in for. AutoCal sets its sensor_type
        /// only when a tile's click is acted on (a native tile sets its own type, and JVC's i1Pro tile also ends
        /// <see cref="IsActive"/>), so a click AutoCal ignores or a native meter that fails to connect changes nothing.
        /// </summary>
        internal static bool MeasuringWithArgyll()
        {
            if (!IsActive()) return false;
            try
            {
                var sensorType = ReadAutoCalField("sensor_type");
                if (sensorType != null)
                    return Convert.ToInt32(sensorType) == 3; // SensorType.I1PRO
            }
            catch { }
            return true; // AutoCal's sensor can't be read: the ArgyllCMS tile being picked is all there is to go on.
        }

        /// <summary>A field of AutoCal's AppControl (Program.mainCtrl), or null if there is no such field.</summary>
        internal static object ReadAutoCalField(string name)
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var program = asm.GetType("AppCtrl.Program", false);
                if (program == null) continue;
                var mainCtrl = program.GetField("mainCtrl", flags)?.GetValue(null);
                var field = mainCtrl?.GetType().GetField(name, flags);
                return field?.GetValue(mainCtrl);
            }
            return null;
        }

        /// <summary>A picture setting AutoCal read from the projector (AppControl.osdName: colorTemp, colorProfile...), or "".</summary>
        internal static string PictureSetting(string name)
        {
            try
            {
                var osd = ReadAutoCalField("osdName");
                var field = osd?.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return ((field?.GetValue(osd) as string) ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>Adds a line to the bridge's log, unless logging is off.</summary>
        internal static void Log(string message)
        {
            if (_activeConfig != null && !_activeConfig.EnableLog) return;
            try
            {
                var dir = ArgyllConfig.GetUserDataDir();
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "argyll_bridge.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>
        /// What the user should know before calibrating with this session: options spotread refused or couldn't use
        /// (a correction, the CIE 2015 observer, projector mode), and AutoCal's own reference-meter correction, which
        /// AutoCal 14 also applies to ArgyllCMS readings. Empty when there is nothing to say.
        /// </summary>
        private static System.Collections.Generic.List<string> ConnectWarning(SpotreadSession session)
        {
            // Only what changes the calibration: projector mode falling back to Display mode (the same readings) and
            // trying the observer's older name (a refusal there adds its own note) aren't worth stopping for, and the
            // user just picked any mode switch.
            var lines = new System.Collections.Generic.List<string>();
            foreach (var note in session.AdjustmentNotes)
                if (note != SpotreadFallbacks.DisplayModeNote && note != SpotreadFallbacks.OldObserverNameNote &&
                    !note.StartsWith(SpotreadSession.ModeSwitchNotePrefix, StringComparison.Ordinal))
                    lines.Add(note);
            try
            {
                if (ReadAutoCalField("refmeter_Enabled") is bool refMeter && refMeter)
                    lines.Add("Reference Meter Emulating is on. AutoCal applies it on top of your correction, so only keep " +
                              "it on if it was made with this meter and correction.");
            }
            catch { }
            return lines;
        }

        public static int OpenDevice()
        {
            // Force-stop any lingering session before acquiring lock so UI never stalls
            _session?.ForceStop();
            string warning;
            System.Collections.Generic.List<string> items;
            SpotreadSession session;
            bool inPosition;
            string positionError;

            // The check takes a reading, which is slow in the dark (25 s on a black screen with an i1Display Pro), and
            // AutoCal's window can't respond meanwhile.
            using (Prompt.Busy("Connecting", "Checking the meter", "This can take about 30 seconds in the dark."))
            {
                lock (Sync)
                {
                    CloseInternal();
                    var cfg = _activeConfig;
                    if (cfg == null || !cfg.Enabled)
                        return -1;

                    session = new SpotreadSession(cfg);
                    if (!session.Start())
                    {
                        var err = session.LastError;
                        var spotread = cfg.ResolveSpotreadPath();
                        session.Dispose();
                        if (!File.Exists(spotread))
                            TellNoArgyll(null, spotread);
                        else if (!session.CalibrationCanceled && !TellLocked(null, err, cfg))
                            TellNotConnected(err);
                        return -1;
                    }

                    _session = session;
                    _lastReading = null;
                    _hasPendingReading = false;
                    ObserverColourTemp.NoteSession(session.Observer2015);
                }

                // Catch a diffuser in the wrong place now, not partway into the calibration.
                inPosition = session.CheckPosition(out positionError);
            }
            SaveModeSwitch(session);
            if (!inPosition)
            {
                CloseDevice();
                if (positionError != null)
                    TellNotConnected(positionError);
                return -1;
            }

            bool aim;
            lock (Sync)
            {
                // Ambient with Color never gets here: the ArgyllCMS window doesn't connect with it.
                // AutoCal 13's Environment Setting says where to aim the meter itself.
                aim = string.Equals((_activeConfig?.MeasureMode ?? "").Trim(), "a", StringComparison.OrdinalIgnoreCase) &&
                      !SpotreadSession.AutoCalMeasuresEnvironment();
                items = ConnectWarning(session);
                warning = (aim ? SpotreadSession.AmbientAimInstruction + "\n" : "") + string.Join("\n", items);
                if (warning.Length == 0)
                    _lastConnectWarning = null;
                if (warning.Length == 0 || warning == _lastConnectWarning)
                    return 0;
                _lastConnectWarning = warning;
            }

            // Asked outside the lock, so nothing else waits on the user. Without this, a dropped correction or
            // observer would only show in the log, and the whole calibration would run without it.
            // One note: its first sentence (the problem) is the main instruction, the rest goes below it.
            // Several: a summary line, then each note in full. In Ambient, where to put the meter comes first.
            string instruction, details;
            if (aim)
            {
                instruction = SpotreadSession.AmbientAimInstruction;
                bool gamma = false;
                try { gamma = ReadAutoCalField("swGamma") is bool g && g; } catch { }
                details = SpotreadSession.AmbientAimDetails(session.PositionConfirmed, gamma);
                if (items.Count > 0)
                    details += "\n\nAlso:\n\n" + string.Join("\n\n", items.ConvertAll(i => "\u2022 " + i));
            }
            else if (items.Count == 1)
                SplitNote(items[0], out instruction, out details);
            else
            {
                instruction = "Some settings won't work as picked";
                details = string.Join("\n\n", items.ConvertAll(i => "\u2022 " + i));
            }
            if (Prompt.Show(null, "Meter Connected", instruction, details,
                    items.Count == 0 ? PromptIcon.None : PromptIcon.Warning, 0, "Continue", "Disconnect") == 0)
                return 0;
            lock (Sync)
            {
                _lastConnectWarning = null;
            }
            CloseDevice();
            return -1;
        }

        internal static void TellNoArgyll(IWin32Window owner, string spotread) =>
            Prompt.Tell(owner, "ArgyllCMS", "Can't find ArgyllCMS",
                "spotread.exe isn't at " + spotread + ". Run the patcher again to reinstall it.", PromptIcon.Error);

        /// <summary>
        /// If <paramref name="err"/> says the meter is locked to other software, says what to do about it and returns true.
        /// </summary>
        internal static bool TellLocked(IWin32Window owner, string err, ArgyllConfig cfg)
        {
            // ArgyllCMS: "Don't know unlock code for device", "Failed to find correct unlock code", "Wrong unlock code",
            // "Instrument is an unknown OEM version".
            err = err ?? "";
            if (err.IndexOf("unlock code", StringComparison.OrdinalIgnoreCase) < 0 &&
                err.IndexOf("unknown OEM version", StringComparison.OrdinalIgnoreCase) < 0)
                return false;

            bool tried = !string.IsNullOrWhiteSpace(cfg?.UnlockCode);
            Prompt.Tell(owner, "Meter Is Locked",
                tried ? "The unlock code didn't work" : "This meter needs an unlock code",
                (tried ? "Check it" : "Enter it") + " under Show more options in ArgyllCMS Meter Setup.",
                PromptIcon.Warning);
            return true;
        }

        private static void TellNotConnected(string err) =>
            Prompt.Tell(null, "Meter Not Connected", "Couldn't connect to the meter",
                "Check that it's plugged in and that no other program, like HCFR or DisplayCAL, is using it." +
                (string.IsNullOrWhiteSpace(err) ? "" : "\n\nArgyllCMS said: " + Shorten(err, 600)),
                PromptIcon.Error);

        /// <summary>The first <paramref name="max"/> characters of a long error, for a dialog.</summary>
        internal static string Shorten(string text, int max)
        {
            text = (text ?? "").Trim();
            return text.Length <= max ? text : text.Substring(0, max).TrimEnd() + "...";
        }

        /// <summary>Splits "The problem. What to do." into its first sentence, without the period, and the rest.</summary>
        internal static void SplitNote(string note, out string first, out string rest)
        {
            int i = note.IndexOf(". ", StringComparison.Ordinal);
            first = (i < 0 ? note : note.Substring(0, i)).TrimEnd('.');
            rest = i < 0 ? null : note.Substring(i + 2).Trim();
        }

        public static int CloseDevice()
        {
            // Immediately interrupt any in-flight reading BEFORE waiting on Sync,
            // so SetItem.Back_MouseUp (UI thread) never freezes for 30s waiting on sensorThread!
            _session?.ForceStop();

            lock (Sync)
            {
                CloseInternal();
                return 0;
            }
        }

        public static int DoMeasurement(ref int time)
        {
            lock (Sync)
            {
                var session = _session;
                if (session == null)
                    return -1;

                bool ok = session.TakeReading(out var reading);
                SaveModeSwitch(session);
                if (!ok)
                {
                    _hasPendingReading = false;
                    return -1;
                }

                _lastReading = reading;
                _hasPendingReading = true;
                time = 0;
                return 0;
            }
        }

        public static int GetMeasData(out double x, out double y, out double z)
        {
            lock (Sync)
            {
                if (!_hasPendingReading)
                {
                    var session = _session;
                    bool ok = session != null && session.TakeReading(out _lastReading);
                    if (session != null)
                        SaveModeSwitch(session);
                    if (!ok)
                    {
                        x = -1;
                        y = -1;
                        z = -1;
                        return -1;
                    }
                }

                _hasPendingReading = false;
                x = _lastReading.X;
                y = _lastReading.Y;
                z = _lastReading.Z;
                ResultFix.OnReading(x, y, z);
                return 0;
            }
        }

        /// <summary>Closes any question the meter is waiting on. No lock: the reading that waits for the answer holds it.</summary>
        internal static void DismissMeterPrompts() => _session?.DismissPrompts();

        /// <summary>
        /// A reading for the bridge's own use, which AutoCal never sees. Throws if the meter doesn't give one.
        /// </summary>
        internal static double[] TakeOwnReading()
        {
            lock (Sync)
            {
                var session = _session ?? throw new InvalidOperationException("the meter isn't connected");
                if (!session.TakeReading(out var r))
                    throw new InvalidOperationException("the meter didn't give a reading" +
                        (string.IsNullOrWhiteSpace(session.LastError) ? "" : " (" + session.LastError.Trim().TrimEnd('.') + ")"));
                return new[] { r.X, r.Y, r.Z };
            }
        }

        /// <summary>Saves the reading mode if the session switched it to match the diffuser.</summary>
        private static void SaveModeSwitch(SpotreadSession session)
        {
            var mode = session.TakeModeSwitch();
            if (mode == null) return;
            try
            {
                _activeConfig?.SaveUserConfig();
                Log("Reading mode switched to " + SpotreadSession.ModeName(mode) + " and saved.");
            }
            catch (Exception ex)
            {
                Log("Reading mode switched to " + SpotreadSession.ModeName(mode) + " but couldn't be saved: " + ex.Message);
            }
        }

        public static int SetLed(bool on) => 0;

        public static int GetSerialNo(ref uint[] serialNo)
        {
            serialNo = new uint[] { 1, 0, 0, 0 };
            return 0;
        }

        private static void CloseInternal()
        {
            var s = _session;
            _session = null;
            if (s != null)
            {
                try { s.Dispose(); } catch { }
            }
            _lastReading = null;
            _hasPendingReading = false;
        }
    }
}
