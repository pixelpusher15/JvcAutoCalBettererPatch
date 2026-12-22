using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Where AutoCal's white lands, as AutoCal itself sees it, for one projector, meter, correction file and observer.
    ///
    /// AutoCal calibrates the white to its colour profile's white, but on the NZ500 the result lands a constant step
    /// off it (about -0.0040 / -0.0066 in x, y with an i1 Display Pro and the NZ500 CCSS, whichever profile is picked).
    /// Knowing that landing point, the bridge can show AutoCal slightly different readings while it calibrates, so
    /// that the white it lands on is the target: <see cref="Matrix"/> gives the 3x3 that does that.
    ///
    /// The matrix only re-weights the primaries (it is diagonal in the basis of the primaries measured after the run
    /// that found the landing point), so it moves where white lands without moving the primaries' chromaticities.
    /// </summary>
    public sealed class WhiteCorrection
    {
        public const double D65X = 0.3127;
        public const double D65Y = 0.3290;

        /// <summary>A correction re-weights no primary by more than this (a larger one means a bad measurement).</summary>
        public const double MaxWeightChange = 0.15;

        /// <summary>A landing point further than this from the target (in x or y) is treated as a bad measurement.</summary>
        public const double MaxLandingDistance = 0.03;

        /// <summary>A white this close to the target (largest of |dx|, |dy|) needs no refinement.</summary>
        public const double GoodEnough = 0.0015;

        public string ProjectorSerial { get; set; } = "";
        public string MeterName { get; set; } = "";
        /// <summary>The correction file's name (no folder); "" for none.</summary>
        public string CorrectionFile { get; set; } = "";
        public string Observer { get; set; } = ArgyllConfig.Observer1931;
        /// <summary>
        /// The projector's Color Temp. setting the landing point was measured at, as AutoCal names it (e.g. "6500K"); ""
        /// when not known. For information only: AutoCal calibrates and measures with the colour-temperature correction
        /// bypassed, so the landing point is the calibrated base white, which every Color Temp setting is applied on top of.
        /// </summary>
        public string ColorTemp { get; set; } = "";
        /// <summary>The colour profile of the run that measured the landing point (for information only).</summary>
        public string ColorProfile { get; set; } = "";

        /// <summary>Where AutoCal's 100% white lands, as AutoCal sees it (CIE x).</summary>
        public double LandingX { get; set; }
        /// <summary>Where AutoCal's 100% white lands, as AutoCal sees it (CIE y).</summary>
        public double LandingY { get; set; }

        /// <summary>The primaries the correction is built on: red x, y, green x, y, blue x, y.</summary>
        public double[] Primaries { get; set; } = (double[])Bt709.Clone();

        /// <summary>The white measured after the last run that used this correction (x, y), or null.</summary>
        public double[] LastCheck { get; set; }

        /// <summary>The white target of that run (x, y), or null.</summary>
        public double[] LastCheckTarget { get; set; }

        public string Created { get; set; } = "";
        public string Updated { get; set; } = "";

        /// <summary>How many runs have gone into the landing point (1 = measured once, more = refined).</summary>
        public int Runs { get; set; } = 1;

        internal static readonly double[] Bt709 = { 0.640, 0.330, 0.300, 0.600, 0.150, 0.060 };

        /// <summary>
        /// A new correction from a run calibrated without one: <paramref name="white"/> and <paramref name="primaries"/>
        /// are the readings AutoCal took after calibrating (its 100% white and its red, green and blue).
        /// </summary>
        public static WhiteCorrection FromUncorrectedRun(double[] white, double[][] primaries)
        {
            var c = new WhiteCorrection
            {
                Primaries = PrimariesOrDefault(primaries),
                Created = Now(),
                Updated = Now(),
                Runs = 1
            };
            var xy = Chromaticity(white);
            c.LandingX = xy[0];
            c.LandingY = xy[1];
            return c;
        }

        /// <summary>
        /// The same correction after a run that used it for <paramref name="targetX"/>, <paramref name="targetY"/> and
        /// still landed at <paramref name="white"/> (real readings): the landing point moves to where AutoCal saw that
        /// white, which is where it really lands.
        /// </summary>
        public WhiteCorrection Refined(double targetX, double targetY, double[] white)
        {
            var t = Matrix(targetX, targetY);
            var seen = Multiply(t, Normalised(white));
            var xy = Chromaticity(seen);
            var c = Copy();
            c.LandingX = xy[0];
            c.LandingY = xy[1];
            c.Runs = Runs + 1;
            c.Updated = Now();
            c.LastCheck = null;
            c.LastCheckTarget = null;
            return c;
        }

        /// <summary>
        /// The 3x3 that maps real XYZ to what AutoCal is shown while it calibrates, so that its white lands on
        /// <paramref name="targetX"/>, <paramref name="targetY"/>: T·target = landing point (both at Y = 1), and T keeps
        /// each primary's chromaticity.
        /// </summary>
        public double[,] Matrix(double targetX, double targetY)
        {
            var p = PrimaryMatrix(Primaries);
            var pInv = Inverse(p);
            var l = Multiply(pInv, XyzFromXy(LandingX, LandingY));
            var g = Multiply(pInv, XyzFromXy(targetX, targetY));
            var k = new double[3];
            for (int i = 0; i < 3; i++)
                k[i] = l[i] / g[i];
            var pk = new double[3, 3];
            for (int r = 0; r < 3; r++)
                for (int col = 0; col < 3; col++)
                    pk[r, col] = p[r, col] * k[col];
            return Multiply(pk, pInv);
        }

        /// <summary>
        /// Null when the correction can be used for this target, otherwise why not: a landing point or primaries that
        /// look like a bad measurement.
        /// </summary>
        public string Problem(double targetX, double targetY)
        {
            if (!IsChromaticity(LandingX, LandingY))
                return "AutoCal's white isn't a valid color";
            if (Math.Abs(LandingX - targetX) > MaxLandingDistance || Math.Abs(LandingY - targetY) > MaxLandingDistance)
                return string.Format(CultureInfo.InvariantCulture,
                    "AutoCal's white ({0:0.0000}, {1:0.0000}) is too far from the target ({2:0.0000}, {3:0.0000}) to correct",
                    LandingX, LandingY, targetX, targetY);
            double[] k;
            try
            {
                var pInv = Inverse(PrimaryMatrix(Primaries));
                var l = Multiply(pInv, XyzFromXy(LandingX, LandingY));
                var g = Multiply(pInv, XyzFromXy(targetX, targetY));
                k = new[] { l[0] / g[0], l[1] / g[1], l[2] / g[2] };
            }
            catch (InvalidOperationException)
            {
                return "The measured primaries aren't usable";
            }
            if (k.Any(v => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v - 1) > MaxWeightChange))
                return "The correction would change a primary by more than 15%";
            return null;
        }

        /// <summary>Largest of |dx|, |dy| between a white and a target.</summary>
        public static double Miss(double x, double y, double targetX, double targetY) =>
            Math.Max(Math.Abs(x - targetX), Math.Abs(y - targetY));

        public bool Matches(string serial, string meterName, string correctionFile, string observer, string colorTemp = null)
        {
            if (!string.IsNullOrEmpty(serial) && !string.IsNullOrEmpty(ProjectorSerial) &&
                !string.Equals(serial, ProjectorSerial, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(colorTemp) && !string.IsNullOrEmpty(ColorTemp) &&
                !string.Equals(colorTemp.Trim(), ColorTemp.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            return string.Equals(MeterName ?? "", meterName ?? "", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(CorrectionFile ?? "", FileNameOf(correctionFile), StringComparison.OrdinalIgnoreCase) &&
                   ArgyllConfig.NormalizeObserver(Observer) == ArgyllConfig.NormalizeObserver(observer);
        }

        public static string FileNameOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFileName(path.Trim()); }
            catch (ArgumentException) { return path.Trim(); }
        }

        public WhiteCorrection Copy()
        {
            var c = (WhiteCorrection)MemberwiseClone();
            c.Primaries = (double[])Primaries?.Clone();
            c.LastCheck = (double[])LastCheck?.Clone();
            c.LastCheckTarget = (double[])LastCheckTarget?.Clone();
            return c;
        }

        // ---------- colour maths ----------

        public static double[] XyzFromXy(double x, double y) => new[] { x / y, 1.0, (1 - x - y) / y };

        public static double[] Chromaticity(double[] xyz)
        {
            var s = xyz[0] + xyz[1] + xyz[2];
            if (!(s > 1e-12)) return new[] { 0.0, 0.0 };
            return new[] { xyz[0] / s, xyz[1] / s };
        }

        /// <summary>Colour temperature (K) of a chromaticity, McCamy's approximation (for messages only).</summary>
        public static double Cct(double x, double y)
        {
            var n = (x - 0.3320) / (0.1858 - y);
            return 449 * n * n * n + 3525 * n * n + 6823.3 * n + 5520.33;
        }

        private static double[] Normalised(double[] xyz)
        {
            var y = xyz[1];
            if (!(y > 1e-12)) throw new InvalidOperationException("The white reading has no luminance.");
            return new[] { xyz[0] / y, 1.0, xyz[2] / y };
        }

        private static bool IsChromaticity(double x, double y) =>
            x > 0.05 && x < 0.75 && y > 0.05 && y < 0.85 && x + y < 1;

        /// <summary>
        /// The measured primaries when they are usable (each a valid colour, together a proper triangle), otherwise
        /// BT.709's.
        /// </summary>
        private static double[] PrimariesOrDefault(double[][] primaries)
        {
            if (primaries == null || primaries.Length != 3 || primaries.Any(p => p == null || p.Length != 3))
                return (double[])Bt709.Clone();
            var xy = new double[6];
            for (int i = 0; i < 3; i++)
            {
                var c = Chromaticity(primaries[i]);
                if (!IsChromaticity(c[0], c[1])) return (double[])Bt709.Clone();
                xy[2 * i] = c[0];
                xy[2 * i + 1] = c[1];
            }
            // Signed area of the red, green, blue triangle: BT.709's is about 0.112; a collapsed one means bad readings.
            var area = 0.5 * ((xy[2] - xy[0]) * (xy[5] - xy[1]) - (xy[4] - xy[0]) * (xy[3] - xy[1]));
            return area > 0.05 ? xy : (double[])Bt709.Clone();
        }

        private static double[,] PrimaryMatrix(double[] xy)
        {
            if (xy == null || xy.Length != 6) xy = Bt709;
            var m = new double[3, 3];
            for (int col = 0; col < 3; col++)
            {
                var v = XyzFromXy(xy[2 * col], xy[2 * col + 1]);
                for (int r = 0; r < 3; r++) m[r, col] = v[r];
            }
            return m;
        }

        public static double[] Multiply(double[,] m, double[] v)
        {
            var r = new double[3];
            for (int i = 0; i < 3; i++)
                r[i] = m[i, 0] * v[0] + m[i, 1] * v[1] + m[i, 2] * v[2];
            return r;
        }

        private static double[,] Multiply(double[,] a, double[,] b)
        {
            var r = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            return r;
        }

        private static double[,] Inverse(double[,] m)
        {
            var det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
                    - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
                    + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            if (Math.Abs(det) < 1e-12) throw new InvalidOperationException("Singular matrix.");
            var r = new double[3, 3];
            r[0, 0] = (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) / det;
            r[0, 1] = (m[0, 2] * m[2, 1] - m[0, 1] * m[2, 2]) / det;
            r[0, 2] = (m[0, 1] * m[1, 2] - m[0, 2] * m[1, 1]) / det;
            r[1, 0] = (m[1, 2] * m[2, 0] - m[1, 0] * m[2, 2]) / det;
            r[1, 1] = (m[0, 0] * m[2, 2] - m[0, 2] * m[2, 0]) / det;
            r[1, 2] = (m[0, 2] * m[1, 0] - m[0, 0] * m[1, 2]) / det;
            r[2, 0] = (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]) / det;
            r[2, 1] = (m[0, 1] * m[2, 0] - m[0, 0] * m[2, 1]) / det;
            r[2, 2] = (m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0]) / det;
            return r;
        }

        private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>The saved white corrections (%LocalAppData%\JvcAutoCalBettererPatch\white_corrections.json).</summary>
    public static class WhiteCorrectionStore
    {
        public const string FileName = "white_corrections.json";
        private static readonly object Sync = new object();

        public static string Path => System.IO.Path.Combine(ArgyllConfig.GetUserDataDir(), FileName);

        public static List<WhiteCorrection> LoadAll()
        {
            lock (Sync)
            {
                try
                {
                    if (!File.Exists(Path)) return new List<WhiteCorrection>();
                    var list = new JavaScriptSerializer().Deserialize<List<WhiteCorrection>>(File.ReadAllText(Path, Encoding.UTF8));
                    return list?.Where(c => c != null).ToList() ?? new List<WhiteCorrection>();
                }
                catch
                {
                    return new List<WhiteCorrection>();
                }
            }
        }

        /// <summary>
        /// The saved correction for this projector, meter, correction file, observer and Color Temp. setting. With no
        /// serial or setting (not known yet), the most recent one that fits the rest.
        /// </summary>
        public static WhiteCorrection Find(string serial, string meterName, string correctionFile, string observer, string colorTemp = null)
        {
            return LoadAll()
                .Where(c => c.Matches(serial, meterName, correctionFile, observer, colorTemp))
                .OrderByDescending(c => c.Updated ?? "", StringComparer.Ordinal)
                .FirstOrDefault();
        }

        /// <summary>Saves <paramref name="correction"/>, replacing any saved for the same projector, meter, correction and observer.</summary>
        public static void Save(WhiteCorrection correction)
        {
            lock (Sync)
            {
                var list = LoadAll();
                list.RemoveAll(c => SameKey(c, correction));
                list.Add(correction);
                Write(list);
            }
        }

        /// <summary>Deletes every saved correction for this meter, correction file and observer (and projector, when given).</summary>
        public static int Remove(string serial, string meterName, string correctionFile, string observer, string colorTemp = null)
        {
            lock (Sync)
            {
                var list = LoadAll();
                int n = list.RemoveAll(c => c.Matches(serial, meterName, correctionFile, observer, colorTemp));
                if (n > 0) Write(list);
                return n;
            }
        }

        private static bool SameKey(WhiteCorrection a, WhiteCorrection b) =>
            string.Equals(a.ProjectorSerial ?? "", b.ProjectorSerial ?? "", StringComparison.OrdinalIgnoreCase) &&
            a.Matches(b.ProjectorSerial, b.MeterName, b.CorrectionFile, b.Observer);

        private static void Write(List<WhiteCorrection> list)
        {
            Directory.CreateDirectory(ArgyllConfig.GetUserDataDir());
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, ArgyllConfig.PrettyPrintJson(new JavaScriptSerializer().Serialize(list)), Encoding.UTF8);
            if (File.Exists(Path)) File.Replace(tmp, Path, null);
            else File.Move(tmp, Path);
        }
    }
}
