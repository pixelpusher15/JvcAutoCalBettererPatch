using System;
using System.Reflection;
using System.Threading;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Shows and clears a full-field 100% white pattern on the projector through AutoCal's own functions,
    /// the same calls AutoCal's sensor placement screen (SetItem) makes, so no projector commands are
    /// invented here. Only works inside AutoCal while it holds the projector connection, which it does
    /// from the Select Sensor screen onwards.
    /// </summary>
    internal static class ProjectorPattern
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const int WhitePattern = 8; // AutoCal's placement pattern: internal white raster at level 4095/4095/4095
        private const int X75WhitePattern = 5; // what SetItem_Load uses on the DLA-X75 instead
        private static readonly object Gate = new object();
        private static bool _dynamicOff;

        /// <summary>Returns AutoCal's AppControl when it is connected to the projector, otherwise null.</summary>
        /// <remarks>
        /// With <paramref name="requireReady"/> false, a connection AutoCal has flagged after a failed command still
        /// counts: cleanup must still try to put the projector back.
        /// </remarks>
        private static object GetConnectedMainCtrl(out string whyNot, bool requireReady = true)
        {
            whyNot = null;
            var mainCtrl = Assembly.GetEntryAssembly()?.GetType("AppCtrl.Program")?.GetField("mainCtrl", Flags)?.GetValue(null);
            if (mainCtrl == null)
            {
                whyNot = "not running inside AutoCal";
                return null;
            }
            var t = mainCtrl.GetType();
            bool connected = t.GetProperty("OkNetWork", Flags)?.GetValue(mainCtrl) is bool ok && ok;
            string state = t.GetField("process_type", Flags)?.GetValue(mainCtrl)?.ToString();
            if (!connected || (requireReady && state != "DO"))
            {
                whyNot = "AutoCal is not connected to the projector";
                return null;
            }
            return mainCtrl;
        }

        /// <summary>Puts up 100% white. Returns false (with a reason) if the projector can't be driven.</summary>
        public static bool ShowWhite(out string whyNot)
        {
            lock (Gate)
            {
                var mainCtrl = GetConnectedMainCtrl(out whyNot);
                if (mainCtrl == null) return false;
                var t = mainCtrl.GetType();
                try
                {
                    // As SetItem_Load: laser dynamic control / dynamic iris off (AutoCal remembers the setting and
                    // puts it back in Clear), so the reading isn't of a dimmed white.
                    var setDynamicOff = t.GetMethod("setDynamic_OFF", Flags, null, new[] { typeof(bool) }, null);
                    if (setDynamicOff != null)
                    {
                        setDynamicOff.Invoke(mainCtrl, new object[] { true });
                        _dynamicOff = true;
                    }

                    // The DLA-X75 uses a different pattern number, and no menu-pattern check, in SetItem_Load.
                    bool x75 = t.GetProperty("PJ_Type", Flags)?.GetValue(mainCtrl)?.ToString() == "X75";
                    if (!x75)
                    {
                        // Turn the projector's own menu test pattern off first; it needs a moment.
                        t.GetMethod("getTestpatternOff", Flags, null, Type.EmptyTypes, null)?.Invoke(mainCtrl, null);
                        if (!(t.GetProperty("Testpattern_Off", Flags)?.GetValue(mainCtrl) is bool off && off))
                        {
                            t.GetMethod("setTestpatternOff", Flags, null, Type.EmptyTypes, null)?.Invoke(mainCtrl, null);
                            Thread.Sleep(3500);
                        }
                    }

                    t.GetMethod("setTestPattern", Flags, null, new[] { typeof(int) }, null)
                        ?.Invoke(mainCtrl, new object[] { x75 ? X75WhitePattern : WhitePattern });
                    if (t.GetProperty("OnReonInternalPattern", Flags)?.GetValue(mainCtrl) is bool on && on)
                        return true;
                    whyNot = "the projector did not accept the white pattern";
                    Clear();
                    return false;
                }
                catch (Exception ex)
                {
                    whyNot = (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;
                    Clear();
                    return false;
                }
            }
        }

        /// <summary>Removes the pattern again, as SetItem does when it closes.</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                // Not only when AutoCal is ready: a failed white pattern leaves its connection flagged, and the
                // dynamic control setting ShowWhite turned off must still go back on the projector.
                var mainCtrl = GetConnectedMainCtrl(out _, requireReady: false);
                if (mainCtrl == null) return;
                var t = mainCtrl.GetType();
                try
                {
                    t.GetMethod("setTestPattern", Flags, null, new[] { typeof(int) }, null)?.Invoke(mainCtrl, new object[] { 0 });
                    if (t.GetProperty("OnSAXPattern", Flags)?.GetValue(mainCtrl) is bool sax && sax)
                        t.GetMethod("setSaxPattern_leo3", Flags, null, new[] { typeof(int), typeof(bool) }, null)
                            ?.Invoke(mainCtrl, new object[] { 0, false });
                }
                catch { }
                try
                {
                    // Put back the dynamic control setting ShowWhite turned off, as AutoCal does when leaving SetItem.
                    if (_dynamicOff)
                    {
                        _dynamicOff = false;
                        t.GetMethod("setDynamic_OFF", Flags, null, new[] { typeof(bool) }, null)
                            ?.Invoke(mainCtrl, new object[] { false });
                    }
                }
                catch { }
            }
        }
    }
}
