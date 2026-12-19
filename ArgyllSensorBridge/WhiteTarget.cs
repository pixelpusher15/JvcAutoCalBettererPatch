using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Makes AutoCal land on a chosen white (D65 by default) instead of its own, which on the NZ500 sits about
    /// -0.0040 / -0.0066 in x, y off its target.
    ///
    /// The patched AutoCal tells the bridge which stage of a calibration it is measuring:
    /// <list type="bullet">
    /// <item>"Log before" and "Log after calibration" (<see cref="OnLogPattern"/>): AutoCal gets the real readings, so
    /// its result screen, its closing sweep and its saved log are true.</item>
    /// <item>Gamma and colour (<see cref="OnGammaPattern"/>, <see cref="OnColorReading"/>): with a saved correction,
    /// AutoCal gets the readings through <see cref="WhiteCorrection.Matrix"/>, which makes the white it calibrates to land
    /// on the target.</item>
    /// </list>
    /// A run with no saved correction is a normal run; on its result screen the bridge reads where AutoCal's white
    /// landed (its closing sweep's 100% white) and offers to save that as the correction for the next run.
    /// Anything outside a hooked calibration (the sensor placement screen, a meter test) always gets real readings.
    /// </summary>
    public static class WhiteTarget
    {
        private enum Stage { None, Log, Gamma, Color }
        private enum Mode { Measure, Apply }

        /// <summary>AutoCal's closing sweep: red, green, blue, cyan, magenta, yellow, black, then grey 12.5% to 100%.</summary>
        private const int LogRed = 0, LogGreen = 1, LogBlue = 2, LogWhite = 14;

        private sealed class Run
        {
            public Mode Mode;
            public WhiteCorrection Correction;
            public double[,] Matrix;
            public double TargetX, TargetY;
            public string Serial, MeterName, CorrectionFile, Observer, ColorTemp, ColorProfile;
            public bool Calibrated, GammaRan, ColorRan;
            public int LogStep = -1;
            public int CorrectedReadings;
            public readonly Dictionary<int, List<double[]>> After = new Dictionary<int, List<double[]>>();
        }

        private static readonly object Sync = new object();
        private static Run _run;
        private static Stage _stage;

        // ---------- hooks called by the patched AutoCal ----------

        /// <summary>Start of doCalib.DoCalib_SCORPIO: decides what this run does with the white.</summary>
        public static void OnCalibrationStart()
        {
            try
            {
                lock (Sync)
                {
                    _run = null;
                    _stage = Stage.None;
                }
                var cfg = ArgyllBridge.ActiveConfig;
                if (cfg == null || !cfg.WhiteTargetEnabled || !ArgyllBridge.MeasuringWithArgyll())
                    return;

                var run = new Run
                {
                    TargetX = cfg.WhiteTargetX,
                    TargetY = cfg.WhiteTargetY,
                    Serial = ProjectorSerial(),
                    MeterName = cfg.MeterName ?? "",
                    CorrectionFile = WhiteCorrection.FileNameOf(cfg.CorrectionFile),
                    Observer = ArgyllConfig.NormalizeObserver(cfg.Observer),
                    ColorTemp = PictureSetting("colorTemp"),
                    ColorProfile = PictureSetting("colorProfile"),
                    Mode = Mode.Measure
                };

                var saved = WhiteCorrectionStore.Find(run.Serial, run.MeterName, run.CorrectionFile, run.Observer);
                if (saved != null && !cfg.WhiteTargetRemeasure)
                {
                    var problem = saved.Problem(run.TargetX, run.TargetY);
                    if (problem == null)
                    {
                        run.Mode = Mode.Apply;
                        run.Correction = saved;
                        run.Matrix = saved.Matrix(run.TargetX, run.TargetY);
                    }
                    else
                    {
                        Log("White target: the saved correction can't be used (" + problem + "); this run measures a new one.");
                    }
                }

                lock (Sync)
                {
                    _run = run;
                }
                Log(run.Mode == Mode.Apply
                    ? Invariant($"White target: calibrating to x {run.TargetX:0.0000}, y {run.TargetY:0.0000} with the saved correction (AutoCal's white x {run.Correction.LandingX:0.0000}, y {run.Correction.LandingY:0.0000}); matrix {Format(run.Matrix)}. Gamma and colour readings are corrected; the log sweeps are not.")
                    : $"White target: no correction used this run (projector '{run.Serial}', Color Temp. '{run.ColorTemp}', meter '{run.MeterName}', correction '{run.CorrectionFile}', observer {run.Observer}); the closing sweep measures where AutoCal's white lands.");
            }
            catch (Exception ex)
            {
                Log("White target: start failed, this run is uncorrected: " + ex.Message);
                lock (Sync) { _run = null; }
            }
        }

        /// <summary>Start of AppControl.logCalib_leo3(step): a "Log before/after calibration" pattern goes up.</summary>
        public static void OnLogPattern(int step)
        {
            lock (Sync)
            {
                if (_run == null) return;
                _stage = Stage.Log;
                _run.LogStep = step;
            }
        }

        /// <summary>Start of AppControl.gammaCalib_leo3: a gamma-stage pattern goes up.</summary>
        public static void OnGammaPattern()
        {
            lock (Sync)
            {
                if (_run == null) return;
                _stage = Stage.Gamma;
                _run.Calibrated = true;
                _run.GammaRan = true;
            }
        }

        /// <summary>Just before DoCalib_SCORPIO's colour-stage reading.</summary>
        public static void OnColorReading()
        {
            lock (Sync)
            {
                if (_run == null) return;
                _stage = Stage.Color;
                _run.Calibrated = true;
                _run.ColorRan = true;
            }
        }

        /// <summary>End of DoCalib_SCORPIO, or its window closing: nothing after this is corrected.</summary>
        public static void OnCalibrationEnd()
        {
            Run run;
            lock (Sync)
            {
                if (_stage == Stage.None) return;
                _stage = Stage.None;
                run = _run;
            }
            if (run?.Mode == Mode.Apply)
                Log($"White target: calibration finished; {run.CorrectedReadings} gamma and colour readings were corrected.");
        }

        /// <summary>Overload for hooks that pass the calibration form.</summary>
        public static void OnCalibrationEnd(object form) => OnCalibrationEnd();

        /// <summary>
        /// Every reading AutoCal takes from the ArgyllCMS meter: corrected during gamma and colour when this run uses a
        /// correction; the closing sweep's readings are kept for the result screen.
        /// </summary>
        internal static void OnReading(ref double x, ref double y, ref double z)
        {
            lock (Sync)
            {
                var run = _run;
                if (run == null) return;
                switch (_stage)
                {
                    case Stage.Log:
                        if (run.Calibrated && run.LogStep >= 0)
                        {
                            if (!run.After.TryGetValue(run.LogStep, out var list))
                                run.After[run.LogStep] = list = new List<double[]>();
                            list.Add(new[] { x, y, z });
                        }
                        break;
                    case Stage.Gamma:
                    case Stage.Color:
                        if (run.Mode == Mode.Apply && run.Matrix != null)
                        {
                            var c = WhiteCorrection.Multiply(run.Matrix, new[] { x, y, z });
                            x = c[0];
                            y = c[1];
                            z = c[2];
                            run.CorrectedReadings++;
                        }
                        break;
                }
            }
        }

        /// <summary>End of resultCalib's Load: once the result screen is up, says how the white came out.</summary>
        public static void OnResultScreen(object resultForm)
        {
            Run run;
            lock (Sync)
            {
                run = _run;
                _run = null;
                _stage = Stage.None;
            }
            if (run == null || !run.Calibrated) return;
            if (!run.ColorRan)
            {
                // A Gamma-only run leaves the colour matrix, and so the white, as it was.
                Log("White target: no colour stage this run (Gamma only); nothing to report.");
                return;
            }

            var white = Average(run, LogWhite);
            if (white == null)
            {
                Log("White target: the closing sweep has no 100% white reading; nothing to report.");
                return;
            }
            var primaries = new[] { Average(run, LogRed), Average(run, LogGreen), Average(run, LogBlue) };

            void Show()
            {
                try { Report(resultForm as Form, run, white, primaries); }
                catch (Exception ex) { Log("White target: result dialog failed: " + ex); }
            }

            if (resultForm is Form form && !form.IsDisposed)
            {
                EventHandler shown = null;
                shown = (s, e) =>
                {
                    form.Shown -= shown;
                    form.BeginInvoke((Action)Show);
                };
                form.Shown += shown;
            }
            else
            {
                Show();
            }
        }

        // ---------- result ----------

        private static void Report(Form owner, Run run, double[] white, double[][] primaries)
        {
            var xy = WhiteCorrection.Chromaticity(white);
            var miss = WhiteCorrection.Miss(xy[0], xy[1], run.TargetX, run.TargetY);
            var landed = Invariant($"x {xy[0]:0.0000}, y {xy[1]:0.0000} (about {WhiteCorrection.Cct(xy[0], xy[1]):0} K)");
            var target = Invariant($"x {run.TargetX:0.0000}, y {run.TargetY:0.0000}") + TargetName(run.TargetX, run.TargetY);
            Log(Invariant($"White target: closing sweep 100% white {landed}; target {target}; miss {miss:0.0000}."));

            if (run.Mode == Mode.Apply)
            {
                var checkedCorrection = run.Correction.Copy();
                checkedCorrection.LastCheck = new[] { xy[0], xy[1] };
                checkedCorrection.LastCheckTarget = new[] { run.TargetX, run.TargetY };
                if (miss <= WhiteCorrection.GoodEnough)
                {
                    WhiteCorrectionStore.Save(checkedCorrection);
                    return; // On target: the result screen already says so.
                }

                var refined = run.Correction.Refined(run.TargetX, run.TargetY, white);
                var problem = refined.Problem(run.TargetX, run.TargetY);
                if (problem != null)
                {
                    WhiteCorrectionStore.Save(checkedCorrection);
                    Ask(owner, "White Point",
                        Invariant($"With the white correction, AutoCal's white landed at {landed}, {miss:0.0000} from your target {target}.\n\n") +
                        "This run can't refine the correction: " + problem + ".",
                        "OK", null);
                    return;
                }

                var refine = Ask(owner, "White Point",
                    Invariant($"With the white correction, AutoCal's white landed at {landed}, {miss:0.0000} from your target {target}.\n\n") +
                    "Refine the correction from this run? The next calibration then aims closer. This run stays as it is.",
                    "Refine correction", "Keep as is");
                WhiteCorrectionStore.Save(refine ? WithKey(refined, run) : checkedCorrection);
                if (refine)
                    Log(Invariant($"White target: correction refined; AutoCal's white is now taken as x {refined.LandingX:0.0000}, y {refined.LandingY:0.0000}."));
                return;
            }

            var measured = WithKey(WhiteCorrection.FromUncorrectedRun(white, primaries), run);
            var why = measured.Problem(run.TargetX, run.TargetY);
            if (why != null)
            {
                Ask(owner, "White Point",
                    $"AutoCal's white landed at {landed}. Your target is {target}.\n\n" +
                    "This run can't be used as a white correction: " + why + ".",
                    "OK", null);
                return;
            }

            var next = run.GammaRan
                ? "Then run AutoCal again; that calibration lands on your target. You don't need to SAVE this one."
                : "Then switch AutoCal back to Gamma + Color and run it again; that calibration lands on your target. " +
                  "This Color-only run was just for measuring, so don't SAVE it.";
            var close = miss <= WhiteCorrection.GoodEnough
                ? "\n\nAutoCal already landed very close to your target, so the correction will change little."
                : "";
            var save = Ask(owner, "White Point",
                $"AutoCal's white landed at {landed}. Your target is {target}.{close}\n\n" +
                "Click Save correction to keep this measurement. " + next,
                "Save correction", "Don't save");
            if (!save) return;

            WhiteCorrectionStore.Save(measured);
            ClearRemeasure();
            Log(Invariant($"White target: correction saved; AutoCal's white x {measured.LandingX:0.0000}, y {measured.LandingY:0.0000}, primaries {string.Join(", ", measured.Primaries.Select(v => v.ToString("0.0000", CultureInfo.InvariantCulture)))}."));
        }

        private static WhiteCorrection WithKey(WhiteCorrection c, Run run)
        {
            c.ProjectorSerial = run.Serial ?? "";
            c.MeterName = run.MeterName ?? "";
            c.CorrectionFile = run.CorrectionFile ?? "";
            c.Observer = run.Observer;
            c.ColorTemp = run.ColorTemp ?? "";
            c.ColorProfile = run.ColorProfile ?? "";
            return c;
        }

        private static void ClearRemeasure()
        {
            try
            {
                var active = ArgyllBridge.ActiveConfig;
                if (active != null) active.WhiteTargetRemeasure = false;
                var saved = ArgyllConfig.Load();
                if (saved.WhiteTargetRemeasure)
                {
                    saved.WhiteTargetRemeasure = false;
                    saved.SaveUserConfig();
                }
            }
            catch (Exception ex)
            {
                Log("White target: couldn't clear 'Re-measure next run': " + ex.Message);
            }
        }

        private static string Describe(Run run)
        {
            var meter = string.IsNullOrEmpty(run.MeterName) ? "this meter" : run.MeterName;
            var corr = string.IsNullOrEmpty(run.CorrectionFile) ? "no correction file" : run.CorrectionFile;
            var obs = ArgyllConfig.Is2015Observer(run.Observer) ? ", CIE " + run.Observer.Replace('_', ' ') + "°" : "";
            return $"{meter} with {corr}{obs}";
        }

        internal static string TargetName(double x, double y) =>
            Math.Abs(x - WhiteCorrection.D65X) < 0.00005 && Math.Abs(y - WhiteCorrection.D65Y) < 0.00005 ? " (D65)" : "";

        private static double[] Average(Run run, int step)
        {
            if (!run.After.TryGetValue(step, out var list) || list.Count == 0) return null;
            var a = new double[3];
            foreach (var r in list)
                for (int i = 0; i < 3; i++) a[i] += r[i];
            for (int i = 0; i < 3; i++) a[i] /= list.Count;
            return a[1] > 1e-9 ? a : null;
        }

        /// <summary>The serial of the projector AutoCal is connected to, or "".</summary>
        internal static string ProjectorSerial()
        {
            try
            {
                var serials = ArgyllBridge.ReadAutoCalField("serial_number") as string[];
                var n = ArgyllBridge.ReadAutoCalField("current_num");
                int i = n == null ? 0 : Convert.ToInt32(n);
                if (serials != null && i >= 0 && i < serials.Length)
                    return (serials[i] ?? "").Trim();
            }
            catch { }
            return "";
        }

        /// <summary>A picture setting AutoCal read from the projector (AppControl.osdName: colorTemp, colorProfile), or "".</summary>
        internal static string PictureSetting(string name)
        {
            try
            {
                var osd = ArgyllBridge.ReadAutoCalField("osdName");
                var f = osd?.GetType().GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                return ((f?.GetValue(osd) as string) ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>A two-button question owned by <paramref name="owner"/>; true for the first button.</summary>
        private static bool Ask(Form owner, string title, string text, string yes, string no)
        {
            using (var dlg = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = owner == null,
                TopMost = owner == null,
                StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                Font = new Font("Segoe UI", 9.5f),
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(16)
            })
            {
                var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
                layout.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(0, 0, 0, 14) });
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0) };
                var yesBtn = new Button { Text = yes, AutoSize = true, DialogResult = DialogResult.OK, Padding = new Padding(10, 3, 10, 3) };
                if (no != null)
                {
                    var noBtn = new Button { Text = no, AutoSize = true, DialogResult = DialogResult.Cancel, Padding = new Padding(10, 3, 10, 3) };
                    buttons.Controls.Add(noBtn);
                    dlg.CancelButton = noBtn;
                }
                buttons.Controls.Add(yesBtn);
                dlg.AcceptButton = yesBtn;
                layout.Controls.Add(buttons);
                dlg.Controls.Add(layout);
                var result = owner != null && !owner.IsDisposed ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                return result == DialogResult.OK;
            }
        }

        private static string Format(double[,] m) =>
            Invariant($"[{m[0, 0]:0.00000} {m[0, 1]:0.00000} {m[0, 2]:0.00000}; {m[1, 0]:0.00000} {m[1, 1]:0.00000} {m[1, 2]:0.00000}; {m[2, 0]:0.00000} {m[2, 1]:0.00000} {m[2, 2]:0.00000}]");

        private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

        internal static void Log(string msg)
        {
            var cfg = ArgyllBridge.ActiveConfig;
            if (cfg != null && !cfg.EnableLog) return;
            try
            {
                var dir = ArgyllConfig.GetUserDataDir();
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "argyll_bridge.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
