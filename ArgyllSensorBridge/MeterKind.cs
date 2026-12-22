using System;
using System.Text.RegularExpressions;

namespace ArgyllSensorBridge
{
    /// <summary>What a meter can do with spotread's correction and display-type options.</summary>
    public enum MeterKind
    {
        /// <summary>Not recognised: pass every option through and let spotread decide.</summary>
        Unknown,
        /// <summary>i1Display Pro / Calibrite / Spyder etc.: .ccss and .ccmx corrections, -y display types.</summary>
        Colorimeter,
        /// <summary>Klein K1/K8/K10: .ccmx matrices only, no -y display types.</summary>
        Klein,
        /// <summary>JETI specbos/spectraval, i1Pro, ColorMunki Photo etc.: measure the spectrum, no correction.</summary>
        Spectrometer
    }

    public static class MeterKinds
    {
        private static readonly Regex NameInParens = new Regex(@"\((?<name>[^()]+)\)\s*$", RegexOptions.Compiled);

        /// <summary>
        /// The meter name inside a spotread port description such as
        /// "hid:/31 (X-Rite i1 DisplayPro, ColorMunki Display)" or "COM3 (JETI specbos 1211)".
        /// Returns null when the description carries no name (an unidentified serial port).
        /// </summary>
        public static string NameFromDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description)) return null;
            var m = NameInParens.Match(description);
            return m.Success ? m.Groups["name"].Value.Trim() : null;
        }

        public static MeterKind Classify(string meterName)
        {
            if (string.IsNullOrWhiteSpace(meterName)) return MeterKind.Unknown;
            var n = meterName;

            if (Has(n, "Klein") || Regex.IsMatch(n, @"\bK-?(1|8|10)(-A)?\b", RegexOptions.IgnoreCase))
                return MeterKind.Klein;

            // Check colorimeter names first: "ColorMunki Display" is a colorimeter, "ColorMunki" alone is a spectrometer.
            if (Has(n, "DisplayPro") || Has(n, "Display Pro") || Has(n, "ColorMunki Display") || Has(n, "Spyder") ||
                Has(n, "i1 Display") || Has(n, "i1Display") || Has(n, "Calibrite") || Has(n, "Display Plus") ||
                Has(n, "DTP94") || Has(n, "Huey") || Has(n, "Smile") || Has(n, "HCFR"))
                return MeterKind.Colorimeter;

            if (Has(n, "JETI") || Has(n, "specbos") || Has(n, "spectraval") || Has(n, "i1 Pro") || Has(n, "i1Pro") ||
                Has(n, "i1 Studio") || Has(n, "ColorMunki") || Has(n, "Spectrolino") || Has(n, "SpectroScan") ||
                Has(n, "i1 Monitor") || Has(n, "EX1") || Regex.IsMatch(n, @"\bDTP(20|22|41|51)\b", RegexOptions.IgnoreCase))
                return MeterKind.Spectrometer;

            return MeterKind.Unknown;
        }

        public static bool UsesCorrection(MeterKind kind, string correctionPath)
        {
            if (string.IsNullOrWhiteSpace(correctionPath)) return false;
            switch (kind)
            {
                case MeterKind.Spectrometer:
                    return false;
                case MeterKind.Klein:
                    return correctionPath.Trim().EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase);
                default:
                    return true;
            }
        }

        public static bool UsesDisplayType(MeterKind kind) =>
            kind == MeterKind.Colorimeter || kind == MeterKind.Unknown;

        /// <summary>
        /// i1Display Pro family (incl. Calibrite and ColorMunki Display). ArgyllCMS can tell where its diffuser is, which
        /// it can't on the older i1 Display 1 and 2.
        /// </summary>
        public static bool HasDiffuser(string meterName)
        {
            if (string.IsNullOrWhiteSpace(meterName)) return false;
            var n = meterName;
            return Has(n, "DisplayPro") || Has(n, "Display Pro") || Has(n, "Display Plus") ||
                   Has(n, "Calibrite") || Has(n, "ColorMunki Display");
        }

        private static bool Has(string s, string part) => s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
