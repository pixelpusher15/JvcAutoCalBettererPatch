using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace AutoCalWindowMask
{
    /// <summary>
    /// Brings AutoCal 14's measurement-window sizes (100%, 25%, 10%) to AutoCal 13 for the NZ7, NZ8 and NZ9.
    /// AutoCal 13 has no window option. AutoCal 14 adds one, built on a window mask in the LEO3 chip:
    /// registers 304-311 (0x130-0x137) hold the window's corners, and AutoCal 14 writes them through
    /// AppControl.setDDRegister_leo3, which AutoCal 13 also has, unchanged.
    ///
    /// The patcher calls these methods from AutoCal 13's SetItem (meter placement) and doCalib screens.
    /// Everything goes through reflection on AutoCal's own objects, and every entry point swallows its
    /// errors, so a problem here can never stop a calibration: the worst case is a full-screen pattern.
    /// This assembly targets .NET 3.5 because that is what AutoCal 13 runs on.
    /// </summary>
    public static class TestPatternWindow
    {
        private const int FirstRegister = 304;
        private const BindingFlags AnyMember =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // Register values copied from AutoCal 14 v2.0 (AppControl.setTestPatternMask / clrTestPatternMask), in the
        // order AutoCal 14 writes them: left (hi, lo), right (hi, lo), top (hi, lo), bottom (hi, lo), in panel pixels.
        private static readonly byte[] FullScreen = { 0, 0, 15, 255, 0, 0, 8, 111 };    // 0-4095 x 0-2159
        private static readonly byte[] Window25 = { 4, 0, 12, 0, 2, 28, 6, 84 };        // 1024-3072 x 540-1620
        private static readonly byte[] Window10 = { 5, 120, 10, 135, 2, 226, 5, 141 };  // 1400-2695 x 738-1421

        private static readonly object Sync = new object();
        private static int _percent = 10;
        private static bool _windowOn;

        /// <summary>The window size in use: 100, 25 or 10. Each visit to the placement screen starts at 10.</summary>
        public static int Percent
        {
            get { return _percent; }
        }

        /// <summary>
        /// Called at the end of SetItem_Load, after AutoCal has put up its measurement pattern.
        /// Adds the window-size choice (where AutoCal 14 shows it) and shows the 10% window so the meter can be aimed at it.
        /// </summary>
        public static void OnSetItemLoad(Form setItem)
        {
            try
            {
                if (setItem == null || !IsSupportedProjector(setItem))
                    return;

                _percent = 10;
                AddSelector(setItem);
                Apply(setItem);
            }
            catch
            {
            }
        }

        /// <summary>Shows the chosen window. Called before each measurement loop in DoCalib_LEO3_LD.</summary>
        public static void Apply(object owner)
        {
            try
            {
                if (owner == null || !IsSupportedProjector(owner))
                    return;

                lock (Sync)
                {
                    var values = ValuesFor(_percent);
                    if (values == FullScreen)
                    {
                        if (!_windowOn || Write(owner, FullScreen))
                            _windowOn = false;
                        return;
                    }

                    // Marked on before writing: AutoCal aborts the calibration thread on Stop/Retry/close, and an
                    // abort mid-write must still leave Clear knowing the projector may show a window.
                    _windowOn = true;
                    // Half a window would stay for a whole stage, so a lost answer gets one more try.
                    if (!Write(owner, values))
                        Write(owner, values);
                }
            }
            catch
            {
            }
        }

        /// <summary>The projector may be showing a window, or half of one.</summary>
        public static bool IsOn
        {
            get { return _windowOn; }
        }

        /// <summary>
        /// Returns to a full-screen pattern. Called after each measurement loop and when the screens close. Not on another
        /// model: the window is then still up on the one before it, which lost its connection.
        /// </summary>
        public static void Clear(object owner)
        {
            try
            {
                if (owner == null || !IsSupportedProjector(owner))
                    return;

                lock (Sync)
                {
                    // Still on when an answer got lost, so that the next call tries again.
                    if (_windowOn && Write(owner, FullScreen))
                        _windowOn = false;
                }
            }
            catch
            {
            }
        }

        /// <summary>Full screen, whatever is up now: after a crash nobody knows.</summary>
        public static void Reset(object owner)
        {
            lock (Sync)
                _windowOn = true;
            Clear(owner);
        }

        private static byte[] ValuesFor(int percent)
        {
            switch (percent)
            {
                case 10: return Window10;
                case 25: return Window25;
                default: return FullScreen;
            }
        }

        /// <returns>False when the projector didn't answer.</returns>
        private static bool Write(object owner, byte[] values)
        {
            var mainCtrl = GetMainCtrl(owner);
            if (mainCtrl == null)
                return false;

            var setRegister = mainCtrl.GetType().GetMethod(
                "setDDRegister_leo3", AnyMember, null,
                new[] { typeof(byte), typeof(int), typeof(byte), typeof(bool) }, null);
            if (setRegister == null)
                return false;

            WaitForReplyInFlight(mainCtrl.GetType());

            // AutoCal notes an unanswered command here (0 is none). One from before says nothing about these, and the next
            // answered command would reset it anyway.
            var state = mainCtrl.GetType().GetField("process_type", AnyMember);
            if (state != null)
                state.SetValue(mainCtrl, Enum.ToObject(state.FieldType, 0));
            // After three tries without an answer AutoCal goes on as if it had worked, and only this one tells. The switch
            // back to its normal mode, which setDDRegister_leo3 does at the end, hides that, so it is done here.
            var error = mainCtrl.GetType().GetField("error_code", AnyMember);
            var normalMode = mainCtrl.GetType().GetMethod("setToCEDIA", AnyMember, null, Type.EmptyTypes, null);
            bool check = error != null && normalMode != null;
            for (int i = 0; i < values.Length; i++)
            {
                setRegister.Invoke(mainCtrl, new object[] { (byte)0, FirstRegister + i, values[i], !check });
                // SUCCESS, or GET_ERRORCODE: the projector answered but refuses it, so it shows no window either.
                int code = check ? Convert.ToInt32(error.GetValue(mainCtrl)) : 0;
                bool taken = code == 0 || code == 4;
                if (check)
                    normalMode.Invoke(mainCtrl, null);
                if (state != null && Convert.ToInt32(state.GetValue(mainCtrl)) != 0)
                    return false;
                if (!taken)
                    return false;
            }

            // AutoCal 14 waits this long after changing the mask before it measures.
            Thread.Sleep(200);
            return true;
        }

        /// <summary>
        /// When AutoCal stops a calibration, its thread can be aborted after sending a projector command but before
        /// the reply. AutoCal's static rcv_flag stays set until that reply (or its timeout) arrives, and a command
        /// sent meanwhile is dropped while the stale reply is taken as its answer: one window register would stay
        /// as it was. Waiting for the flag to clear, at most 2 seconds, avoids that. Normally it is already clear.
        /// </summary>
        private static void WaitForReplyInFlight(Type appControl)
        {
            var flag = appControl.GetField("rcv_flag", AnyMember);
            if (flag == null || !flag.IsStatic)
                return;
            for (int waited = 0; waited < 2000 && flag.GetValue(null) is bool busy && busy; waited += 20)
                Thread.Sleep(20);
        }

        /// <summary>NZ7, NZ8 and NZ9 only: AutoCal 13 sets b_leo3_lazor_flag for exactly those three.</summary>
        private static bool IsSupportedProjector(object owner)
        {
            var appControl = owner.GetType().Assembly.GetType("AppCtrl.AppControl");
            var flag = appControl == null ? null : appControl.GetField("b_leo3_lazor_flag", AnyMember);
            return flag != null && flag.GetValue(null) is bool on && on;
        }

        private static object GetMainCtrl(object owner)
        {
            var program = owner.GetType().Assembly.GetType("AppCtrl.Program");
            var field = program == null ? null : program.GetField("mainCtrl", AnyMember);
            return field == null ? null : field.GetValue(null);
        }

        /// <summary>The same box AutoCal 14 shows on this screen: same place, size, labels and colours.</summary>
        private static void AddSelector(Form setItem)
        {
            if (setItem.Controls.Find("groupBox_TestPatternSize", false).Length > 0)
                return;

            var box = new GroupBox
            {
                Name = "groupBox_TestPatternSize",
                BackColor = Color.Transparent,
                Location = new Point(588, 122),
                Size = new Size(200, 123),
                TabStop = false
            };

            var full = MakeOption("100% TestPattern Size", new Point(16, 14), 100, setItem);
            var p25 = MakeOption("25%", new Point(16, 36), 25, setItem);
            var p10 = MakeOption("10%", new Point(16, 58), 10, setItem);
            p10.Checked = true;

            box.Controls.Add(full);
            box.Controls.Add(p25);
            box.Controls.Add(p10);
            setItem.Controls.Add(box);
            box.BringToFront();
        }

        private static RadioButton MakeOption(string text, Point location, int percent, Form setItem)
        {
            var option = new RadioButton
            {
                Text = text,
                AutoSize = true,
                BackColor = Color.Transparent,
                ForeColor = Color.Gainsboro,
                Location = location,
                UseVisualStyleBackColor = false
            };

            option.CheckedChanged += delegate
            {
                if (!option.Checked || _percent == percent)
                    return;
                _percent = percent;
                Apply(setItem);
            };
            return option;
        }
    }
}
