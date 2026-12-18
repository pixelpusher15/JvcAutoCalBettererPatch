using System;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Keeps the colour temperature on AutoCal's Calibration Results screen right when the meter reads with a CIE 2015
    /// observer.
    ///
    /// 2015 readings reach AutoCal unconverted, so the x, y it shows are that observer's. AutoCal works out the colour
    /// temperature, and its distance from the Planckian locus, with a Robertson table (uvt) built for CIE 1931: applied
    /// to 2015 10° x, y it reads about 50 K low (a few kelvin for 2015 2°). The patched calcColotTemp reads its table through
    /// <see cref="RobertsonForDisplay"/>, which stands in the same table built for the 2015 observer. With CIE 1931 (or
    /// AutoCal's own meters) AutoCal's table is used as it is.
    /// </summary>
    public static class ObserverColourTemp
    {
        private static readonly object Sync = new object();
        private static bool _sessionKnown;
        private static string _session;
        private static string _saved;
        private static DateTime _savedCheckedUtc = DateTime.MinValue;

        /// <summary>
        /// Records the CIE 2015 observer an ArgyllCMS meter session reads with (null: CIE 1931) when AutoCal connects it.
        /// </summary>
        internal static void NoteSession(string observer2015)
        {
            lock (Sync)
            {
                _sessionKnown = true;
                _session = ArgyllConfig.Is2015Observer(observer2015) ? ArgyllConfig.NormalizeObserver(observer2015) : null;
            }
        }

        /// <summary>One of AutoCal's own sensor tiles was picked: its readings are plain CIE 1931.</summary>
        public static void NoteNativeSensor() => NoteSession(null);

        /// <summary>
        /// The CIE 2015 observer AutoCal's readings were taken with, or null for CIE 1931. Once a meter has been connected
        /// in this AutoCal session, that meter decides; before that, the saved ArgyllCMS settings do.
        /// </summary>
        public static string Current()
        {
            lock (Sync)
            {
                if (_sessionKnown)
                    return _session;
                if ((DateTime.UtcNow - _savedCheckedUtc).TotalSeconds < 2)
                    return _saved;
            }

            string saved = null;
            try
            {
                var cfg = ArgyllConfig.Load();
                if (cfg.Enabled && cfg.ObserverInEffect(null, null))
                    saved = ArgyllConfig.NormalizeObserver(cfg.Observer);
            }
            catch
            {
                saved = null;
            }

            lock (Sync)
            {
                _saved = saved;
                _savedCheckedUtc = DateTime.UtcNow;
                return _sessionKnown ? _session : saved;
            }
        }

        /// <summary>
        /// Called where calcColotTemp reads its Robertson table (uvt): returns the table for the observer the readings
        /// were taken with. Only a table of the same shape stands in, so AutoCal's loops never run past the end.
        /// </summary>
        public static double[,] RobertsonForDisplay(double[,] uvt)
        {
            if (uvt == null) return null;
            double[,] table;
            switch (Current())
            {
                case ArgyllConfig.Observer2015: table = Robertson2015_2; break;
                case ArgyllConfig.Observer2015_10: table = Robertson2015_10; break;
                default: return uvt;
            }
            if (table.GetLength(0) != uvt.GetLength(0) || table.GetLength(1) != uvt.GetLength(1)) return uvt;
            return (double[,])table.Clone();
        }

        // u, v, slope of the isotemperature lines at AutoCal's 31 mired steps, in the layout of its uvt table.
        // Computed with ArgyllCMS 3.3.0 spec2cie -o 2012_2 / -o 2012_10 (its names for the CIE 2015 2° and 10°
        // observers) from Planck spectra, 360 to 830 nm in 1 nm steps, c2 = 1.4388e-2 m·K; slopes from the locus half a
        // mired either side. The same method run with 1931_2 reproduces AutoCal's table to within 0.00006 in u, v.
        internal static readonly double[,] Robertson2015_2 =
        {
            { 0.17625, 0.26227, -0.30475 }, { 0.17700, 0.26469, -0.31653 }, { 0.17784, 0.26731, -0.33052 },
            { 0.17879, 0.27010, -0.34699 }, { 0.17984, 0.27306, -0.36593 }, { 0.18101, 0.27615, -0.38797 },
            { 0.18229, 0.27935, -0.41266 }, { 0.18369, 0.28265, -0.44001 }, { 0.18522, 0.28600, -0.47023 },
            { 0.18687, 0.28938, -0.50302 }, { 0.18864, 0.29278, -0.53902 }, { 0.19357, 0.30117, -0.64119 },
            { 0.19920, 0.30921, -0.76266 }, { 0.20542, 0.31670, -0.90549 }, { 0.21215, 0.32353, -1.07319 },
            { 0.21930, 0.32965, -1.26995 }, { 0.22678, 0.33507, -1.50233 }, { 0.23452, 0.33981, -1.77900 },
            { 0.24245, 0.34391, -2.11104 }, { 0.25051, 0.34741, -2.51417 }, { 0.25865, 0.35037, -3.01109 },
            { 0.26684, 0.35286, -3.62927 }, { 0.27503, 0.35491, -4.41331 }, { 0.28320, 0.35658, -5.43190 },
            { 0.29133, 0.35792, -6.80707 }, { 0.29938, 0.35898, -8.70367 }, { 0.30736, 0.35978, -11.50401 },
            { 0.31523, 0.36037, -15.95625 }, { 0.32300, 0.36077, -24.11006 }, { 0.33065, 0.36101, -43.35727 },
            { 0.33818, 0.36113, -141.61449 },
        };

        internal static readonly double[,] Robertson2015_10 =
        {
            { 0.17597, 0.26634, -0.33828 }, { 0.17673, 0.26854, -0.35265 }, { 0.17759, 0.27092, -0.36761 },
            { 0.17855, 0.27347, -0.38571 }, { 0.17962, 0.27617, -0.40621 }, { 0.18080, 0.27900, -0.42972 },
            { 0.18211, 0.28194, -0.45654 }, { 0.18353, 0.28497, -0.48586 }, { 0.18508, 0.28806, -0.51821 },
            { 0.18676, 0.29119, -0.55330 }, { 0.18856, 0.29433, -0.59146 }, { 0.19359, 0.30214, -0.69969 },
            { 0.19932, 0.30967, -0.82749 }, { 0.20568, 0.31675, -0.97625 }, { 0.21257, 0.32325, -1.14951 },
            { 0.21990, 0.32913, -1.35165 }, { 0.22758, 0.33438, -1.58792 }, { 0.23553, 0.33900, -1.86724 },
            { 0.24369, 0.34303, -2.19958 }, { 0.25198, 0.34650, -2.60061 }, { 0.26037, 0.34946, -3.08935 },
            { 0.26879, 0.35196, -3.69236 }, { 0.27721, 0.35404, -4.45547 }, { 0.28560, 0.35575, -5.43136 },
            { 0.29394, 0.35714, -6.73725 }, { 0.30219, 0.35823, -8.51399 }, { 0.31034, 0.35908, -11.08800 },
            { 0.31837, 0.35970, -15.07098 }, { 0.32627, 0.36014, -22.00639 }, { 0.33404, 0.36042, -36.91450 },
            { 0.34166, 0.36057, -90.41020 },
        };
    }
}
