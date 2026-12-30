using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Extra steps at the end of a calibration on the NZ laser models (NZ7, NZ8, NZ9, NZ500, NZ700, NZ800, NZ900): measure AutoCal's result as watched and correct it.
    ///
    /// Colors: AutoCal measures a color matrix at each of four laser levels and never checks the mix the projector makes
    /// of them (see <see cref="ColorMath"/>). Greys: its darkest gamma reading is far brighter than 3% grey, so it guesses
    /// the greys below that, and it doesn't know how the projector decodes near black (see <see cref="GreyFit"/>).
    ///
    /// Everything is tried in the projector's working memory, with calls AutoCal itself uses. Corrected greys go into
    /// AutoCal's own table fields, which SAVE stores. Corrected colors go where AutoCal's color stage already put its own:
    /// it backed up what was there, and that goes back when the user leaves without SAVE (AutoCal 14 does it, for AutoCal 13 see
    /// <see cref="OnLeaving"/>). If a correction doesn't measure better, or anything fails or is stopped, AutoCal's own result
    /// goes back.
    ///
    /// Sending the tables takes a minute and showing a pattern takes seconds, so both are kept to what's needed: the tables
    /// go out twice, before measuring and with everything corrected, and a last short look decides whether it stays. Each
    /// other LD Power that was picked takes them once more, while the color settles.
    /// </summary>
    public static class ResultFix
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly string[] TableFields = { "p1Red", "p1Green", "p1Blue" };

        /// <summary>
        /// The greys measured, brightest first, out of 4095: 87.5% to 1.6%. Dark readings are slow, and the panel's curve is
        /// smooth, so more of them add little. The bright ones also catch what AutoCal's spline misses between the steps of
        /// Gamma Step Speed. Neighbors share a byte where they can, which shows them faster.
        /// </summary>
        private static readonly int[] GreyLevels = { 3583, 3071, 2559, 2047, 1535, 1023, 767, 511, 255, 190, 143, 98, 66 };
        /// <summary>The greys checked afterwards, in between: 56% to 2%.</summary>
        private static readonly int[] CheckLevels = { 2303, 1279, 383, 164, 82 };
        private const int FullDrive = 4095;
        private const int WhitePattern = 8;

        /// <summary>A correction is kept only if the average error drops by at least this much (ΔE ITP).</summary>
        private const double WorthKeeping = 0.15;
        /// <summary>Colors get a second pass while the average error is above this.</summary>
        private const double ColorsGoodEnough = 0.4;
        private const int ColorPasses = 2;
        /// <summary>
        /// Greys are corrected and checked once more if they would still average more than this once the projector has settled.
        /// In simulation 9 in 10 come out under 1.1, and going on from there gains nothing.
        /// </summary>
        private const double GreysGoodEnough = 1.2;

        /// <summary>Waits, in ms, after a pattern goes up and after new tables or colors. The tests shorten them.</summary>
        internal static int DarkSettle = 3000, BrightSettle = 2000, WriteSettle = 3000, WriteGap = 20;
        /// <summary>After another LD Power, in ms: how often white is read, and the shortest and the longest wait.</summary>
        internal static int SettleStep = 4000, SettleSpan = 90000, SettleMost = 600000;
        /// <summary>White has settled when the average of this many readings matches the ones before. A single one jumps by 0.001 in y.</summary>
        private const int SettleReadings = 6;
        /// <summary>
        /// When the laser goes up, the dark end of the panels takes 10 minutes or more to calm down: a 20% grey read 31% too
        /// bright at LD Power 50 (NZ500, Dec 27). Every color but white needs a little of the other channels, so they are off
        /// as well, by up to 8, while white looks fine. Going down does it much less. In ms: how often the grey is read, the
        /// shortest wait, after how long it only has to stand still, and the longest wait.
        /// </summary>
        internal static int GreyStep = 30000, GreyLeast = 600000, GreyLong = 900000, GreyMost = 1800000;
        private const int DarkGrey = 819;
        /// <summary>How far that grey may be from what it is at the LD Power of the calibration. With corrected greys it settles within 3%.</summary>
        private const double GreyClose = 0.06, GreyStill = 0.02;
        /// <summary>
        /// AutoCal's color stage ends at the lowest laser level too. In ms, how long after its last reading colors are measured
        /// at the earliest.
        /// </summary>
        internal static int RestAfterDim = 600000;
        private static DateTime _dimUntil;
        private static bool _colorStage;
        /// <summary>The color correction is on for this calibration, so leaving without SAVE has to bring the earlier colors back.</summary>
        private static bool _colorsWanted;
        /// <summary>
        /// The color slots an unsaved calibration has written over, as they were before it, or null. Kept until they are put
        /// back or the calibration is saved, also when it was stopped and started again.
        /// </summary>
        private static EarlierColors _earlier;
        /// <summary>
        /// A calibration was started and hasn't come to its end. So nothing was saved since, even if AutoCal's flag is down:
        /// it takes that down for a moment to make a new copy.
        /// </summary>
        private static bool _unfinished;
        /// <summary>What to put back if this calibration breaks off while the laser is changed, or null. Also in a file.</summary>
        private static CrashNote _note;
        /// <summary>AutoCal's calibration screen, and the one the last note is from.</summary>
        private static object _screen, _noteScreen;
        /// <summary>In ms, between the two steps of letting go of the laser. AutoCal waits as long.</summary>
        internal static int LetGoWait = 10000;
        private static readonly object Gate = new object();
        private static readonly ManualResetEvent Idle = new ManualResetEvent(true);
        private static volatile bool _stop;

        // The gamma stage's readings at no drive and at full drive, per channel: the panel's own colors.
        private static readonly List<double[]>[] Dark = { new List<double[]>(), new List<double[]>(), new List<double[]>() };
        private static readonly List<double[]>[] Full = { new List<double[]>(), new List<double[]>(), new List<double[]>() };
        private static int _channel = -1, _step;
        private static List<Outcome> _outcomes;
        /// <summary>What the color step multiplied the matrix of each laser level by, or null.</summary>
        private static double[][,] _colorChange;
        /// <summary>The LD Power that couldn't be put back, or -1.</summary>
        private static int _ldPowerLost = -1;
        /// <summary>After Stop, AutoCal's own colors or gamma couldn't be put back.</summary>
        private static bool _undoFailed;
        /// <summary>What to say in AutoCal's log box once its own header is in it, or null.</summary>
        private static Action _notice;

        private sealed class Stopped : Exception
        {
            public Stopped() : base("stopped") { }
        }

        /// <summary>The projector can't show its lowest laser level. The other levels aren't affected.</summary>
        private sealed class NoLowestLevel : Exception
        {
            public NoLowestLevel(string why) : base(why) { }
        }

        internal enum Result { Corrected, Unchanged, NotCorrected }

        /// <summary>How one step came out. <see cref="Name"/> is "colors" or "greys".</summary>
        internal sealed class Outcome
        {
            public string Name, Reason;
            public Result Result;
            public double Before, After;
            /// <summary>Before is worked out from the readings, not measured.</summary>
            public bool Estimated;
            /// <summary>AutoCal's own result couldn't be put back either, so the projector may hold a mix.</summary>
            public bool Mixed;
            /// <summary>The laser power was changed at some point, so the picture needs a while to settle.</summary>
            public bool LaserMoved;
            /// <summary>The colors at each LD Power, this calibration's first.</summary>
            public readonly List<LevelOutcome> Levels = new List<LevelOutcome>();
            /// <summary>The greys at the other laser levels on average, if the gamma curve was made for all of them, or null.</summary>
            public LevelOutcome Others;
        }

        internal sealed class LevelOutcome
        {
            public int LdPower;
            public double Before, After;
        }

        // ---------- hooks called by the patched AutoCal ----------

        /// <summary>Start of doCalib.DoCalib_SCORPIO or DoCalib_LEO3_LD. A correction that can't run with these settings says so now, not half an hour later.</summary>
        public static void OnCalibrationStart(object form)
        {
            // Neither Stop nor a lost connection brings the earlier colors back, so the next calibration goes on with that copy.
            bool unsaved = HasBackup(), other, sameScreen;
            lock (Gate)
            {
                sameScreen = form != null && ReferenceEquals(_noteScreen, form);
                other = _earlier != null && !IsThisProjector(_earlier);
                if (other || !(unsaved || _unfinished)) _earlier = null;
                _unfinished = true;
                _note = null;
                _screen = form;
                _stop = false;
                _channel = -1;
                _dimUntil = default(DateTime);
                _colorStage = _colorsWanted = false;
                _outcomes = null;
                _undoFailed = false;
                _colorChange = null;
                _notice = null;
                _ldPowerLost = -1;
                foreach (var l in Dark.Concat(Full)) l.Clear();
            }
            FinishAtStart(form as Form, sameScreen);
            try
            {
                if (other)
                {
                    // Another projector's colors, from a calibration that lost its connection.
                    var pj = new Projector();
                    pj.DropBackup();
                    pj.ClearBackup();
                    unsaved = false;
                }
                var cfg = ArgyllBridge.ActiveConfig;
                if (cfg == null || !ArgyllBridge.MeasuringWithArgyll()) return;
                Wanted(cfg, out var colors, out var greys);
                bool fresh;
                lock (Gate)
                {
                    _colorsWanted = colors;
                    fresh = _earlier == null;
                }
                // So that nothing from another calibration passes for a copy of this one's.
                if (colors && fresh && !unsaved) new Projector().ClearBackup();
                string why;
                Action notice = null;
                if (colors && (why = WhyNoColors(cfg)) != null) notice += WontRun(form as Form, "colors", why);
                if (greys && (why = WhyNoGreys(out _)) != null) notice += WontRun(form as Form, "greys", why);
                lock (Gate) _notice = notice;
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: couldn't check the settings: " + ex.Message);
            }
        }

        private static Action WontRun(Form form, string name, string why)
        {
            ArgyllBridge.Log("Corrected " + name + ": won't run, " + why + ".");
            return () => Say(form, "\r\n\r\n >>>> Correct " + name + ": won't run, " + why + " \r\n\r\n ");
        }

        /// <summary>The corrections that are on and go with this Calibration Type and Reading mode.</summary>
        private static void Wanted(ArgyllConfig cfg, out bool colors, out bool greys)
        {
            // Ambient can't see the screen, and the ArgyllCMS window says the color correction is off with it.
            colors = cfg.ColorFix && ArgyllBridge.ReadAutoCalField("swColor") is bool c && c && !IsAmbient(cfg);
            greys = cfg.GreyFix && ArgyllBridge.ReadAutoCalField("swGamma") is bool g && g;
        }

        /// <summary>Start of AppControl.gammaCalib_leo3(channel, step): a gamma-stage pattern goes up.</summary>
        public static void OnGammaPattern(int channel, int step)
        {
            lock (Gate)
            {
                _channel = channel;
                _step = step;
                _colorStage = false;
            }
        }

        /// <summary>
        /// Start of AppControl.logCalib_leo3: the readings from here on aren't the gamma or color stage's.
        /// </summary>
        public static void OnOtherPattern() => OtherPattern(false);

        /// <summary>
        /// AutoCal has copied the colors that are stored now, and is about to dim the laser for its color stage. The copy isn't
        /// always one of the slots it will write over: with Reflect to All it copies those of the aperture in use and only then
        /// sets the aperture to 0. Slots it got no answer for are missing as well. Leaving without SAVE would then store zeros.
        /// </summary>
        public static void OnColorsBackedUp()
        {
            try
            {
                // AutoCal's own color stage holds the laser at other currents too, and a crash or Stop would leave it there.
                if (ArgyllBridge.MeasuringWithArgyll()) OpenNote();
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: couldn't note the LD Power: " + Message(ex) + ".");
            }
            EarlierColors earlier;
            lock (Gate)
            {
                if (!_colorsWanted) return;
                earlier = _earlier;
            }
            try
            {
                earlier = new Projector().CheckBackup(earlier);
                lock (Gate) _earlier = earlier;
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: no copy of the earlier colors: " + Message(ex) + ".");
            }
        }

        /// <summary>Just before each of the color stage's readings.</summary>
        public static void OnColorPattern() => OtherPattern(true);

        private static void OtherPattern(bool colorStage)
        {
            Action notice;
            if (!colorStage) CloseNote(); // After its color stage AutoCal has let go of the laser.
            lock (Gate)
            {
                _channel = -1;
                _colorStage = colorStage;
                notice = _notice;
                _notice = null;
            }
            notice?.Invoke();
        }

        /// <summary>Every reading AutoCal takes. Keeps the gamma stage's darkest and brightest.</summary>
        internal static void OnReading(double x, double y, double z)
        {
            lock (Gate)
            {
                if (_colorStage) _dimUntil = DateTime.UtcNow;
                if (_channel < 0 || _channel > 2) return;
                var v = new[] { x, y, z };
                if (_step == 0) Dark[_channel].Add(v);
                // The last step is full drive. How many there are depends on Gamma Step, so keep the brightest.
                var full = Full[_channel];
                if (full.Count == 0 || y > full[0][1])
                {
                    full.Clear();
                    full.Add(v);
                }
            }
        }

        /// <summary>
        /// Just before AutoCal writes "finish time" in its log: the calibration is over, the closing sweep is done and
        /// AutoCal has put the picture back the way it is watched.
        /// </summary>
        public static void OnFinishing(object form)
        {
            lock (Gate) _unfinished = false;
            CloseNote();
            var cfg = ArgyllBridge.ActiveConfig;
            if (cfg == null || !(cfg.ColorFix || cfg.GreyFix) || !ArgyllBridge.MeasuringWithArgyll())
                return;
            Idle.Reset();
            KeepAwake(true);
            AppDomain.CurrentDomain.UnhandledException += OnCrash;
            try
            {
                Run(form as Form, cfg);
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: " + ex);
            }
            finally
            {
                KeepAwake(false);
                if (_stop) PutLowLatencyBack(form);
                Idle.Set();
                AppDomain.CurrentDomain.UnhandledException -= OnCrash;
            }
        }

        /// <summary>
        /// Low Latency and Clear Motion Drive. On every model but the NZ500 and NZ700, AutoCal switches them off for the whole
        /// calibration, the corrections included, and back on after it. Stop would leave them off. These are its own two calls.
        /// </summary>
        private static void PutLowLatencyBack(object form)
        {
            try
            {
                new Projector().PutLowLatencyBack(ScreenField(form, "cmd_status_before"), ScreenField(form, "ll_status_before"));
                foreach (var name in new[] { "cmd_status_before", "ll_status_before" })
                    form?.GetType().GetField(name, Flags)?.SetValue(form, 0);
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: couldn't put Low Latency back: " + Message(ex) + ".");
            }
        }

        /// <summary>What AutoCal's calibration screen remembers to put back, or 0.</summary>
        private static int ScreenField(object form, string name) =>
            form?.GetType().GetField(name, Flags)?.GetValue(form) is int before ? before : 0;

        /// <summary>
        /// Another part of AutoCal crashed, and it is about to end. The corrections run on their own thread, so there is still
        /// time to undo them, the same way as after Stop.
        /// </summary>
        private static void OnCrash(object sender, UnhandledExceptionEventArgs e)
        {
            if (!e.IsTerminating || Idle.WaitOne(0)) return;
            ArgyllBridge.Log("Corrections: AutoCal crashed, undoing them first: " + (e.ExceptionObject as Exception)?.Message);
            WaitForUndo();
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        /// <summary>The PC must not go to sleep while the laser is on another level. Ends with the thread at the latest.</summary>
        private static void KeepAwake(bool on)
        {
            const uint Continuous = 0x80000000, SystemRequired = 1;
            try { SetThreadExecutionState(on ? Continuous | SystemRequired : Continuous); }
            catch (EntryPointNotFoundException) { }
        }

        /// <summary>
        /// Right before AutoCal aborts its calibration thread (Stop, back, closing the window). Lets the step put AutoCal's
        /// own result back first: aborting it halfway through a table would leave the projector with a mix.
        /// </summary>
        public static void BeforeAbort()
        {
            if (Idle.WaitOne(0))
            {
                TellAfterStop(); // Stop right between the end of the step and the result screen.
                return;
            }
            using (Prompt.Busy("Stopping", "Undoing the corrections", "This can take about 2 minutes. Keep the projector on."))
                WaitForUndo();
            TellAfterStop();
        }

        private static void WaitForUndo()
        {
            _stop = true;
            // The reading in progress ends by itself (a dark one can take 25 seconds), then the tables take about a minute.
            for (int i = 0; i < 600; i++)
            {
                // A question from the meter, like where to put it, would keep the step waiting.
                ArgyllBridge.DismissMeterPrompts();
                if (Idle.WaitOne(500)) return;
            }
            ArgyllBridge.Log("Corrections: the step didn't stop in time.");
        }

        /// <summary>
        /// The calibration screen is closing some other way than with its own buttons, before AutoCal sends the projector
        /// anything else. Two threads sending at once would take each other's answers.
        /// </summary>
        public static void BeforeClosing()
        {
            if (!Idle.WaitOne(0)) BeforeAbort();
        }

        /// <summary>
        /// Leaving a calibration without SAVE in AutoCal 13. Both versions store new colors right away and keep a copy of the
        /// earlier ones, but only AutoCal 14 puts those back, at these same places. AutoCal 13 has the function for it too
        /// (resetM2BankLeo3) and never calls it. It must not be used: except for the first slot, it writes to the addresses of
        /// older models. So this stores them the way Import does. SAVE throws the copy away.
        /// </summary>
        public static void OnLeaving()
        {
            bool wanted;
            var earlier = TakeEarlier(out var unsaved);
            lock (Gate) wanted = _colorsWanted;
            if (!unsaved) return;
            try
            {
                var pj = new Projector();
                pj.DropBackup(); // However this goes, a later calibration must not put this copy back.
                if (!wanted) return;
                if (earlier == null)
                {
                    ArgyllBridge.Log("Corrections: left without SAVE, but there is no copy of the earlier colors. AutoCal's new ones stay.");
                    TellNotBack(NoCopy);
                    return;
                }
                using (Prompt.Busy("Leaving", "Putting your earlier colors back", "This takes a few seconds. Keep the projector on."))
                    pj.RestoreEarlierColors(earlier);
                ArgyllBridge.Log("Corrections: left without SAVE, the earlier colors are back.");
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: left without SAVE, the earlier colors couldn't be put back: " + Message(ex));
                TellNotBack("The projector didn't answer, so its colors may be a mix. Check the connection, then calibrate again.");
            }
        }

        /// <summary>Also true when another projector is connected by now.</summary>
        private const string NoCopy = "There's no copy of them for this projector. If you just calibrated it, the new colors stay on it until you calibrate again.";

        /// <summary>On a thread of its own, so that AutoCal can go on closing its screen.</summary>
        private static void TellNotBack(string details) =>
            new Thread(() => Prompt.Tell(null, "Corrections", "Your earlier colors couldn't be put back", details, PromptIcon.Error))
                { IsBackground = true }.Start();

        /// <summary>
        /// Just before AutoCal 14 puts the earlier colors back itself, on leaving without SAVE. A copy it never made is all
        /// zeros, and a slot with those shows no picture.
        /// </summary>
        public static void OnRestoring()
        {
            var earlier = TakeEarlier(out var unsaved);
            try
            {
                new Projector().CheckBeforeRestore(unsaved ? earlier : null);
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                ArgyllBridge.Log("Corrections: couldn't check AutoCal's copy of the earlier colors: " + Message(ex) + ".");
            }
        }

        /// <summary>AutoCal's own flag: it has a copy of the earlier colors, and the calibration isn't saved.</summary>
        private static bool HasBackup() => ArgyllBridge.ReadAutoCalField("spi_m2data_reset_flag") is bool kept && kept;

        /// <summary>For leaving without SAVE: the copy, which is used up with this. Null when it isn't this projector's.</summary>
        /// <param name="unsaved">There is something to put back.</param>
        private static EarlierColors TakeEarlier(out bool unsaved)
        {
            unsaved = HasBackup();
            lock (Gate)
            {
                var earlier = IsThisProjector(_earlier) ? _earlier : null;
                unsaved |= _unfinished && earlier != null;
                _earlier = null;
                return earlier;
            }
        }

        /// <summary>
        /// AutoCal doesn't read the serial number, the user types it in. So the model and the address count too, in case only
        /// one of them was changed for another projector.
        /// </summary>
        private static string ThisProjector()
        {
            var at = ArgyllBridge.ReadAutoCalField("current_num");
            int i = at == null ? -1 : Convert.ToInt32(at);
            var serial = ArgyllBridge.ReadAutoCalField("serial_number") is string[] all && i >= 0 && i < all.Length ? all[i] : null;
            var address = ArgyllBridge.ReadAutoCalField("IP_adrs");
            return serial + "|" + ArgyllBridge.ReadAutoCalField("pj_type") + "|" + (address is Array parts ? string.Join(".", parts.Cast<object>()) : address);
        }

        private static bool IsThisProjector(EarlierColors copy) => copy != null && copy.Projector == ThisProjector();

        // ---------- a calibration that broke off ----------

        /// <summary>
        /// What a calibration has changed on the projector, during AutoCal's color stage and the corrections. AutoCal only
        /// remembers it as long as it runs, so it is in a file too, in case AutoCal or the PC crashes.
        /// </summary>
        private sealed class CrashNote
        {
            public string Projector;
            /// <summary>AutoCal's code for the picture mode. LD Power and the settings below belong to it.</summary>
            public string Mode;
            /// <summary>The LD Power to go back to, and those the patch has set since. -1 when that isn't known.</summary>
            public int LdPower = -1;
            public List<int> Sent = new List<int>();
            /// <summary>What Dynamic Control, Clear Motion Drive and Low Latency were at. 0 or less is off, or not touched.</summary>
            public int Dynamic, MotionDrive, LowLatency;

            public string ToText() => string.Join("\r\n", Projector, Mode, Text(LdPower), string.Join(" ", Sent.Select(Text)), Text(Dynamic), Text(MotionDrive), Text(LowLatency), "end");

            private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

            /// <returns>Null when it is damaged.</returns>
            public static CrashNote FromText(string text)
            {
                var lines = text.Split('\n').Select(l => l.Trim()).ToArray();
                if (lines.Length != 8 || lines[7] != "end") return null;
                var numbers = new List<int>();
                foreach (var word in new[] { lines[2], lines[4], lines[5], lines[6] }.Concat(lines[3].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)))
                {
                    if (!int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) return null;
                    numbers.Add(number);
                }
                return numbers[0] < 0 || numbers[0] > 100 ? null : new CrashNote { Projector = lines[0], Mode = lines[1], LdPower = numbers[0], Dynamic = numbers[1],
                    MotionDrive = numbers[2], LowLatency = numbers[3], Sent = numbers.Skip(4).ToList() };
            }
        }

        /// <summary>How putting a projector back came out.</summary>
        private sealed class PutBack
        {
            public int LdPower;
            /// <summary>LD Power and the other settings are back too, not only the laser and the picture.</summary>
            public bool Settings;
            /// <summary>The projector still reports a laser current as if it was held. Only the NZ500's readings are known.</summary>
            public bool MaybeHeld;
        }

        internal static string CrashNoteFolder = ArgyllConfig.GetUserDataDir();

        /// <summary>One for each projector. The address isn't part of it: it can change, and a wrong guess does no harm here.</summary>
        private static string CrashNotePath(string projector) => Path.Combine(CrashNoteFolder,
            "unfinished-calibration-" + new string(projector.Where(c => c < 128 && char.IsLetterOrDigit(c)).ToArray()) + ".txt");

        private static string NoteProjector()
        {
            var all = ThisProjector();
            return all.Substring(0, all.LastIndexOf('|'));
        }

        /// <summary>Before the laser is changed for the first time. Nothing without an LD Power to go back to: then the patch doesn't change it.</summary>
        private static void OpenNote()
        {
            if (_note != null) return;
            var pj = new Projector();
            int power = pj.LdPower();
            if (power < 0) return;
            _note = new CrashNote
            {
                Projector = NoteProjector(),
                Mode = pj.PictureMode(),
                LdPower = power,
                Dynamic = ArgyllBridge.ReadAutoCalField("dynamic_ctrl_status_before") is int d ? d : 0,
                MotionDrive = ScreenField(_screen, "cmd_status_before"),
                LowLatency = ScreenField(_screen, "ll_status_before")
            };
            _noteScreen = _screen;
            WriteNote();
        }

        private static void WriteNote()
        {
            var path = CrashNotePath(_note.Projector);
            try
            {
                Directory.CreateDirectory(CrashNoteFolder);
                // On the disk before it takes the old one's place: the PC may go down right here.
                var next = path + ".new";
                using (var file = new FileStream(next, FileMode.Create, FileAccess.Write))
                {
                    var bytes = Encoding.UTF8.GetBytes(_note.ToText());
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(next, path, null);
                else File.Move(next, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ArgyllBridge.Log("Corrections: couldn't note the LD Power: " + ex.Message);
            }
        }

        /// <summary>The laser is back.</summary>
        private static void CloseNote()
        {
            // The NP5's calibration comes through here as well, and doesn't start with OnCalibrationStart.
            if (_note == null || _note.Projector != NoteProjector()) return;
            _note = null;
            DeleteNote();
        }

        private static void DeleteNote()
        {
            try { File.Delete(CrashNotePath(NoteProjector())); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ArgyllBridge.Log("Corrections: couldn't delete the note about the LD Power: " + ex.Message);
            }
        }

        /// <summary>This projector's, or null. One that is damaged still says that something broke off.</summary>
        private static CrashNote ReadNote()
        {
            var path = CrashNotePath(NoteProjector());
            if (!File.Exists(path)) return null;
            CrashNote note = null;
            try { note = CrashNote.FromText(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return note ?? new CrashNote { Projector = NoteProjector() };
        }

        /// <summary>
        /// Before the meter dialog opens, when AutoCal is already connected: if the last calibration broke off while the laser
        /// was changed or during the corrections (a crash, or Stop in AutoCal's color stage), puts everything back.
        /// </summary>
        internal static void FinishBrokenOff(IWin32Window owner)
        {
            const string Title = "Corrections";
            while (true)
            {
                var note = ReadNote();
                if (note == null) return;
                PutBack done = null;
                try
                {
                    using (Prompt.Busy(Title, "Putting the projector back", "The last calibration left it changed. This can take half a minute."))
                        done = new Projector().PutBackAfterCrash(note, true);
                    ArgyllBridge.Log("Corrections: the last calibration left the projector changed. " + (done.Settings ? "Back at" : "The laser is let go, settings not touched,") +
                        " LD Power " + done.LdPower + ".");
                }
                catch (Exception ex) when (!(ex is ThreadAbortException))
                {
                    ArgyllBridge.Log("Corrections: the last calibration left the projector changed, and it couldn't be put back: " + Message(ex) + ".");
                }
                if (done == null)
                {
                    if (Prompt.Confirm(owner, Title, "The projector couldn't be put back", "The last calibration left the laser power changed, so the picture may be " +
                            "too dark or too bright. Check the connection to the projector.\n\nIf you cancel, you're asked again the next time you click ArgyllCMS.",
                            "Try Again", PromptIcon.Warning))
                        continue;
                    return;
                }
                if (done.MaybeHeld && Prompt.Show(owner, Title, "Is the picture still too dark?", "The last calibration left the laser power changed. The patch put it back, " +
                        "but the projector reports another laser power than expected.", PromptIcon.Warning, 0, "Try Again", "No") == 0)
                    continue;
                _note = null;
                DeleteNote();
                Prompt.Tell(owner, Title, "The last calibration left the projector changed", (done.Settings
                        ? "The patch just put it back: LD Power is at " + done.LdPower + ", and the test pattern is gone."
                        : "The patch let go of the laser and took the test pattern down. Check LD Power, Dynamic Control and Low Latency yourself, in the picture " +
                          "mode you calibrated." + (note.LdPower < 0 ? "" : " LD Power was at " + note.LdPower + " there.")) + "\n\nIf that calibration didn't finish, your colors may be off until you calibrate again.", PromptIcon.Information);
                return;
            }
        }

        /// <summary>
        /// The same when a calibration starts without that: pressing START again after Stop, or with another meter. AutoCal
        /// would measure its gamma with the laser still held, and take Clear Motion Drive for off.
        /// </summary>
        /// <param name="sameScreen">Otherwise the user has just seen LD Power on the settings page, so it stays as it is.</param>
        private static void FinishAtStart(Form form, bool sameScreen)
        {
            try
            {
                var note = ReadNote();
                if (note == null) return;
                Say(form, "\r\n\r\n >>>> Put the laser power back after the last calibration \r\n\r\n ");
                var done = new Projector().PutBackAfterCrash(note, sameScreen);
                DeleteNote();
                ArgyllBridge.Log("Corrections: the last calibration left the projector changed, put back before this one. LD Power " + done.LdPower + ".");
                if (!done.Settings)
                    Say(form, "\r\n Check LD Power" + (note.LdPower < 0 ? "" : " (it was at " + note.LdPower + ")") +
                        ", Dynamic Control and Low Latency in the picture mode of that calibration \r\n\r\n ");
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                Say(form, "\r\n It couldn't be put back. Press Stop, check the connection to the projector and start again \r\n\r\n ");
                ArgyllBridge.Log("Corrections: the last calibration left the projector changed, and it couldn't be put back: " + Message(ex) + ".");
            }
        }

        private static void TellAfterStop()
        {
            int lost;
            bool failed;
            lock (Gate)
            {
                lost = _ldPowerLost;
                failed = _undoFailed;
                _ldPowerLost = -1;
                _undoFailed = false;
            }
            if (lost < 0 && !failed) return;
            var what = failed ? "AutoCal's own result couldn't be put back" : "LD Power couldn't be put back";
            var details = (failed ? "The projector stopped answering, so its colors and gamma may be a mix. Check the connection, then calibrate " +
                "again." : "") + (failed && lost >= 0 ? "\n\n" : "") + (lost >= 0 ? LdPowerLost(lost) : "");
            // Not on this thread: AutoCal aborts its calibration right after this returns, and until then it must not go on.
            new Thread(() => Prompt.Tell(null, "Corrections", what, details, failed ? PromptIcon.Error : PromptIcon.Warning))
                { IsBackground = true }.Start();
        }

        // The note is still there, see FinishBrokenOff.
        private static string LdPowerLost(int power) => "The picture may be too dark or too bright. Check the connection, then go back to Select Sensor and click " +
            "ArgyllCMS. That puts LD Power back to " + power + ".";

        /// <summary>"LD Power 67", or nothing when AutoCal doesn't know it.</summary>
        private static string LevelName(int power) =>
            power == ArgyllConfig.BelowLdPower0 ? "below LD Power 0" : power < 0 ? "" : "LD Power " + power;

        /// <summary>
        /// SAVE with Calib. Result set to "Reflect to All", in resultCalib.saveColor_RtA_LD: just before each matrix is
        /// stored. AutoCal works out one for every aperture and filter position at each laser level from its own readings,
        /// this calibration's position included, so each gets the change the color step made for its laser level.
        /// </summary>
        public static void OnReflectColors()
        {
            double[][,] change;
            lock (Gate) change = _colorChange;
            if (change == null) return;
            try
            {
                var level = new Projector().LevelToStore();
                var m2 = (ushort[])ArgyllBridge.ReadAutoCalField("dataM2");
                ColorMath.ToWords(ColorMath.Mul(ColorMath.FromWords(m2, 0, 4096), change[level]), 4096).CopyTo(m2, 0);
            }
            catch (Exception ex)
            {
                ArgyllBridge.Log("Corrected colors: couldn't correct a matrix for Reflect to All: " + ex.Message);
            }
        }

        /// <summary>End of resultCalib's Load: once the result screen is up, says how the corrections came out.</summary>
        public static void OnResultScreen(object resultForm)
        {
            List<Outcome> outcomes;
            lock (Gate)
            {
                _unfinished = false; // The only screen with SAVE, and after that nothing may be put back.
                outcomes = _outcomes;
                _outcomes = null;
            }
            if (outcomes == null || outcomes.Count == 0 || !(resultForm is Form form) || form.IsDisposed) return;
            var icon = Describe(outcomes, out var instruction, out var details);
            int lost;
            lock (Gate)
            {
                lost = _ldPowerLost;
                _ldPowerLost = -1;
            }
            if (lost >= 0) details += "\n\nLD Power couldn't be put back. " + LdPowerLost(lost);
            Prompt.WhenShown(form, () => Prompt.Tell(form, "Corrections", instruction, details, icon));
        }

        /// <summary>The result message: what was corrected, then what wasn't and why, then what to do.</summary>
        internal static PromptIcon Describe(List<Outcome> all, out string instruction, out string details)
        {
            var good = all.Where(o => o.Result == Result.Corrected).ToList();
            var same = all.Where(o => o.Result == Result.Unchanged).ToList();
            var bad = all.Where(o => o.Result == Result.NotCorrected).ToList();
            string Names(List<Outcome> l) => string.Join(" and ", l.Select(o => o.Name));
            string Capital(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);

            var mixed = bad.FirstOrDefault(o => o.Mixed);
            if (mixed != null)
            {
                instruction = "Don't save this calibration";
                details = Capital(mixed.Reason) + " while the " + mixed.Name + " were being corrected, and AutoCal's own result couldn't be put back.\n\n" +
                    "Leave this screen without pressing SAVE, then calibrate again.";
                return PromptIcon.Error;
            }

            var parts = new List<string>();
            string Line(string name, bool about, double before, double after) =>
                Invariant($"\u2022 {Capital(name)}: {(about ? "about " : "")}{before:0.0} before, {after:0.0} now");
            if (good.Count > 0)
                parts.Add("Average error (\u0394E ITP, lower is better):\n" + string.Join("\n", good.SelectMany(o => o.Levels.Count < 2
                    ? new[] { Line(o.Name, o.Estimated, o.Before, o.After) }
                    : o.Levels.Select(l => Line(o.Name + (l.LdPower == ArgyllConfig.BelowLdPower0 ? " " : " at ") + LevelName(l.LdPower), true, l.Before, l.After)))));
            if (good.Concat(same).FirstOrDefault(o => o.Others != null) is Outcome shared)
                parts[parts.Count - 1] += "\n" + Line("greys at the other laser levels", true, shared.Others.Before, shared.Others.After);
            if (same.Count > 0)
                parts.Add("The " + Names(same) + " are already as close as this can get them.");
            foreach (var why in bad.GroupBy(o => o.Reason))
                parts.Add((good.Count > 0 || same.Count > 0 ? "The " + Names(why.ToList()) + " weren't corrected. " : "") + Capital(why.Key) + ".");
            if (good.Count > 0)
                parts.Add("Press SAVE to keep the corrections. The graphs on this screen were measured before them.");
            else if (bad.Count > 0)
                parts.Add("AutoCal's own calibration isn't affected.");
            if (good.Any(o => o.LaserMoved))
                parts.Add("The laser power changed during the calibration, and the dark greys can take an hour to settle. Wait that long before you measure anything.");

            instruction = good.Count > 0 ? Capital(Names(good)) + " corrected"
                : bad.Count > 0 ? Capital(Names(bad)) + " weren't corrected"
                : "No corrections needed";
            details = string.Join("\n\n", parts);
            return bad.Count > 0 ? PromptIcon.Warning : PromptIcon.Information;
        }

        // ---------- the steps ----------

        private static void Run(Form form, ArgyllConfig cfg)
        {
            bool gammaRan = ArgyllBridge.ReadAutoCalField("swGamma") is bool g && g;
            bool ambient = IsAmbient(cfg);
            Wanted(cfg, out var colors, out var greys);
            if (!colors && !greys) return; // This calibration has nothing to correct, so there is nothing to tell.

            var outcomes = new List<Outcome>();
            string why;
            double gamma = 0;
            if (colors && (why = WhyNoColors(cfg) ?? WhyNoStoredColors()) != null)
            {
                NotCorrected(outcomes, form, "colors", why);
                colors = false;
            }
            if (greys && (why = WhyNoGreys(out gamma) ?? WhyNoGammaReadings()) != null)
            {
                NotCorrected(outcomes, form, "greys", why);
                greys = false;
            }
            if ((colors || greys) && !Correct(form, cfg, outcomes, colors, greys, gammaRan, gamma, ambient)) return;
            lock (Gate) _outcomes = outcomes;
        }

        /// <returns>False when the user stopped it: then there is nothing to report.</returns>
        private static bool Correct(Form form, ArgyllConfig cfg, List<Outcome> outcomes, bool colors, bool greys, bool gammaRan,
            double gamma, bool ambient)
        {
            var pj = new Projector();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ushort[][] own = null, now = null;
            ColorWork work = null;
            bool changed = false, sent = false, finished = false;
            try
            {
                pj.ShowPattern();
                GreyFit fit = null;
                if (gammaRan)
                {
                    own = now = pj.ReadTables();
                    if (greys)
                        greys = Try(outcomes, form, "greys", () =>
                        {
                            fit = new GreyFit(own, FirstGammaStep(), Native(out var black), black, gamma);
                            // Already close, so the readings land near the light they are meant for.
                            now = fit.Tables(pj.LikelyWhite());
                        });
                    // AutoCal sent this calibration's gamma too, but once it takes its own test pattern down after the closing
                    // sweep, the projector is back on the gamma stored in it.
                    Say(form, "\r\n\r\n >>>> Send gamma data to projector \r\n\r\n ");
                    sent = true;
                    pj.WriteTables(now, true);
                    Pause(WriteSettle);
                }

                if (ArgyllBridge.ReadAutoCalField("swColor") is bool colorRan && colorRan) RestAfterColorStage(form);
                if (colors)
                    colors = Try(outcomes, form, "colors", () =>
                    {
                        Say(form, "\r\n\r\n >>>> Correct colors \r\n ");
                        var start = StartColors(pj, cfg);
                        changed = TuneColors(pj, form, start, pj.LdPower());
                        work = start;
                    });

                double[] white = null;
                var next = now;
                if (greys)
                {
                    greys = Try(outcomes, form, "greys", () =>
                    {
                        Say(form, "\r\n\r\n >>>> Correct greys \r\n\r\n measuring ");
                        MeasureGreys(pj, form, fit, now, GreyLevels, 0, ambient, out white);
                        fit.Update();
                        next = fit.Tables(fit.ShareOf(white));
                    });
                    if (!greys) next = own;
                }

                bool stored = work != null && changed;
                if (stored && !Try(outcomes, form, "colors", () =>
                    {
                        Say(form, "\r\n\r\n >>>> Store colors \r\n\r\n ");
                        work.Store(pj, work.Best());
                    }))
                {
                    work.PutBack(pj);
                    work = null;
                }
                // Making the projector use the stored colors also loads the gamma stored in it.
                if (gammaRan && (stored || !ReferenceEquals(next, now)))
                    now = SendOr(pj, form, outcomes, next, own, ref greys);
                Pause(WriteSettle);
                var checkedWith = now;

                if (work != null && stored && !Try(outcomes, form, "colors", () => CheckColors(pj, form, work)))
                {
                    work.PutBack(pj);
                    work = null;
                    if (gammaRan) now = SendOr(pj, form, outcomes, now, own, ref greys);
                }
                if (greys && !Try(outcomes, form, "greys", () => now = CheckGreys(pj, form, fit, now, own, ambient, outcomes)))
                {
                    pj.PutTablesBack(own);
                    now = own;
                }

                // The colors were tuned before the greys were corrected, and every color but white uses the dark end of the
                // other channels too. A failure here only leaves them as they were.
                bool again = false, newGamma = !stored || !ReferenceEquals(now, checkedWith);
                if (work != null && (greys || !ReferenceEquals(now, checkedWith)))
                    Try(outcomes, form, "colors", () => again = RetuneColors(pj, form, work, newGamma), true);

                // Last, because the greys take about ten minutes to recover from another laser power.
                var others = work == null ? new int[0] : OtherLevels(cfg, work.Levels[0].LdPower);
                if (others.Length > 0 || again)
                {
                    Sharing shared = null;
                    var done = greys ? outcomes.FirstOrDefault(o => o.Name == "greys" && o.Result != Result.NotCorrected) : null;
                    bool fine = Try(outcomes, form, others.Length > 0 ? "colors at the other laser levels" : "colors",
                        () => shared = CorrectOtherLevels(pj, form, work, others, gammaRan ? now : null, own, done == null ? null : fit, outcomes), others.Length == 0);
                    if (pj.PutLdPowerBack() && !fine &&
                        // That failed. The better colors for this LD Power may not be stored yet.
                        !(again && others.Length > 0 && !pj.Mixed && Try(outcomes, form, "colors", () =>
                            CorrectOtherLevels(pj, form, work, new int[0], null, null, null, outcomes), true)) &&
                        // What was stored before is stored again, and has to be in use again too.
                        !Try(outcomes, form, "colors at the other laser levels", () =>
                        {
                            pj.ReloadColors();
                            CheckMix(pj, work, work.Levels[0]);
                        }, true))
                        pj.Mixed = true;
                    if (others.Contains(ArgyllConfig.BelowLdPower0))
                        Try(outcomes, form, "colors at the other laser levels", () => CheckLight(pj, work.Levels[0]), true);
                    if (fine && shared != null)
                    {
                        now = shared.Tables;
                        done.Result = Result.Corrected;
                        done.After = Math.Max(done.After, shared.After[0]);
                        done.Others = new LevelOutcome { Before = shared.Before.Skip(1).Average(), After = shared.After.Skip(1).Average() };
                    }
                    if (gammaRan) now = SendOr(pj, form, outcomes, now, own, ref greys);
                }

                if (gammaRan) pj.SetFields(now);
                if (work != null)
                {
                    FinishColors(outcomes, work);
                    lock (Gate) _colorChange = work.Change();
                }
                finished = true;
                ArgyllBridge.Log(Invariant($"Corrections: done in {clock.Elapsed.TotalMinutes:0.0} minutes."));
            }
            catch (Stopped)
            {
                // Stop leaves the projector as AutoCal's own calibration had it, finished corrections included.
                ArgyllBridge.Log("Corrections: stopped.");
                return false;
            }
            catch (Exception ex) when (!(ex is ThreadAbortException))
            {
                foreach (var name in new[] { colors ? "colors" : null, greys ? "greys" : null })
                    if (name != null && outcomes.All(o => o.Name != name))
                        NotCorrected(outcomes, form, name, Message(ex));
            }
            finally
            {
                // No UI calls here: BeforeAbort holds AutoCal's UI thread until this is through.
                bool late = pj.LdPowerChanged;
                var lost = pj.PutLdPowerBack() && !pj.StillDim ? -1 : work.Levels[0].LdPower;
                if (!finished)
                {
                    work?.PutBack(pj);
                    if (sent) pj.PutTablesBack(own);
                }
                else if (late && gammaRan)
                    pj.PutTablesBack(now); // Letting go of the laser only now has loaded the stored gamma.
                lock (Gate)
                {
                    _ldPowerLost = lost;
                    _undoFailed = pj.Mixed && !finished;
                }
                if (pj.HidePattern() && lost < 0) CloseNote();
            }
            // AutoCal's color stage changes it as well.
            var moved = pj.LaserMoved || ArgyllBridge.ReadAutoCalField("swColor") is bool stage && stage;
            foreach (var o in outcomes) o.LaserMoved = moved;
            if (pj.Mixed)
            {
                if (outcomes.All(o => o.Result != Result.NotCorrected))
                    NotCorrected(outcomes, form, colors ? "colors" : "greys", "the projector didn't answer");
                outcomes.Last(o => o.Result == Result.NotCorrected).Mixed = true;
            }
            return true;
        }

        /// <summary>Runs one part. When it fails, says so, and returns false for the caller to undo it. Stop goes through.</summary>
        /// <param name="keepReason">It failed before, and that reason is the one to tell.</param>
        private static bool Try(List<Outcome> outcomes, Form form, string name, Action part, bool keepReason = false)
        {
            try
            {
                part();
                return true;
            }
            catch (Exception ex) when (!(ex is Stopped) && !(ex is ThreadAbortException))
            {
                var real = (ex as TargetInvocationException)?.InnerException ?? ex;
                if (real is Stopped) throw new Stopped();
                if (keepReason)
                {
                    ArgyllBridge.Log("Corrected " + name + ": " + Message(ex) + ".");
                    return false;
                }
                outcomes.RemoveAll(o => o.Name == name);
                NotCorrected(outcomes, form, name, Message(ex));
                return false;
            }
        }

        /// <summary>Sends the tables. If that fails, AutoCal's own go back and the greys count as not corrected.</summary>
        /// <returns>The tables the projector has now.</returns>
        private static ushort[][] SendOr(Projector pj, Form form, List<Outcome> outcomes, ushort[][] tables, ushort[][] own, ref bool greys)
        {
            Say(form, "\r\n\r\n >>>> Send gamma data to projector \r\n\r\n ");
            void Send()
            {
                try { pj.WriteTables(tables, true); }
                catch (InvalidOperationException) { pj.WriteTables(tables, true); } // One answer can get lost.
            }
            if (!greys)
            {
                Send();
                return tables;
            }
            greys = Try(outcomes, form, "greys", Send);
            if (greys) return tables;
            pj.PutTablesBack(own);
            return own;
        }

        private static void NotCorrected(List<Outcome> outcomes, Form form, string name, string why)
        {
            outcomes.Add(new Outcome { Name = name, Result = Result.NotCorrected, Reason = ArgyllBridge.Shorten(why, 300) });
            Say(form, "\r\n\r\n >>>> Correct " + name + ": not done, " + why + " \r\n");
            ArgyllBridge.Log("Corrected " + name + ": not done, " + why + ".");
        }

        // ---------- colors ----------

        /// <summary>
        /// The LD Powers to measure besides the one of this calibration, which always is: 100 and the four levels the projector
        /// stores a matrix for. Small steps, because the dark end of the panels settles much more slowly after a big one (100
        /// to 33 and on to below 0 left errors of 1.5 to 2.4, NZ500, Dec 28). The lower ones come first, so that the laser goes
        /// up only once. One close to the calibration's own is skipped: it uses nearly the same mix.
        /// </summary>
        private static int[] OtherLevels(ArgyllConfig cfg, int current)
        {
            if (!cfg.AllLevels) return new int[0];
            // When the current one isn't known, none can be set either, and trying says so.
            var far = new[] { 100, 67, 33, 0, ArgyllConfig.BelowLdPower0 }.Where(p => current < 0 || Math.Abs(p - current) > 15).ToArray();
            return far.Where(p => p < current).Concat(far.Where(p => p >= current)).ToArray();
        }

        /// <summary>Why the colors can't be corrected with these settings, or null.</summary>
        private static string WhyNoColors(ArgyllConfig cfg)
        {
            var why = WhyNotSdr();
            if (why != null) return why;
            if (UsesCalibratorMode()) return "color Calibration is set to Calibrator Mode, not Standard Mode";
            var profile = ArgyllBridge.PictureSetting("colorProfile");
            if (profile != "BT.709")
                return "color Profile is " + (profile.Length == 0 ? "something it can't read" : profile) + ", not BT.709";
            var temp = ArgyllBridge.PictureSetting("colorTemp");
            if (temp != "6500K")
                return "color Temp is " + (temp.Length == 0 ? "something it can't read" : temp) + ", not 6500K";
            try { ColorMath.Bt709(cfg.WhiteTargetX, cfg.WhiteTargetY); }
            catch (InvalidOperationException ex) { return ex.Message; }
            return null;
        }

        /// <summary>
        /// Calibrator Mode adds a color matrix for the LD Power in use (NZ800, NZ900), and the projector then uses that instead
        /// of a mix of the four. The NZ500 and NZ700 show the setting too, but AutoCal ignores it there.
        /// </summary>
        private static bool UsesCalibratorMode()
        {
            bool On(string name) => ArgyllBridge.ReadAutoCalField(name) is bool on && on;
            var type = ArgyllBridge.ReadAutoCalField("colorCalibType");
            return type != null && Convert.ToInt32(type) == 1 && !On("b_scorpio_H_flag") && !On("b_scorpio_L_flag");
        }

        /// <summary>Why this calibration's stored colors can't be changed, or null.</summary>
        private static string WhyNoStoredColors()
        {
            // The flag is set once AutoCal has backed up the colors that were there. Only slots there is a copy of get written.
            EarlierColors earlier;
            lock (Gate) earlier = _earlier;
            if (!(ArgyllBridge.ReadAutoCalField("spi_m2data_reset_flag") is bool kept && kept) || earlier == null ||
                !(ArgyllBridge.ReadAutoCalField("bankNo_M2_result") is byte[] banks && banks.SequenceEqual(earlier.Banks)))
                return "there is no backup of your earlier colors, so leaving without SAVE won't bring them back";
            return null;
        }

        /// <summary>The colors at one LD Power.</summary>
        private sealed class Level
        {
            /// <summary>0 to 100, <see cref="ArgyllConfig.BelowLdPower0"/>, or -1 when AutoCal doesn't know it.</summary>
            public int LdPower;
            /// <summary>How much of each stored matrix is in the one in use (see <see cref="ColorMath.Shares"/>).</summary>
            public double[] Shares;
            /// <summary>The last readings, and the matrix that was in use for them.</summary>
            public double[][] Shown;
            public double[,] With;
            /// <summary>The matrix that should be in use here: the best one tried, or the one that was there if it was good.</summary>
            public double[,] Want;
            /// <summary>The light of <see cref="SharedCurve.Levels"/>, black subtracted, or null.</summary>
            public double[][] Greys;
        }

        /// <summary>One gamma curve for every laser level, and the greys' average error at each: with AutoCal's own, and with this.</summary>
        private sealed class Sharing
        {
            public ushort[][] Tables;
            public double[] Before, After;
        }

        /// <summary>AutoCal's own colors, the ones stored now, and what was found out at each LD Power.</summary>
        private sealed class ColorWork
        {
            /// <summary>What AutoCal stored, and the matrix that made at the LD Power of this calibration.</summary>
            public StoredColors Own;
            public ushort[] OwnInUse;
            /// <summary>The stored matrices as they are now, brightest laser level first.</summary>
            public double[][,] Now;
            /// <summary>What feeds the matrices, the picture's own colors (D65), and where they should land.</summary>
            public double[,] M1, Asked, Target;
            /// <summary>The first is the LD Power of this calibration.</summary>
            public readonly List<Level> Levels = new List<Level>();
            private bool _stored;

            /// <summary>
            /// The stored matrices that suit every LD Power measured so far. With only the calibration's own, the others change
            /// as little as they can. Another white than D65 is wanted at every level. With more, the ones between are filled in.
            /// </summary>
            public double[][,] Best()
            {
                var own = Own.Matrices();
                var start = own.Select(m => ColorMath.Mul(m, ColorMath.ToWhite(m, M1, Asked, Target))).ToArray();
                if (Levels.Count > 1)
                    start = ColorMath.FillIn(own, start, M1, Levels.Select(l => (double)l.LdPower).ToArray(),
                        Levels.Select(l => ColorMath.Mul(GreyMath.Invert(ColorMath.Mix(own, l.Shares)), l.Want)).ToArray());
                return ColorMath.Fit(start, Levels.Select(l => l.Shares).ToArray(), Levels.Select(l => l.Want).ToArray());
            }

            /// <summary>What each of AutoCal's own matrices was multiplied by.</summary>
            public double[][,] Change() => Own.Matrices().Zip(Now, (from, to) => ColorMath.Mul(GreyMath.Invert(from), to)).ToArray();

            /// <summary>The average error at an LD Power with these matrices stored, worked out from its last readings.</summary>
            public double Error(Level level, double[][,] stored) => ColorMath.Errors(
                ColorMath.Predict(level.Shown, level.With, ColorMath.Mix(stored, level.Shares), Asked), Target).Average();

            public void Store(Projector pj, double[][,] matrices)
            {
                var words = Words(matrices);
                _stored = true;
                pj.StoreColors(words, Own.Banks);
                pj.ReloadColors();
                Now = new StoredColors { Words = words }.Matrices();
            }

            /// <summary>After a failure: matrices that were stored and checked before.</summary>
            public void GoBackTo(Projector pj, double[][,] matrices)
            {
                pj.PutColorsBack(null, new StoredColors { Words = Words(matrices), Banks = Own.Banks });
                Now = matrices;
            }

            /// <summary>AutoCal's own colors again. If others had been stored, the projector's stored gamma is in use after this.</summary>
            public void PutBack(Projector pj) => pj.PutColorsBack(OwnInUse, _stored ? Own : null);

            private static ushort[] Words(double[][,] matrices) => matrices.SelectMany(m => ColorMath.ToWords(m, 4096)).ToArray();
        }

        private static ColorWork StartColors(Projector pj, ArgyllConfig cfg)
        {
            var own = pj.ReadStoredColors();
            return new ColorWork
            {
                Own = own,
                Now = own.Matrices(),
                OwnInUse = pj.ReadMatrix(2),
                M1 = ColorMath.FromWords(pj.ReadMatrix(1), 0, 8192),
                Asked = ColorMath.Bt709(ColorMath.D65X, ColorMath.D65Y),
                Target = ColorMath.Bt709(cfg.WhiteTargetX, cfg.WhiteTargetY)
            };
        }

        /// <summary>Finds the matrix that brings the colors closest at the LD Power in use. Tried in working memory only.</summary>
        /// <returns>False when the matrix in use is good enough, or nothing measured better.</returns>
        private static bool TuneColors(Projector pj, Form form, ColorWork work, int ldPower)
        {
            Say(form, "\r\n measuring ");
            var at = LevelName(ldPower) + (LevelName(ldPower) == "" ? "" : ", ");
            var original = pj.ReadMatrix(2);
            var found = ColorMath.FromWords(original, 0, 4096);
            var level = new Level { LdPower = ldPower, Shares = ColorMath.Shares(work.Now, found), With = found, Want = found };
            ArgyllBridge.Log("Corrected colors: " + at + "mix of the stored laser levels " +
                string.Join(" ", level.Shares.Select(s => Invariant($"{s:0.00}"))) + ".");
            var own = ColorMath.Mix(work.Own.Matrices(), level.Shares);
            ushort[] live = original, kept = original;
            bool done = false;
            try
            {
                level.Shown = MeasureColors(pj, form);
                var best = ReportColors(at + "before", level.Shown, work.Target);
                for (int pass = 1; pass <= ColorPasses && best > ColorsGoodEnough; pass++)
                {
                    var from = ColorMath.FromWords(live, 0, 4096);
                    var next = ColorMath.Mul(from, ColorMath.Solve(level.Shown, from, work.M1, work.Asked, work.Target));
                    ColorMath.CheckSize(ColorMath.Mul(GreyMath.Invert(own), next), ColorMath.ToWhite(own, work.M1, work.Asked, work.Target));
                    live = ColorMath.ToWords(next, 4096);
                    pj.WriteMatrix(live);
                    Pause(WriteSettle);
                    Say(form, "\r\n checking  ");
                    var current = MeasureColors(pj, form);
                    var now = ReportColors(at + "pass " + pass, current, work.Target);
                    if (now > best - WorthKeeping) break;
                    best = now;
                    kept = live;
                    level.Shown = current;
                    level.With = level.Want = ColorMath.FromWords(live, 0, 4096);
                }
                if (!ReferenceEquals(live, kept)) pj.WriteMatrix(kept); // The last try wasn't better.
                done = true;
                work.Levels.Add(level);
                return !ReferenceEquals(kept, original);
            }
            finally
            {
                if (!done && !ReferenceEquals(live, original)) pj.PutColorsBack(original, null);
            }
        }

        /// <summary>What counts is the picture with the stored colors and the final gamma in use, so that is what gets reported.</summary>
        private static void CheckColors(Projector pj, Form form, ColorWork work)
        {
            Say(form, "\r\n\r\n >>>> Check colors \r\n\r\n measuring ");
            var level = work.Levels[0];
            var before = work.Error(level, work.Own.Matrices());
            level.With = CheckMix(pj, work, level);
            level.Shown = MeasureColors(pj, form);
            if (ReportColors("stored", level.Shown, work.Target) > before - WorthKeeping)
                throw new InvalidOperationException("the stored colors didn't measure better");
        }

        /// <summary>
        /// One more pass at the LD Power of this calibration, with the corrected greys in use. It starts from the last readings,
        /// so it takes one measurement. Tried in working memory only.
        /// </summary>
        /// <param name="newGamma">Other tables were sent after those readings, so they have to be taken again.</param>
        /// <returns>True when it measured better and has to be stored.</returns>
        private static bool RetuneColors(Projector pj, Form form, ColorWork work, bool newGamma)
        {
            var level = work.Levels[0];
            if (newGamma) level.Shown = MeasureColors(pj, form);
            var before = ColorMath.Errors(level.Shown, work.Target).Average();
            if (before <= ColorsGoodEnough) return false;
            Say(form, "\r\n\r\n >>>> Correct colors again \r\n\r\n checking  ");
            var next = ColorMath.Mul(level.With, ColorMath.Solve(level.Shown, level.With, work.M1, work.Asked, work.Target));
            var own = ColorMath.Mix(work.Own.Matrices(), level.Shares);
            ColorMath.CheckSize(ColorMath.Mul(GreyMath.Invert(own), next), ColorMath.ToWhite(own, work.M1, work.Asked, work.Target));
            var original = pj.ReadMatrix(2);
            bool keep = false;
            try
            {
                var words = ColorMath.ToWords(next, 4096);
                pj.WriteMatrix(words);
                Pause(WriteSettle);
                var shown = MeasureColors(pj, form);
                if (ReportColors("after the greys", shown, work.Target) > before - WorthKeeping) return false;
                level.Shown = shown;
                level.With = level.Want = ColorMath.FromWords(words, 0, 4096);
                return keep = true;
            }
            finally
            {
                if (!keep) pj.PutColorsBack(original, null);
            }
        }

        /// <summary>Makes sure the projector mixes the stored matrices as expected. Returns the matrix in use.</summary>
        private static double[,] CheckMix(Projector pj, ColorWork work, Level level)
        {
            var want = ColorMath.ToWords(ColorMath.Mix(work.Now, level.Shares), 4096);
            for (int i = 1; ; i++)
            {
                var got = pj.ReadMatrix(2);
                var off = Enumerable.Range(0, 9).Max(k => Math.Abs((short)got[k] - (short)want[k]));
                ArgyllBridge.Log("Corrected colors: " + LevelName(level.LdPower) + " matrix in use " +
                    string.Join(" ", got) + ", " + off + " from the one expected.");
                if (off <= 12) return ColorMath.FromWords(got, 0, 4096);
                if (i == 10) throw new InvalidOperationException("the projector didn't use the corrected colors");
                Pause(WriteSettle); // It may take a while after another LD Power.
            }
        }

        /// <summary>
        /// The other laser levels, if they are to be corrected. Measures each one, then stores the matrices that suit all of
        /// them and the calibration's own. If anything fails, what was stored before goes back.
        /// </summary>
        /// <param name="tables">The gamma to measure with, or null for the stored one. After this, the projector may be on the stored one.</param>
        /// <param name="autoCals">AutoCal's own gamma, to tell how much better the greys get.</param>
        /// <param name="fit">The greys' model, to make one gamma curve that suits all levels, or null to leave the gamma alone.</param>
        /// <returns>That curve, or null. The colors are then stored for it, and the caller sends it.</returns>
        private static Sharing CorrectOtherLevels(Projector pj, Form form, ColorWork work, int[] powers, ushort[][] tables, ushort[][] autoCals, GreyFit fit,
            List<Outcome> outcomes)
        {
            var before = work.Now;
            var own = work.Levels[0];
            var ownShown = own.Shown;
            var ownWant = own.Want;
            bool stored = false;
            Sharing shared = null;
            try
            {
                if (powers.Length == 0) fit = null;
                fit = ReadGreys(pj, form, own, fit);
                var grey = powers.Length > 0 ? DarkGreyShare(pj) : 0;
                var last = work.Levels[0].LdPower;
                foreach (var power in powers)
                {
                    bool lowest = power == ArgyllConfig.BelowLdPower0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    Say(form, "\r\n\r\n >>>> Correct colors, " + LevelName(power) + " \r\n\r\n settling  ");
                    try
                    {
                        pj.SetLdPower(power);
                        if (lowest) UseLowestLevel(pj, work);
                    }
                    catch (NoLowestLevel ex)
                    {
                        NotCorrected(outcomes, form, "colors " + LevelName(power), ex.Message);
                        continue;
                    }
                    // Whatever the projector reloads with the laser level. It has to settle for longer than this takes anyway.
                    if (tables != null) pj.WriteTables(tables, true);
                    Settle(pj, form, power);
                    if (power > last + 5) SettleGreys(pj, form, power, grey, clock);
                    last = power;
                    TuneColors(pj, form, work, power);
                    fit = ReadGreys(pj, form, work.Levels.Last(), fit);
                }
                try
                {
                    if (fit != null) shared = ShareCurve(fit, work, tables, autoCals);
                }
                catch (InvalidOperationException ex)
                {
                    ArgyllBridge.Log("Corrected greys: no curve for every laser level, " + Message(ex) + ". The gamma stays as it is.");
                }
                var best = work.Best();
                if (Enumerable.Range(0, 36).Any(i => Math.Abs(best[i / 9][i % 9 / 3, i % 3] - work.Now[i / 9][i % 9 / 3, i % 3]) > 2 / 4096.0))
                {
                    Say(form, "\r\n\r\n >>>> Store colors \r\n\r\n ");
                    stored = true; // Also when it fails halfway.
                    work.Store(pj, best);
                }
                // On the way back, each one should use the mix that was worked out for it.
                foreach (var level in Enumerable.Reverse(work.Levels))
                {
                    if (powers.Length > 0) pj.SetLdPower(level.LdPower);
                    if (level.LdPower == ArgyllConfig.BelowLdPower0) pj.ReloadColors(); // It only switches to that one then.
                    Pause(WriteSettle);
                    CheckMix(pj, work, level);
                }
                return shared;
            }
            catch (Exception ex) when (!(ex is Stopped) && !(ex is ThreadAbortException))
            {
                work.Levels.RemoveRange(1, work.Levels.Count - 1);
                own.Shown = ownShown;
                own.Want = ownWant;
                if (stored) work.GoBackTo(pj, before);
                throw;
            }
        }

        /// <summary>
        /// Three greys at the laser level in use, right after its colors. The curve is made for them all at the end, so nothing
        /// is sent here.
        /// </summary>
        /// <returns><paramref name="fit"/>, or null if that failed: then the gamma stays the one for this calibration's level.</returns>
        private static GreyFit ReadGreys(Projector pj, Form form, Level level, GreyFit fit)
        {
            if (fit == null) return null;
            try
            {
                level.Greys = SharedCurve.Levels.Select(g =>
                {
                    var light = fit.WithoutBlack(Read(pj, g, BrightSettle));
                    Say(form, "**");
                    return light;
                }).ToArray();
                return fit;
            }
            catch (InvalidOperationException ex)
            {
                ArgyllBridge.Log("Corrected greys: couldn't read them " + LevelName(level.LdPower) + ", " + Message(ex) + ". The gamma stays as it is.");
                return null;
            }
        }

        /// <summary>
        /// Makes one gamma curve for all the levels measured (see <see cref="SharedCurve"/>). Every color but white takes a
        /// little from the dark end of that curve too, so what the colors read is worked out for the new one.
        /// </summary>
        /// <returns>Null if it wouldn't make the greys better on the whole.</returns>
        private static Sharing ShareCurve(GreyFit fit, ColorWork work, ushort[][] tables, ushort[][] autoCals)
        {
            var signals = SharedCurve.Levels.Select(l => l / (double)FullDrive).ToArray();
            var whites = work.Levels.Select(l => fit.WithoutBlack(l.Shown[ColorMath.White])).ToArray();
            var misses = work.Levels.Select((l, i) => l.Greys.Select((g, k) => fit.Misses(g, whites[i], signals[k])).ToArray()).ToArray();
            // Just corrected and checked, so more than this is a bad reading, and these count most.
            if (misses[0].Any(m => m.Any(v => Math.Abs(v) > 0.1))) throw new InvalidOperationException("the greys changed while measuring");
            var counts = SharedCurve.Counts(work.Levels.Skip(1).Select(l => l.LdPower == ArgyllConfig.BelowLdPower0 ? SharedCurve.Lowest : 1).ToArray());
            var curve = new SharedCurve(counts, misses);

            // The table goes by the light asked for, and at the lower levels white asks for less red and green.
            var white = ColorMath.Asks(work.Levels[0].With, work.Asked, ColorMath.Patches[ColorMath.White]);
            double[] Changes(Level level, int[] patch, double light) => ColorMath.Asks(level.With, work.Asked, patch)
                .Select((a, c) => a > 0 ? curve.At(c, Math.Pow(a * light / white[c], 1 / fit.Gamma)) : 1).ToArray();
            double[] Errors(Func<Level, double, double[]> by) => work.Levels.Select((l, i) => l.Greys.Select((g, k) =>
                fit.Error(fit.Relight(g, by(l, signals[k])), fit.Relight(whites[i], by(l, 1)), signals[k], false)).Average()).ToArray();
            var none = new double[] { 1, 1, 1 };
            var share = fit.ShareOf(work.Levels[0].Shown[ColorMath.White]);
            double[] was = Errors((l, s) => none), will = Errors((l, s) => Changes(l, ColorMath.Patches[ColorMath.White], Math.Pow(s, fit.Gamma)));
            // Squared, because that is what an average keeps small: a little worse here for much better there.
            double All(double[] errors) => Math.Sqrt(errors.Zip(counts, (e, w) => e * e * w).Sum() / counts.Sum());
            ArgyllBridge.Log("Corrected greys, one curve for every laser level: " + string.Join("; ", work.Levels.Select((l, i) =>
                (LevelName(l.LdPower) == "" ? "this one" : LevelName(l.LdPower)) + Invariant($" {was[i]:0.00} -> {will[i]:0.00}"))) + Invariant($" dE ITP, {All(was):0.00} -> {All(will):0.00} in all; light at ") +
                string.Join(", ", signals.Select(s => Invariant($"{100 * s:0}% x ") + string.Join(" ", Enumerable.Range(0, 3).Select(c => Invariant($"{curve.At(c, s):0.000}"))))) + ".");
            if (All(will) > All(was) - 0.05) return null; // How much each level counts has decided the rest.

            // All of it first: if one level can't be worked out, none may have changed.
            var next = work.Levels.Select(level =>
            {
                var shown = level.Shown.Select((read, i) =>
                {
                    var light = fit.WithoutBlack(read);
                    var after = fit.Relight(light, Changes(level, ColorMath.Patches[i], 1));
                    return read.Select((v, k) => v + after[k] - light[k]).ToArray();
                }).ToArray();
                // Only what the new curve does. What was left before may have been tried already, without getting better.
                double[,] Solve(double[][] read) => ColorMath.Solve(read, level.With, work.M1, work.Asked, work.Target);
                var want = ColorMath.Mul(level.Want, ColorMath.Mul(GreyMath.Invert(Solve(level.Shown)), Solve(shown)));
                var own = ColorMath.Mix(work.Own.Matrices(), level.Shares);
                ColorMath.CheckSize(ColorMath.Mul(GreyMath.Invert(own), want), ColorMath.ToWhite(own, work.M1, work.Asked, work.Target));
                return new { shown, want };
            }).ToArray();
            var result = new Sharing
            {
                Tables = fit.Shared(tables, share, curve),
                Before = Errors((l, s) => fit.Between(tables, autoCals,
                    ColorMath.Asks(l.With, work.Asked, ColorMath.Patches[ColorMath.White]).Select((a, c) => share[c] * a / white[c]).ToArray(), s)),
                After = will
            };
            for (int i = 0; i < next.Length; i++)
            {
                work.Levels[i].Shown = next[i].shown;
                work.Levels[i].Want = next[i].want;
            }
            return result;
        }

        /// <summary>
        /// After the laser was held at its lowest level: LD Power reads the same whether or not the projector goes by it
        /// again, so this goes by the light. The lowest level gives about a fifth of the light at LD Power 100 (31 of 145 nits, NZ500).
        /// </summary>
        private static void CheckLight(Projector pj, Level level)
        {
            for (int i = 1; ; i++)
            {
                // Without a reading, what the projector said about the laser current stands.
                double now = Read(pj, FullDrive, BrightSettle)[1], before = level.Shown.Last()[1];
                ArgyllBridge.Log(Invariant($"Corrected colors: white is back at {now:0.0}, {before:0.0} before."));
                pj.StillDim = now < 0.8 * before;
                if (!pj.StillDim || i == 2 || !pj.LetGoAgain()) return;
            }
        }

        /// <summary>
        /// While the laser is held at its lowest: makes the projector pick its colors again, and checks that it picked the
        /// ones for this level. Writing them in wouldn't do. The blue in them is 1.6 times as strong as at LD Power 100, and
        /// the projector scales for the ones it picked itself.
        /// </summary>
        private static void UseLowestLevel(Projector pj, ColorWork work)
        {
            pj.ReloadColors();
            var want = ColorMath.ToWords(work.Now[3], 4096);
            for (int i = 1; ; i++)
            {
                var got = pj.ReadMatrix(2);
                var off = Enumerable.Range(0, 9).Max(k => Math.Abs((short)got[k] - (short)want[k]));
                ArgyllBridge.Log("Corrected colors: laser held at its lowest level, matrix in use " + string.Join(" ", got) + ", " + off + " from the one for it.");
                if (off <= 12) return;
                if (i == 5) throw new NoLowestLevel("the projector didn't switch to the ones for that level");
                Pause(WriteSettle);
            }
        }

        /// <summary>
        /// Another laser power moves the white by up to 0.001 in x and 0.002 in y over a minute or two (NZ500, Dec 27).
        /// Waits until it stands still.
        /// </summary>
        private static void Settle(Projector pj, Form form, int power)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var seen = new List<double[]>();
            string end;
            while (true)
            {
                var w = Read(pj, FullDrive, seen.Count == 0 ? BrightSettle : SettleStep);
                Say(form, "**");
                var now = new[] { clock.ElapsedMilliseconds, w[0] / w.Sum(), w[1] / w.Sum(), w[1] };
                seen.Add(now);
                double Average(int what, int back) => seen.Skip(seen.Count - back * SettleReadings).Take(SettleReadings).Average(s => s[what]);
                if (now[0] >= SettleSpan && seen.Count >= 2 * SettleReadings && Math.Abs(Average(1, 1) - Average(1, 2)) < 0.0002 &&
                    Math.Abs(Average(2, 1) - Average(2, 2)) < 0.0005 && Math.Abs(Average(3, 1) / Average(3, 2) - 1) < 0.005)
                {
                    end = "settled";
                    break;
                }
                if (now[0] > SettleMost)
                {
                    end = "still moving";
                    break;
                }
            }
            ArgyllBridge.Log("Corrected colors: " + LevelName(power) + " " + end + " after " + Invariant($"{clock.Elapsed.TotalMinutes:0.0}") + " minutes; white " +
                string.Join(", ", seen.Select(s => Invariant($"{s[0] / 1000:0} s {s[1]:0.0000} {s[2]:0.0000} {s[3]:0.0}"))) + ".");
        }

        /// <summary>The light of a 20% grey, as a share of white.</summary>
        private static double DarkGreyShare(Projector pj) => Read(pj, DarkGrey, BrightSettle)[1] / Read(pj, FullDrive, BrightSettle)[1];

        /// <summary>
        /// Waits until the dark greys are back to normal, see <see cref="GreyStep"/>. It gets worse for some minutes before it
        /// gets better, so a good reading means nothing in the first ten, and standing still isn't enough. After 15 minutes it
        /// is: without the grey correction, that grey may just be different here.
        /// </summary>
        /// <param name="normal">The same share at the LD Power of this calibration.</param>
        /// <param name="clock">Runs since the laser went up.</param>
        private static void SettleGreys(Projector pj, Form form, int power, double normal, System.Diagnostics.Stopwatch clock)
        {
            var seen = new List<double> { DarkGreyShare(pj) / normal - 1 };
            bool Still(int readings) => seen.Count >= readings && seen.Skip(seen.Count - readings).Max() - seen.Skip(seen.Count - readings).Min() < GreyStill;
            bool Close() => clock.ElapsedMilliseconds > GreyLeast && Math.Abs(seen.Last()) < GreyClose && Still(2) ||
                clock.ElapsedMilliseconds > GreyLong && Still(5);
            while (!Close() && clock.ElapsedMilliseconds < GreyMost)
            {
                Pause(GreyStep);
                Say(form, "**");
                seen.Add(DarkGreyShare(pj) / normal - 1);
            }
            ArgyllBridge.Log("Corrected colors: " + LevelName(power) + ", 20% grey against the calibration's LD Power: " +
                string.Join(", ", seen.Select(s => Invariant($"{100 * s:+0.0;-0.0}%"))) + Invariant($" in {clock.Elapsed.TotalMinutes:0.0} minutes."));
            if (!Close()) throw new InvalidOperationException("the picture didn't settle " + (power == ArgyllConfig.BelowLdPower0 ? "" : "at ") + LevelName(power));
        }

        /// <summary>AutoCal goes from the lowest laser level back to LD Power at the end of its color stage. Lets that settle.</summary>
        private static void RestAfterColorStage(Form form)
        {
            DateTime since;
            lock (Gate) since = _dimUntil;
            var left = RestAfterDim - (DateTime.UtcNow - since).TotalMilliseconds;
            if (since == default(DateTime) || !(left > 0)) return;
            ArgyllBridge.Log(Invariant($"Corrected colors: waiting {left / 1000:0} s for the picture to settle after AutoCal's color stage."));
            Say(form, "\r\n\r\n >>>> Wait for the projector to settle \r\n ");
            Pause((int)left);
        }

        /// <summary>How the colors came out, at each LD Power.</summary>
        private static void FinishColors(List<Outcome> outcomes, ColorWork work)
        {
            var own = work.Own.Matrices();
            bool changed = !Enumerable.Range(0, 4).All(i => work.Now[i].Cast<double>().SequenceEqual(own[i].Cast<double>()));
            var o = new Outcome { Name = "colors", Result = changed ? Result.Corrected : Result.Unchanged, Estimated = true };
            foreach (var level in work.Levels)
                o.Levels.Add(new LevelOutcome { LdPower = level.LdPower, Before = work.Error(level, own), After = work.Error(level, work.Now) });
            o.Before = o.Levels[0].Before;
            o.After = o.Levels[0].After;
            outcomes.Insert(0, o);
            ArgyllBridge.Log("Corrected colors: " + o.Result + ", " + string.Join("; ", o.Levels.Select(l =>
                LevelName(l.LdPower) + Invariant($" {l.Before:0.00} -> {l.After:0.00}"))) + " dE ITP on average.");
        }

        private static void Done(List<Outcome> outcomes, string name, double before, double after, bool estimated)
        {
            outcomes.Add(new Outcome { Name = name, Result = Result.Corrected, Before = before, After = after, Estimated = estimated });
            ArgyllBridge.Log(Invariant($"Corrected {name}: Corrected, average {before:0.00} -> {after:0.00} dE ITP."));
        }

        private static double[][] MeasureColors(Projector pj, Form form)
        {
            var white = ReadColor(pj, ColorMath.White);
            var all = new double[ColorMath.Patches.Length][];
            // Each one differs from the one before in a single channel where it can, which shows it faster.
            foreach (var i in new[] { 5, 1, 3, 2, 4, 0, ColorMath.White })
            {
                all[i] = ReadColor(pj, i);
                Say(form, "**");
            }
            // White is read before and after the colors, so slow drift cancels.
            var w = all[ColorMath.White];
            CheckWhite(pj, white, w);
            all[ColorMath.White] = Average(white, w);
            return all;
        }

        private static double[] ReadColor(Projector pj, int patch) =>
            Read(pj, ColorMath.Patches[patch].Select(on => on * FullDrive).ToArray(), BrightSettle);

        private static double[] Average(double[] a, double[] b) => a.Zip(b, (x, y) => (x + y) / 2).ToArray();

        /// <summary>White is read before and after every set of patterns. If it isn't the same, the readings in between are no good.</summary>
        private static void CheckWhite(Projector pj, double[] first, double[] last)
        {
            if (first[1] > 0 && Math.Abs(last[1] / first[1] - 1) < 0.05) return;
            ArgyllBridge.Log(Invariant($"Corrections: white went from {first[1]:0.0} to {last[1]:0.0} while measuring."));
            throw new InvalidOperationException("the picture's brightness changed while measuring");
        }

        private static double ReportColors(string name, double[][] measured, double[,] target)
        {
            var e = ColorMath.Errors(measured, target);
            var w = measured[ColorMath.White];
            var sum = w.Sum();
            ArgyllBridge.Log(Invariant($"Corrected colors, {name}: white x {w[0] / sum:0.0000}, y {w[1] / sum:0.0000}, {w[1]:0.0} nits; average {e.Average():0.00} dE ITP; ") +
                string.Join(" ", e.Select((d, i) => Invariant($"{"RGBCMYW"[i]} {d:0.0}"))) + ".");
            return e.Average();
        }

        // ---------- greys ----------

        /// <summary>Why the greys can't be corrected with these settings, or null.</summary>
        private static string WhyNoGreys(out double gamma)
        {
            gamma = 0;
            var why = WhyNotSdr();
            if (why != null) return why;
            var setting = ArgyllBridge.PictureSetting("gamma");
            if (!double.TryParse(setting, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out gamma) || gamma < 1.5 || gamma > 3)
                return "gamma is set to " + (setting.Length == 0 ? "something it can't read" : setting) + ", not a number like 2.4";
            return null;
        }

        private static string WhyNoGammaReadings()
        {
            lock (Gate)
                return Dark.Any(d => d.Count == 0) || Full.Any(f => f.Count == 0) ? "the gamma readings are missing" : null;
        }

        /// <summary>The panel's red, green and blue at full drive, black subtracted, as columns.</summary>
        private static double[,] Native(out double[] black)
        {
            lock (Gate)
            {
                // Black takes up to half a minute to read, and the gamma stage read it once per channel. It is no drive at
                // all, so neither the tables nor the colors change it.
                black = GreyMath.Mean(Dark.SelectMany(d => d).ToList());
                var m = new double[3, 3];
                for (int c = 0; c < 3; c++)
                {
                    var v = GreyMath.Subtract(Full[c][0], black);
                    for (int i = 0; i < 3; i++) m[i, c] = v[i];
                }
                return m;
            }
        }

        /// <summary>
        /// The drive of the darkest gamma step to trust, 0 to 1: the first from 3%. Normal has one at 1.6%, but one channel
        /// alone gives the meter next to no light there.
        /// </summary>
        private static double FirstGammaStep()
        {
            var type = Convert.ToInt32(ArgyllBridge.ReadAutoCalField("gammaCalibType"));
            var names = new[] { "GAMMASTEP_ORIGIN", "GAMMASTEP_09", "GAMMASTEP_33", "GAMMASTEP_17" };
            var steps = ArgyllBridge.ReadAutoCalField(type >= 0 && type < names.Length ? names[type] : names[0]) as byte[];
            if (steps == null || steps.Length < 5 || steps.All(s => s < 8))
                throw new InvalidOperationException("AutoCal's gamma steps aren't as expected");
            return steps.First(s => s >= 8) * 256 / 65535.0;
        }

        /// <summary>Reads white, the greys and white again, and adds the greys to the fit.</summary>
        /// <param name="look">0, or which check this is: those come right after a change (see <see cref="GreyFit.Add"/>).</param>
        /// <returns>The greys' average error, as measured.</returns>
        private static double MeasureGreys(Projector pj, Form form, GreyFit fit, ushort[][] tables, int[] levels, int look, bool ambient, out double[] white)
        {
            var first = Read(pj, FullDrive, BrightSettle);
            var greys = new List<double[]>();
            foreach (var level in levels)
            {
                greys.Add(Read(pj, level, level <= FullDrive / 20 ? DarkSettle : BrightSettle));
                Say(form, "**");
            }
            var last = Read(pj, FullDrive, BrightSettle);
            CheckWhite(pj, first, last);
            white = Average(first, last);

            var top = fit.WithoutBlack(white);
            var said = new List<string>();
            double sum = 0;
            for (int i = 0; i < levels.Length; i++)
            {
                var signal = levels[i] / (double)FullDrive;
                var light = fit.WithoutBlack(greys[i]);
                var error = fit.Error(light, top, signal, ambient);
                sum += error;
                said.Add(Invariant($"{signal * 100:0.0}% {(light[1] / top[1] / Math.Pow(signal, fit.Gamma) - 1) * 100:+0.0;-0.0}% dE {error:0.0}"));
                fit.Add(tables, white, signal, greys[i], look);
            }
            ArgyllBridge.Log(Invariant($"Corrected greys, {(ReferenceEquals(levels, CheckLevels) ? "check" : "readings")}: white {white[1]:0.0}, average {sum / levels.Length:0.00} dE ITP; ") +
                string.Join("; ", said) + ".");
            return sum / levels.Length;
        }

        /// <summary>
        /// Looks at the finished picture. Those readings join the others, so if it isn't good enough yet, the next tables are
        /// made from all of them.
        /// </summary>
        /// <returns>The tables the projector has now.</returns>
        private static ushort[][] CheckGreys(Projector pj, Form form, GreyFit fit, ushort[][] now, ushort[][] own, bool ambient, List<Outcome> outcomes)
        {
            Say(form, "\r\n\r\n >>>> Check greys \r\n\r\n measuring ");
            var after = MeasureGreys(pj, form, fit, now, CheckLevels, 1, ambient, out var white);
            fit.Update();
            ArgyllBridge.Log(Invariant($"Corrected greys: decoding near black {fit.Line:0.0000} x signal."));
            // AutoCal's own tables were never on screen as watched: this is what they would have shown.
            var share = fit.ShareOf(white);
            var top = fit.WithoutBlack(white);
            double Expected(ushort[][] tables) =>
                CheckLevels.Average(l => fit.Error(fit.Predict(tables, share, l / (double)FullDrive), top, l / (double)FullDrive, ambient));
            var before = Expected(own);

            // What is left once the projector has settled. Correcting a dip that goes away by itself would leave the greys too bright.
            var settled = Expected(now);
            ArgyllBridge.Log(Invariant($"Corrected greys: {settled:0.00} dE ITP expected once settled."));
            if (settled > GreysGoodEnough)
            {
                Say(form, "\r\n\r\n >>>> Correct greys again \r\n\r\n ");
                var next = fit.Tables(share);
                pj.WriteTables(next, true);
                Pause(WriteSettle);
                Say(form, "\r\n checking  ");
                var again = MeasureGreys(pj, form, fit, next, CheckLevels, 2, ambient, out _);
                if (again < after)
                {
                    now = next;
                    after = again;
                }
                else
                {
                    pj.WriteTables(now, true);
                }
            }
            // Two rounds always got below this in simulation. If not, the projector isn't showing what it was sent.
            if (after > 3 * GreysGoodEnough && after > before / 3)
                throw new InvalidOperationException("the corrected greys didn't measure as expected");
            if (after > before - WorthKeeping)
            {
                pj.WriteTables(own, true);
                outcomes.Add(new Outcome { Name = "greys", Result = Result.Unchanged, Before = before, After = before });
                ArgyllBridge.Log(Invariant($"Corrected greys: Unchanged, average {before:0.00}, corrected {after:0.00} dE ITP."));
                return own;
            }
            Done(outcomes, "greys", before, after, true);
            return now;
        }

        private static bool IsAmbient(ArgyllConfig cfg) =>
            string.Equals((cfg.MeasureMode ?? "").Trim(), "a", StringComparison.OrdinalIgnoreCase);

        private static string WhyNotSdr()
        {
            var content = ArgyllBridge.PictureSetting("contentType");
            return content.Length > 0 && content.IndexOf("SDR", StringComparison.OrdinalIgnoreCase) < 0 ? "content Type is " + content + ", not SDR" : null;
        }

        private static double[] Read(Projector pj, int level, int settle) => Read(pj, new[] { level, level, level }, settle);

        private static double[] Read(Projector pj, int[] rgb, int settle)
        {
            if (_stop) throw new Stopped();
            pj.ShowLevel(rgb);
            Pause(settle);
            for (int i = 1; ; i++)
            {
                try
                {
                    var reading = ArgyllBridge.TakeOwnReading();
                    if (_stop) throw new Stopped();
                    return reading;
                }
                catch (InvalidOperationException ex) when (i < 3 && !_stop)
                {
                    // AutoCal gives each of its own readings three tries too.
                    ArgyllBridge.Log("Corrections: reading failed (try " + i + "): " + ex.Message + ".");
                    Pause(200);
                }
                catch (InvalidOperationException) when (_stop)
                {
                    throw new Stopped();
                }
            }
        }

        private static void Pause(int ms)
        {
            for (; ms > 0 && !_stop; ms -= 100) Thread.Sleep(Math.Min(ms, 100));
            if (_stop) throw new Stopped();
        }

        /// <summary>Adds text to the log box on AutoCal's Calibration screen, without waiting for it.</summary>
        private static void Say(Form form, string text)
        {
            try
            {
                if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
                var write = form.GetType().GetMethod("messageToText", Flags, null, new[] { typeof(string) }, null);
                if (write != null)
                    form.BeginInvoke((Action)(() =>
                    {
                        try { if (!form.IsDisposed) write.Invoke(form, new object[] { text }); } catch { }
                    }));
            }
            catch (InvalidOperationException) { /* the window just closed */ }
        }

        private static string Message(Exception ex) =>
            ((ex as TargetInvocationException)?.InnerException ?? ex).Message.TrimEnd('.');

        private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

        // ---------- the projector, through AutoCal's own functions ----------

        /// <summary>The four color matrices of this calibration, and the places in the projector they are stored in.</summary>
        private sealed class StoredColors
        {
            public ushort[] Words;
            public byte[] Banks;

            /// <summary>Brightest laser level first.</summary>
            public double[][,] Matrices() => Enumerable.Range(0, 4).Select(i => ColorMath.FromWords(Words, 9 * i, 4096)).ToArray();
        }

        /// <summary>The four color slots of a calibration as they were before it, brightest laser level first.</summary>
        private sealed class EarlierColors
        {
            public string Projector;
            public byte[] Banks;
            /// <summary>All 256 bytes of each. The first 18 are the matrix, high byte first.</summary>
            public byte[][] Pages;

            public ushort[] Words() => Pages.SelectMany(p => Enumerable.Range(0, 9).Select(k => (ushort)(p[2 * k] << 8 | p[2 * k + 1]))).ToArray();
        }

        private sealed class Projector
        {
            private readonly object _ctrl;
            private readonly Type _type;
            private bool _pattern, _dynamicOff;
            /// <summary>AutoCal 14's own window is up.</summary>
            private bool _window;
            /// <summary>The level on screen, or null when it isn't known.</summary>
            private int[] _shown;

            /// <summary>True once AutoCal's own colors or greys couldn't be put back.</summary>
            public bool Mixed { get; set; }

            /// <summary>True when the laser was held at its lowest level and nothing has shown that it came back up.</summary>
            public bool StillDim { get; set; }

            public Projector()
            {
                _ctrl = Assembly.GetEntryAssembly()?.GetType("AppCtrl.Program")?.GetField("mainCtrl", Flags)?.GetValue(null)
                    ?? throw new InvalidOperationException("not running inside AutoCal");
                _type = _ctrl.GetType();
            }

            private object Call(string name, Type[] signature, params object[] args)
            {
                var method = _type.GetMethod(name, Flags, null, signature, null)
                    ?? throw new InvalidOperationException("AutoCal has no " + name);
                // These only work something out and send nothing. An error from before has nothing to do with them, and is
                // AutoCal's own to deal with: they are called during SAVE and on leaving too.
                if (name == "setM2BankNo" || name == "getM2FreePointBankNo_LEO4") return method.Invoke(_ctrl, args);
                // After one unanswered command AutoCal doesn't send the next ones, so each would look unanswered too.
                ClearError();
                var result = method.Invoke(_ctrl, args);
                CheckAnswer(name);
                return result;
            }

            private void CheckAnswer(string what)
            {
                var state = _type.GetField("process_type", Flags)?.GetValue(_ctrl);
                if (state == null || Convert.ToInt32(state) == 0) return;
                ArgyllBridge.Log("Corrections: AutoCal's " + what + " got no answer from the projector.");
                throw new InvalidOperationException("the projector didn't answer");
            }

            /// <summary>
            /// The projector answered the last command. One that it refuses has changed nothing, so there is nothing to put back
            /// and trying again later wouldn't help. After three tries without an answer AutoCal goes on as if it had worked,
            /// so <see cref="CheckAnswer"/> doesn't see that. Only right after a command that sets something.
            /// </summary>
            private void CheckTaken(string what)
            {
                var code = _type.GetField("error_code", Flags)?.GetValue(_ctrl);
                if (code == null) return;
                var number = Convert.ToInt32(code);
                if (number == 0 || number == 4) return; // ErrorCode.SUCCESS and GET_ERRORCODE
                ArgyllBridge.Log("Corrections: the projector didn't confirm: " + what + " (" + code + ").");
                throw new InvalidOperationException("the projector didn't answer");
            }

            private object Call(string name) => Call(name, Type.EmptyTypes);

            private FieldInfo Field(string name) => _type.GetField(name, Flags)
                ?? throw new InvalidOperationException("AutoCal has no " + name);

            /// <summary>AutoCal keeps refusing commands after a failed one. Cleanup has to try anyway.</summary>
            private void ClearError()
            {
                var state = _type.GetField("process_type", Flags);
                state?.SetValue(_ctrl, Enum.ToObject(state.FieldType, 0));
            }

            // ----- patterns -----

            public void ShowPattern()
            {
                _pattern = true;
                _dynamicOff = true;
                Call("setDynamic_OFF", new[] { typeof(bool) }, true);
                OpenNote(); // Now that AutoCal remembers what Dynamic Control was at.
                // AutoCal does this too, a moment later; the picture is watched with it off.
                Call("resetBypass");
                Call("setTestPattern_leo3", new[] { typeof(int), typeof(byte) }, WhitePattern, (byte)0);
                // The window size picked on the sensor screen: 0 is the full screen.
                var size = _type.GetField("color_calman_type", Flags)?.GetValue(_ctrl);
                if (size != null && Convert.ToInt32(size) != 0)
                {
                    _window = true;
                    Call("setTestPatternMask", new[] { size.GetType() }, size);
                }
                if (!HasWindows) AddedWindow("Apply");
                ArgyllBridge.Log("Corrections: measuring with " + (HasWindows ? "window type " + (size == null ? "full" : Convert.ToInt32(size).ToString(CultureInfo.InvariantCulture))
                    : AddedWindow("get_Percent") is int percent ? "a " + percent + "% window" : "a full screen") + ".");
            }

            /// <summary>AutoCal 14 can show a window. In AutoCal 13 the patch adds that, in AutoCalWindowMask.dll.</summary>
            private bool HasWindows => _type.GetMethod("clrTestPatternMask", Flags, null, Type.EmptyTypes, null) != null;

            /// <summary>Calls the patch's own window code, if this AutoCal has it.</summary>
            private object AddedWindow(string what)
            {
                var window = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("AutoCalWindowMask.TestPatternWindow", false)).FirstOrDefault(t => t != null);
                var method = window?.GetMethod(what, BindingFlags.Public | BindingFlags.Static);
                if (method == null) return null;
                // It keeps errors to itself, and a window that didn't come up would make every reading wrong.
                ClearError();
                var result = method.Invoke(null, method.GetParameters().Length == 0 ? null : new[] { _ctrl });
                CheckAnswer(what + " window");
                return result;
            }

            /// <summary>
            /// The first pattern goes up with AutoCal's own setSaxPatternLevel_leo3. It writes every channel's two bytes each
            /// time, at over half a second a byte, so after that only the bytes that change are written, the same way.
            /// </summary>
            public void ShowLevel(int[] rgb)
            {
                var shown = _shown;
                _shown = null; // Not known if this fails halfway.
                if (shown == null)
                {
                    Call("setSaxPatternLevel_leo3", new[] { typeof(ushort), typeof(ushort), typeof(ushort) },
                        (ushort)rgb[0], (ushort)rgb[1], (ushort)rgb[2]);
                }
                else if (!shown.SequenceEqual(rgb))
                {
                    // Both halves of the picture with some sources (see setSaxPatternLevel_leo3).
                    var source = Convert.ToInt32(Field("source_type").GetValue(_ctrl));
                    Call("setToCompatible");
                    for (int i = 0; i < (source == 3 || source == 4 ? 6 : 3); i++)
                    {
                        int from = shown[i % 3], to = rgb[i % 3];
                        if ((from & 255) != (to & 255)) WriteRegister(1931 + 2 * i, (byte)(to & 255));
                        if (from >> 8 != to >> 8) WriteRegister(1930 + 2 * i, (byte)(to >> 8 & 15));
                    }
                }
                _shown = (int[])rgb.Clone();
            }

            private void WriteRegister(int address, byte value, bool leaveMode = true) =>
                Call("setDDRegister_leo3", new[] { typeof(byte), typeof(int), typeof(byte), typeof(bool) }, (byte)0, address, value, leaveMode);

            /// <summary>
            /// The same commands in the same order, but fails when the projector didn't confirm it. AutoCal's switch back to
            /// its normal mode afterward counts as a success of its own and hides that, so it is done here.
            /// </summary>
            private void WriteConfirmed(int address, byte value, string what)
            {
                try
                {
                    WriteRegister(address, value, false);
                    CheckTaken(what);
                }
                finally
                {
                    Call("setToCEDIA");
                }
            }

            /// <summary>
            /// Red, green and blue drive in white, the strongest as 1, from the matrices in use. AutoCal scales them that way.
            /// </summary>
            public double[] LikelyWhite()
            {
                var m1 = ColorMath.FromWords(ReadMatrix(1), 0, 8192);
                var m2 = ColorMath.FromWords(ReadMatrix(2), 0, 4096);
                var drive = GreyMath.Multiply(ColorMath.Mul(m2, m1), new double[] { 1, 1, 1 });
                var most = drive.Max();
                if (!(drive.Min() > 0.2 * most))
                    throw new InvalidOperationException("AutoCal's color data isn't as expected");
                return drive.Select(d => d / most).ToArray();
            }

            /// <summary>Registers 304-311 for a full screen, as clrTestPatternMask writes them.</summary>
            private static readonly byte[] FullScreen = { 0, 0, 15, 255, 0, 0, 8, 111 };

            private void TakeWindowDown()
            {
                if (!HasWindows)
                {
                    AddedWindow("Clear");
                    if (AddedWindow("get_IsOn") is bool on && on)
                        throw new InvalidOperationException("the projector didn't answer");
                }
                else if (_window)
                {
                    // The same as clrTestPatternMask, but that one doesn't say when one of them got lost.
                    for (int i = 0; i < FullScreen.Length; i++)
                        WriteConfirmed(304 + i, FullScreen[i], "full screen");
                    Thread.Sleep(200);
                    _window = false;
                }
                else
                    Call("clrTestPatternMask");
            }

            /// <returns>False when the picture couldn't be put back.</returns>
            public bool HidePattern()
            {
                if (_pattern)
                    Retry("take the test pattern down", () =>
                    {
                        TakeWindowDown();
                        Call("setTestPattern_leo3", new[] { typeof(int), typeof(byte) }, 0, (byte)0);
                        Call("setSaxPattern_leo3", new[] { typeof(int), typeof(bool) }, 0, false);
                        // The pattern's switch once more: setTestPattern_leo3 doesn't say when it got lost.
                        WriteConfirmed(1920, 0, "test pattern off");
                        _pattern = false;
                    });
                // AutoCal forgets what it was at with the first try, answered or not.
                var status = _type.GetField("dynamic_ctrl_status_before", Flags);
                var before = status?.GetValue(_ctrl);
                if (_dynamicOff)
                    Retry("put Dynamic Control back", () =>
                    {
                        status?.SetValue(_ctrl, before);
                        Call("setDynamic_OFF", new[] { typeof(bool) }, false);
                        // It sends nothing when Dynamic Control wasn't on before.
                        if (before != null && Convert.ToInt32(before) > 0) CheckTaken("Dynamic Control");
                        _dynamicOff = false;
                    });
                return !_pattern && !_dynamicOff;
            }

            // ----- LD Power: the projector's own setting, with the command AutoCal puts it back with after its color stage -----

            private byte[] _ldPowerBefore;

            /// <summary>LD Power is another one than the calibration's, or may be.</summary>
            public bool LdPowerChanged => _ldPowerBefore != null;

            /// <summary>It was at some point.</summary>
            public bool LaserMoved { get; private set; }

            /// <summary>
            /// Laser currents as AutoCal's color stage sends them: 1.0 A, its lowest, and the 2.2 A it goes to before it sends
            /// LD Power again.
            /// </summary>
            private const int LowestCurrent = 73, MiddleCurrent = 160;
            /// <summary>
            /// The laser may be held at one of those instead of going by LD Power. Stays that way when the current read back
            /// says so, and the next LD Power then lets go of it again.
            /// </summary>
            private bool _held;
            /// <summary>It was at some point.</summary>
            private bool _wasHeld;

            /// <summary>LD Power as in the projector's menu, 0 to 100. The command counts from 109 to 219. -1 when AutoCal doesn't know it.</summary>
            public int LdPower()
            {
                try
                {
                    return (int)Math.Round((LdPowerNumber(LdPowerBytes()) - 109) / 1.1);
                }
                catch (InvalidOperationException)
                {
                    return -1;
                }
            }

            private byte[] LdPowerBytes()
            {
                // The same two conditions AutoCal goes by. Older firmware only has Low, Mid and High.
                if (!(Field("b_leo3_lazor_flag").GetValue(_ctrl) is bool laser && laser &&
                      _type.GetProperty("OkVersionLEO3Kai2", Flags)?.GetValue(_ctrl) is bool fine && fine))
                    throw new InvalidOperationException("this projector's LD Power can't be set by number");
                return LdPowerField() is byte[] bytes && LdPowerNumber(bytes) >= 109 && LdPowerNumber(bytes) <= 219 ? bytes
                    : throw new InvalidOperationException("AutoCal doesn't know the LD Power");
            }

            /// <param name="power">0 to 100, or <see cref="ArgyllConfig.BelowLdPower0"/>.</param>
            public void SetLdPower(int power)
            {
                var now = LdPowerBytes();
                if (_ldPowerBefore == null)
                {
                    _ldPowerBefore = (byte[])now.Clone();
                    OpenNote();
                }
                LaserMoved = true;
                if (power == ArgyllConfig.BelowLdPower0)
                {
                    HoldLaser(LowestCurrent);
                    var got = LaserCurrent();
                    ArgyllBridge.Log("Corrections: laser current " + LowestCurrent + " sent, " + got + " read back.");
                    if (Math.Abs(got - LowestCurrent) > 4) throw new NoLowestLevel("the projector didn't dim the laser that far");
                    return;
                }
                if (_note != null && !_note.Sent.Contains(power))
                {
                    _note.Sent.Add(power);
                    WriteNote();
                }
                SendLdPower(LdPower() == power ? now : LdPowerText(power));
            }

            private static byte[] LdPowerText(int power) =>
                Encoding.ASCII.GetBytes(((int)Math.Round(109 + 1.1 * power)).ToString("X4", CultureInfo.InvariantCulture));

            /// <summary>
            /// For a calibration that broke off, at some point nobody knows: the same steps as at the end of every one. They do
            /// no harm when the laser isn't held anymore.
            /// </summary>
            /// <param name="ldPower">False to leave LD Power where it is.</param>
            public PutBack PutBackAfterCrash(CrashNote note, bool ldPower)
            {
                var done = new PutBack();
                if (!Retry("put LD Power back", () =>
                    {
                        // AutoCal may not have read these yet at this point.
                        ReadSetting(9, "ldCurrentLEO3Kai2");
                        ReadSetting(0, "pictureMode");
                        int now = LdPowerNumber(LdPowerBytes()); // Says why if it can't be used.
                        // LD Power and the rest belong to the picture mode.
                        done.Settings = note.LdPower >= 0 && note.Mode == PictureMode();
                        // One that the patch didn't set is the user's own choice since.
                        bool sent = note.Sent.Any(p => Math.Abs(LdPowerNumber(LdPowerText(p)) - now) <= 1);
                        _held = true;
                        SendLdPower(done.Settings && ldPower && sent ? LdPowerText(note.LdPower) : LdPowerBytes());
                        done.LdPower = LdPower();
                    }))
                    throw new InvalidOperationException("the projector didn't take it");
                done.MaybeHeld = _held;
                Retry("put the picture back", () => Call("resetBypass"));
                if (!HasWindows)
                {
                    // AutoCal only loads it with the first screen that needs it.
                    try { Assembly.Load("AutoCalWindowMask"); }
                    catch (IOException) { }
                    Retry("take the window down", () => AddedWindow("Reset"));
                }
                if (done.Settings && note.Dynamic > 0)
                {
                    Field("dynamic_ctrl_status_before").SetValue(_ctrl, note.Dynamic);
                    _dynamicOff = true;
                }
                // AutoCal 14 shows the patches of its color stage with a register of their own, and takes them down with this.
                if (_type.GetMethod("showTestPatternCMSControl", Flags) != null && !Retry("take the color patch down", () =>
                    {
                        Call("setToCompatible");
                        WriteConfirmed(211, 0, "color patch off");
                    }))
                    throw new InvalidOperationException("the picture couldn't be put back");
                _pattern = true;
                _window = true; // Nobody knows, so make sure that every part of it is gone.
                if (!HidePattern()) throw new InvalidOperationException("the picture couldn't be put back");
                if (done.Settings && !PutLowLatencyBack(note.MotionDrive, note.LowLatency)) throw new InvalidOperationException("Low Latency couldn't be put back");
                // A calibration that starts now goes by what AutoCal has read, and has to switch it off again.
                if (done.Settings && note.LowLatency > 0) KeepSetting("lowLatency", Encoding.ASCII.GetBytes("1"));
                return done;
            }

            /// <summary>AutoCal's code for the picture mode, as last read.</summary>
            public string PictureMode() => Setting("pictureMode") is byte[] code ? Encoding.ASCII.GetString(code) : "";

            /// <summary>Has AutoCal read a setting from the projector. Without an answer, what it had stays.</summary>
            private void ReadSetting(byte number, string field)
            {
                var known = Setting(field);
                KeepSetting(field, null);
                try { Call("getPctAdjParam", new[] { typeof(byte) }, number); }
                finally { if (Setting(field) == null) KeepSetting(field, known); }
            }

            /// <summary>In AutoCal's order, with its own two calls.</summary>
            public bool PutLowLatencyBack(int motionDrive, int lowLatency) =>
                (motionDrive <= 0 || PutStatusBack("setCMDStatus", motionDrive)) &
                (lowLatency <= 0 || PutStatusBack("setLowLatencyStatus", lowLatency));

            /// <summary>LD Power can't go lower than 1.5 A. AutoCal measures the lowest level with this command, in every calibration with color.</summary>
            private void HoldLaser(int current)
            {
                _shown = null;
                _held = _wasHeld = true; // Also when the answer gets lost.
                Call("setForceAllLDCurrent", new[] { typeof(int) }, current);
                Call("setToCEDIA");
            }

            /// <summary>The laser current in use, while it is held. It reads back up to 2 lower than what was sent.</summary>
            private int LaserCurrent()
            {
                var got = new object[] { 0 };
                Call("getForceAllLDCurrent", new[] { typeof(int).MakeByRefType() }, got);
                Call("setToCEDIA");
                return (int)got[0];
            }

            /// <summary>AutoCal's result of its last command. It doesn't count a refusal as an error, only notes it here.</summary>
            private bool Refused() => _type.GetField("error_code", Flags)?.GetValue(_ctrl) is object code && Convert.ToInt32(code) != 0;

            private void SendLdPower(byte[] value)
            {
                for (int i = 1; ; i++)
                {
                    _shown = null; // The pattern may have to go up again.
                    bool held = _held;
                    if (held)
                    {
                        // The way out of it is AutoCal's too: 2.2 A, a wait, the stored colors, then LD Power.
                        HoldLaser(MiddleCurrent);
                        Thread.Sleep(LetGoWait);
                        ReloadColors();
                    }
                    KeepLdPower(value);
                    Call("setPctAdjParam", new[] { typeof(byte) }, (byte)9);
                    bool refused = held && Refused(); // The number read back is the old one either way.
                    // AutoCal gives up without an error when the projector refuses, so ask what it is set to now.
                    KeepLdPower(null);
                    byte[] got = null;
                    try
                    {
                        Call("getPctAdjParam", new[] { typeof(byte) }, (byte)9);
                        got = LdPowerField() as byte[];
                    }
                    finally
                    {
                        KeepLdPower(got ?? value);
                    }
                    if (refused || got == null || Math.Abs(LdPowerNumber(got) - LdPowerNumber(value)) > 1)
                    {
                        ArgyllBridge.Log("Corrections: LD Power " + LdPowerNumber(value) + " sent, " + (refused ? "refused" : got == null ? "no answer" : LdPowerNumber(got) + " read back") + " (try " + i + ").");
                        if (i == 2) throw new InvalidOperationException("the projector didn't take the LD Power");
                        continue;
                    }
                    if (!held) return;
                    var current = LaserCurrent();
                    _held = StillDim = !IsLetGo(current, LdPowerNumber(got));
                    ArgyllBridge.Log("Corrections: laser " + (_held ? "still held" : "let go") + ", current reads " + current + ", LD Power " + LdPowerNumber(got) + " (try " + i + ").");
                    if (!_held || i == 2) return; // Still held: the light decides, see CheckLight.
                }
            }

            /// <summary>
            /// On the NZ500 the current then reads like the number for LD Power, 219 at 100. That may not be so on other models,
            /// so this only goes by what it can't be: the two it was held at, or less than AutoCal ever sends.
            /// </summary>
            private static bool IsLetGo(int current, int ldPower) => current > LowestCurrent + 4 &&
                (Math.Abs(current - MiddleCurrent) > 4 || Math.Abs(ldPower - MiddleCurrent) <= 15);

            /// <summary>The light says that the laser is still held, whatever the projector says.</summary>
            /// <returns>False when it never was, so that isn't why it is dim.</returns>
            public bool LetGoAgain()
            {
                if (!_wasHeld) return false;
                _held = true;
                SendLdPower(LdPowerBytes());
                return true;
            }

            private static int LdPowerNumber(byte[] value) =>
                int.TryParse(Encoding.ASCII.GetString(value), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : -1;

            private object LdPowerField() => Setting("ldCurrentLEO3Kai2");

            /// <summary>Sets AutoCal's own copy, which its command takes the value from.</summary>
            private void KeepLdPower(byte[] value) => KeepSetting("ldCurrentLEO3Kai2", value);

            private object Setting(string name)
            {
                var all = Field("adjParam").GetValue(_ctrl);
                return all.GetType().GetField(name, Flags)?.GetValue(all);
            }

            private void KeepSetting(string name, object value)
            {
                var field = Field("adjParam");
                var all = field.GetValue(_ctrl); // A struct, so this is a copy.
                all.GetType().GetField(name, Flags).SetValue(all, value);
                field.SetValue(_ctrl, all);
            }

            /// <summary>False when it had been changed and couldn't be put back.</summary>
            public bool PutLdPowerBack()
            {
                if (_ldPowerBefore == null) return true;
                if (!Retry("put LD Power back", () => SendLdPower(_ldPowerBefore))) return false;
                _ldPowerBefore = null;
                return true;
            }

            // ----- greys: AutoCal's gamma tables -----

            public ushort[][] ReadTables() => TableFields.Select(name =>
            {
                var table = Field(name).GetValue(_ctrl) as ushort[];
                if (table == null || table.Length != GreyMath.TableSize)
                    throw new InvalidOperationException("AutoCal's gamma tables aren't as expected");
                return (ushort[])table.Clone();
            }).ToArray();

            /// <summary>AutoCal's own tables, which SAVE and its backup file are written from.</summary>
            public void SetFields(ushort[][] tables)
            {
                for (int c = 0; c < 3; c++)
                    Field(TableFields[c]).SetValue(_ctrl, tables[c].Clone());
            }

            /// <summary>
            /// Sends the tables to working memory, as DoCalib_SCORPIO does under "Send gamma data to projector". Takes about
            /// a minute. Nothing is stored in the projector until SAVE.
            /// </summary>
            public void WriteTables(ushort[][] tables, bool canStop)
            {
                SetFields(tables);
                Call("setToCompatible");
                Call("sendN_Comp");
                for (int channel = 0; channel < 3; channel++)
                    for (int part = 0; part < 32; part++)
                    {
                        if (canStop && _stop) throw new Stopped();
                        Call("writeEachLutToSAX", new[] { typeof(int), typeof(bool), typeof(int), typeof(int) }, 2, false, channel, part);
                        Thread.Sleep(WriteGap);
                    }
                Call("setToCEDIA");
            }

            /// <summary>After a failure or Stop: AutoCal's own tables again, in its fields and in the projector.</summary>
            public void PutTablesBack(ushort[][] original)
            {
                SetFields(original);
                if (!Retry("put AutoCal's gamma tables back", () => WriteTables(original, false))) Mixed = true;
            }

            // ----- colors: the matrix in use (working memory), and the four stored ones it is mixed from -----

            private static string MatrixField(int which) => which == 1 ? "dataM1" : "dataM2";

            /// <summary>The matrix the projector is using now: 1 is M1, 2 is M2.</summary>
            public ushort[] ReadMatrix(int which) => WithMatrixField(which, new ushort[9], () =>
                Call("readMatrixFromSAX", new[] { typeof(int), typeof(bool) }, which, false));

            /// <summary>Tries an M2 without storing it, and makes sure it got there.</summary>
            public void WriteMatrix(ushort[] m2)
            {
                WithMatrixField(2, m2, () => Call("writeMatrixToSAX", new[] { typeof(int), typeof(bool) }, 2, false));
                if (!ReadMatrix(2).SequenceEqual(m2))
                    throw new InvalidOperationException("the projector didn't take the corrected colors");
            }

            /// <summary>AutoCal's matrix calls work on its own field, so it is lent to them. Returns what they left in it.</summary>
            private ushort[] WithMatrixField(int which, ushort[] value, Action call)
            {
                var field = Field(MatrixField(which));
                var own = field.GetValue(_ctrl);
                var lent = (ushort[])value.Clone();
                try
                {
                    field.SetValue(_ctrl, lent);
                    call();
                    var left = (ushort[])((ushort[])field.GetValue(_ctrl)).Clone();
                    Call("setToCEDIA");
                    return left;
                }
                finally
                {
                    field.SetValue(_ctrl, own);
                }
            }

            /// <summary>What the color stage kept for SAVE: its four matrices and where it stored them.</summary>
            public StoredColors ReadStoredColors()
            {
                var words = Field("dataM2_result").GetValue(_ctrl) as ushort[];
                var banks = Field("bankNo_M2_result").GetValue(_ctrl) as byte[];
                if (words == null || words.Length != 36 || banks == null || banks.Length != 4 ||
                    Enumerable.Range(0, 4).Any(i => LevelOf(banks[i]) != i))
                    throw new InvalidOperationException("AutoCal's color data isn't as expected");
                return new StoredColors { Words = (ushort[])words.Clone(), Banks = (byte[])banks.Clone() };
            }

            /// <summary>
            /// The laser level a color slot is for, 0 is the brightest, or -1. There are 16 slots, four apertures (0, -4, -8,
            /// -12) for each level in turn, and 16 more for models with a filter.
            /// </summary>
            private static int LevelOf(int bank) => bank >= 1 && bank <= 32 ? (bank - 1) / 4 % 4 : -1;

            /// <summary>The laser level of the slot AutoCal is about to store a matrix in. Works it out as AutoCal's own store does.</summary>
            public int LevelToStore()
            {
                Call("setM2BankNo");
                var level = LevelOf(Convert.ToInt32(Field("bankNo_M2").GetValue(_ctrl)));
                return level >= 0 ? level : throw new InvalidOperationException("AutoCal's color slot isn't as expected");
            }

            /// <summary>
            /// Writes four matrices over this calibration's own in the projector's memory, the way AutoCal's Import does,
            /// and into the field its backup file is written from. Also into the field that still holds the color stage's last
            /// one, for the lowest laser level: AutoCal 13 stores that again on SAVE, and it is the only one in its backup file.
            /// </summary>
            public void StoreColors(ushort[] words, byte[] banks)
            {
                var kept = (ushort[])Field("dataM2_result").GetValue(_ctrl);
                WriteSlots(words, banks, i => Array.Copy(words, 9 * i, kept, 9 * i, 9));
                if (Field("dataM2").GetValue(_ctrl) is ushort[] last && last.Length >= 9)
                {
                    last = (ushort[])last.Clone();
                    Array.Copy(words, 27, last, 0, 9);
                    Field("dataM2").SetValue(_ctrl, last);
                }
            }

            private void WriteSlots(ushort[] words, byte[] banks, Action<int> written = null)
            {
                if (banks.Length != 4 || Enumerable.Range(0, 4).Any(i => LevelOf(banks[i]) != i))
                    throw new InvalidOperationException("AutoCal's color slots aren't as expected");
                for (int i = 0; i < 4; i++)
                {
                    var bank = banks[i];
                    WithMatrixField(2, words.Skip(9 * i).Take(9).ToArray(), () =>
                    {
                        Call("setToCompatible");
                        Call("sendN_Comp");
                        Call("importEachM2ToSPIROM", new[] { typeof(bool), typeof(byte) }, false, bank);
                    });
                    written?.Invoke(i);
                }
            }

            // ----- the colors from before the calibration: AutoCal's copy of them, 256 bytes for each of the 32 slots -----

            private const int PageSize = 256, Slots = 32, MatrixBytes = 18;

            private byte[] Backup() => Field("spi_m2data_before").GetValue(_ctrl) is byte[] all && all.Length >= Slots * PageSize ? all
                : throw new InvalidOperationException("AutoCal's color backup isn't as expected");

            public void ClearBackup() => Array.Clear(Backup(), 0, Slots * PageSize);

            /// <summary>AutoCal doesn't put its copy back after this.</summary>
            public void DropBackup() => Field("spi_m2data_reset_flag").SetValue(_ctrl, false);

            /// <summary>The slots of the four laser levels for the aperture and filter position in use.</summary>
            private byte[] SlotsInUse()
            {
                Call("setM2BankNo"); // Only works it out, sends nothing.
                int bank = Convert.ToInt32(Field("bankNo_M2").GetValue(_ctrl)) - 1;
                if (LevelOf(bank + 1) < 0) throw new InvalidOperationException("AutoCal's color slot isn't as expected");
                return Enumerable.Range(0, 4).Select(i => (byte)(bank / 16 * 16 + 4 * i + bank % 4 + 1)).ToArray();
            }

            private EarlierColors CopyOf(byte[] banks)
            {
                var all = Backup();
                return new EarlierColors { Projector = ThisProjector(), Banks = banks, Pages = banks.Select(b => all.Skip(PageSize * (b - 1)).Take(PageSize).ToArray()).ToArray() };
            }

            private void PutInBackup(EarlierColors copy)
            {
                for (int i = 0; i < 4; i++) copy.Pages[i].CopyTo(Backup(), PageSize * (copy.Banks[i] - 1));
            }

            private static bool IsBlank(EarlierColors copy) => copy.Pages.Any(p => p.Take(MatrixBytes).All(v => v == 0));

            /// <summary>Makes sure AutoCal has a copy of the slots it is about to write over. Only reads the projector.</summary>
            /// <param name="earlier">From a stopped calibration: what is stored now is already that one's.</param>
            public EarlierColors CheckBackup(EarlierColors earlier)
            {
                DropBackup(); // Until it is sure. Reading the slots again sets the flag.
                var banks = SlotsInUse();
                if (earlier != null && earlier.Banks.SequenceEqual(banks))
                {
                    PutInBackup(earlier);
                    Field("spi_m2data_reset_flag").SetValue(_ctrl, true);
                    return earlier;
                }
                bool moved = Field("aperture_before").GetValue(_ctrl) != null;
                // The NZ800 and NZ900 have a fifth color matrix for each aperture, and AutoCal makes the same mistake with it.
                if (moved && _type.GetMethod("backupM2FreePointBankLeo4", Flags) != null &&
                    _type.GetField("spi_m2data_freepoint_reset_flag", Flags) is FieldInfo fifth && fifth.GetValue(_ctrl) is bool on && on)
                {
                    fifth.SetValue(_ctrl, false);
                    try { Call("backupM2FreePointBankLeo4"); }
                    catch (InvalidOperationException) { fifth.SetValue(_ctrl, false); }
                }
                for (int i = 1; ; i++)
                {
                    var copy = CopyOf(banks);
                    if (!IsBlank(copy) && !(moved && i == 1)) // What is there then is from another calibration.
                    {
                        Field("spi_m2data_reset_flag").SetValue(_ctrl, true);
                        return copy;
                    }
                    if (i == 3) throw new InvalidOperationException("the projector didn't answer");
                    ArgyllBridge.Log("Corrections: AutoCal has no copy of the color slots " + string.Join(" ", banks) + " yet, reading them.");
                    try { Call("backupM2BankLeo3"); }
                    catch (InvalidOperationException) { }
                    DropBackup();
                }
            }

            public void CheckBeforeRestore(EarlierColors earlier)
            {
                CheckFifthBeforeRestore();
                if (earlier == null && !HasBackup()) return;
                var banks = SlotsInUse();
                if (earlier != null && earlier.Banks.SequenceEqual(banks))
                {
                    PutInBackup(earlier);
                    Field("spi_m2data_reset_flag").SetValue(_ctrl, true);
                    return;
                }
                if (!IsBlank(CopyOf(banks))) return;
                DropBackup();
                ArgyllBridge.Log("Corrections: AutoCal has no copy of the earlier colors, so it doesn't put any back.");
                TellNotBack(NoCopy);
            }

            /// <summary>
            /// The NZ800's and NZ900's fifth matrix, slots 37 to 44, has a copy and a flag of its own. In Standard Mode nothing
            /// has written over that slot, so not putting it back loses nothing.
            /// </summary>
            private void CheckFifthBeforeRestore()
            {
                var flag = _type.GetField("spi_m2data_freepoint_reset_flag", Flags);
                if (!(flag?.GetValue(_ctrl) is bool on && on) || !(_type.GetField("spi_m2data_freepoint_before", Flags)?.GetValue(_ctrl) is byte[] all)) return;
                int at = PageSize * (Convert.ToInt32(Call("getM2FreePointBankNo_LEO4")) - 37);
                if (at >= 0 && at + PageSize <= all.Length && all.Skip(at).Take(MatrixBytes).Any(v => v != 0)) return;
                flag.SetValue(_ctrl, false);
                ArgyllBridge.Log("Corrections: AutoCal has no copy of the fifth color matrix, so it doesn't put any back.");
            }

            /// <summary>Stores them again, and reads each slot to make sure.</summary>
            public void RestoreEarlierColors(EarlierColors earlier)
            {
                var words = earlier.Words();
                if (!Retry("put the earlier colors back", () =>
                    {
                        WriteSlots(words, earlier.Banks);
                        ReloadColors();
                        for (int i = 0; i < 4; i++)
                        {
                            var got = new object[] { (int)earlier.Banks[i], null };
                            Call("getM2data_LEO3", new[] { typeof(int), typeof(byte[]).MakeByRefType() }, got);
                            if (!(got[1] is byte[] page && page.Take(MatrixBytes).SequenceEqual(earlier.Pages[i].Take(MatrixBytes))))
                                throw new InvalidOperationException("color slot " + earlier.Banks[i] + " doesn't have them");
                        }
                        Call("setToCEDIA");
                    }))
                    throw new InvalidOperationException("the projector didn't take them");
            }

            private bool PutStatusBack(string setting, int before) => Retry("put Low Latency or Clear Motion Drive back", () =>
            {
                Call(setting, new[] { typeof(int) }, before);
                Thread.Sleep(1000); // As AutoCal does.
            });

            /// <summary>Makes the projector use the stored colors. The gamma stored in it is in use after this too.</summary>
            public void ReloadColors()
            {
                Call("setToCompatible");
                Call("reloadCMSData");
                Call("setToCEDIA");
                Thread.Sleep(WriteSettle);
            }

            /// <summary>After a failure or Stop: AutoCal's own colors again. The caller sends the gamma after it.</summary>
            public void PutColorsBack(ushort[] matrix, StoredColors stored)
            {
                if (stored != null && !Retry("put AutoCal's stored colors back", () =>
                    {
                        StoreColors(stored.Words, stored.Banks);
                        ReloadColors();
                        // A refused store isn't an error to AutoCal, but it shows in the mix.
                        if (matrix == null || LdPowerChanged) return;
                        var got = ReadMatrix(2);
                        if (Enumerable.Range(0, 9).Any(k => Math.Abs((short)got[k] - (short)matrix[k]) > 12))
                            throw new InvalidOperationException("the projector is still on other colors");
                    }))
                    Mixed = true;
                if (matrix != null && !Retry("put AutoCal's colors back", () => WriteMatrix(matrix)))
                    Mixed = true;
            }

            /// <summary>False when it didn't work three times in a row.</summary>
            private bool Retry(string what, Action action)
            {
                for (int i = 1; i <= 3; i++)
                {
                    try
                    {
                        ClearError();
                        action();
                        return true;
                    }
                    catch (Exception ex) when (!(ex is ThreadAbortException))
                    {
                        ArgyllBridge.Log($"Corrections: couldn't {what} (try {i}): {Message(ex)}.");
                        // Without a connection every command waits for one, and Stop holds AutoCal's window until this is through.
                        if (_type.GetField("okNetWork", Flags)?.GetValue(_ctrl) is bool connected && !connected) return false;
                        Thread.Sleep(500);
                    }
                }
                return false;
            }
        }
    }
}
