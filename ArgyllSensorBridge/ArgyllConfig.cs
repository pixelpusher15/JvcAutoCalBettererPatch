using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ArgyllSensorBridge
{
    public sealed class ArgyllConfig
    {
        /// <summary>True = use ArgyllCMS (spotread.exe); False = pass through to JVC's native driver.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Relative to AutoCal directory (default ArgyllCMS\spotread.exe) or absolute path.</summary>
        public string SpotreadPath { get; set; } = @"ArgyllCMS\spotread.exe";

        /// <summary>"p" = Projector/Telephoto (default), "e" = Emissive/Display, "a" = Ambient</summary>
        public string MeasureMode { get; set; } = "p";

        /// <summary>Optional -y display type character ("", "l", "c")</summary>
        public string DisplayType { get; set; } = "";

        /// <summary>Optional path to .ccss or .ccmx meter correction file (-X)</summary>
        public string CorrectionFile { get; set; } = "";

        /// <summary>
        /// CIE Observer: <see cref="Observer1931"/>, <see cref="Observer2015"/> (-Q 2015_2) or
        /// <see cref="Observer2015_10"/> (-Q 2015_10).
        /// </summary>
        public string Observer { get; set; } = Observer1931;

        public const string Observer1931 = "1931_2";
        /// <summary>CIE 2015 2°.</summary>
        public const string Observer2015 = "2015_2";
        /// <summary>CIE 2015 10°.</summary>
        public const string Observer2015_10 = "2015_10";
        /// <summary>ArgyllCMS before 3.4 names the CIE 2015 observers "2012_2" and "2012_10" and refuses "2015_2"/"2015_10".</summary>
        public const string Observer2015OldName = "2012_2";
        public const string Observer2015_10OldName = "2012_10";

        /// <summary>
        /// The name spotread takes for <paramref name="observer"/>: ArgyllCMS before 3.4 (<paramref name="oldNames"/>)
        /// calls the CIE 2015 observers 2012_2 and 2012_10.
        /// </summary>
        public static string SpotreadObserverName(string observer, bool oldNames)
        {
            observer = NormalizeObserver(observer);
            if (!oldNames) return observer;
            if (observer == Observer2015) return Observer2015OldName;
            if (observer == Observer2015_10) return Observer2015_10OldName;
            return observer;
        }

        /// <summary>
        /// The observer the settings file had, when it is no longer offered and 1931 was put in its place
        /// (shown once in the dialog). Not saved.
        /// </summary>
        [ScriptIgnore]
        public string ReplacedObserver { get; private set; }

        /// <summary>
        /// Only the 1931 and the two 2015 observers are offered. 2015 readings reach AutoCal unconverted, as Calman
        /// and HCFR use them. Anything else saved by an older version falls back to 1931.
        /// </summary>
        public static string NormalizeObserver(string observer)
        {
            var o = (observer ?? "").Trim();
            if (string.Equals(o, Observer2015, StringComparison.OrdinalIgnoreCase)) return Observer2015;
            if (string.Equals(o, Observer2015_10, StringComparison.OrdinalIgnoreCase)) return Observer2015_10;
            return Observer1931;
        }

        /// <summary>True for the two CIE 2015 observers.</summary>
        public static bool Is2015Observer(string observer)
        {
            var o = NormalizeObserver(observer);
            return o == Observer2015 || o == Observer2015_10;
        }

        [ScriptIgnore]
        public bool Uses2015Observer => Is2015Observer(Observer);

        /// <summary>-H High-resolution 3.3nm spectral mode (i1Pro/ColorMunki)</summary>
        public bool HighRes { get; set; } = false;

        /// <summary>-N Disable automatic instrument calibration</summary>
        public bool DisableAutoCal { get; set; } = false;

        /// <summary>-Y A Disable adaptive integration time</summary>
        public bool NonAdaptive { get; set; } = false;

        /// <summary>Instrument port index (-c N). 0 = auto (first detected).</summary>
        public int PortIndex { get; set; } = 0;

        /// <summary>Name of the meter picked in the setup dialog (e.g. "JETI specbos 1211"); "" = not known.</summary>
        public string MeterName { get; set; } = "";

        /// <summary>Optional extra raw CLI arguments appended to spotread</summary>
        public string ExtraArgs { get; set; } = "";

        /// <summary>
        /// Unlock code for an i1Display Pro sold locked to other software (such as the Calman C6), as the user typed it;
        /// "" = none. See <see cref="TryParseUnlockCode"/>.
        /// </summary>
        public string UnlockCode { get; set; } = "";

        /// <summary>
        /// Turns an unlock code into the 16 hex digits ArgyllCMS takes in I1D3_ESCAPE. Accepts it the ways it gets
        /// posted: 16 digits, or two numbers with or without 0x, commas and brackets. Blank is valid and gives "".
        /// </summary>
        public static bool TryParseUnlockCode(string text, out string code)
        {
            code = "";
            text = (text ?? "").Trim();
            if (text.Length == 0) return true;
            var parts = Regex.Split(text, @"[\s{}()\[\],;:\-""']+").Where(p => p.Length > 0)
                .Select(p => p.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? p.Substring(2) : p).ToArray();
            if (parts.Length == 0 || parts.Any(p => !Regex.IsMatch(p, "^[0-9A-Fa-f]+$"))) return false;
            if (parts.Length == 2 && parts.All(p => p.Length <= 8))
                code = parts[0].PadLeft(8, '0') + parts[1].PadLeft(8, '0'); // a number written without its leading zeros
            else if (parts.Length == 1 && parts[0].Length == 16)
                code = parts[0];
            else
                return false;
            code = code.ToLowerInvariant();
            return true;
        }

        /// <summary>Optional constant multiplier on X, Y, Z (default 1.0)</summary>
        public double YScale { get; set; } = 1.0;

        /// <summary>Measurement timeout in milliseconds (dark patches can take 10-25s)</summary>
        public int TimeoutMs { get; set; } = 30000;

        /// <summary>Write diagnostic logs to %LocalAppData%\JvcAutoCalBettererPatch\argyll_bridge.log</summary>
        public bool EnableLog { get; set; } = true;

        /// <summary>Measures and corrects the colors at the end of a calibration with color (see <see cref="ResultFix"/>).</summary>
        public bool ColorFix { get; set; } = false;

        /// <summary>
        /// Stands for the laser level below LD Power 0. AutoCal's lowest, 1.0 A, would be LD Power -33.
        /// </summary>
        internal const int BelowLdPower0 = -33;

        /// <summary><see cref="ColorFix"/> corrects every laser level, not only the LD Power the calibration runs at.</summary>
        public bool AllLevels { get; set; } = false;

        /// <summary>The white <see cref="ColorFix"/> lands on, CIE x (default D65).</summary>
        public double WhiteTargetX { get; set; } = ColorMath.D65X;

        /// <summary>The white <see cref="ColorFix"/> lands on, CIE y (default D65).</summary>
        public double WhiteTargetY { get; set; } = ColorMath.D65Y;

        /// <summary>Measures and corrects the greys at the end of a calibration with gamma (see <see cref="ResultFix"/>).</summary>
        public bool GreyFix { get; set; } = false;

        /// <summary>Format version of the saved settings; 0 = saved before versioning existed.</summary>
        public int SettingsVersion { get; set; }

        /// <summary>
        /// 2: reading mode default changed from Display ("e") to Projector ("p").
        /// 3: the white point correction, which took two calibrations, became part of <see cref="ColorFix"/>.
        /// </summary>
        public const int CurrentSettingsVersion = 3;

        public const string ConfigFileName = "argyll_config.json";

        public static string GetInstallDir()
        {
            var asmLoc = typeof(ArgyllConfig).Assembly.Location;
            return !string.IsNullOrEmpty(asmLoc)
                ? Path.GetDirectoryName(asmLoc)
                : AppDomain.CurrentDomain.BaseDirectory;
        }

        public static string GetUserDataDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JvcAutoCalBettererPatch");
        }

        public static string GetUserConfigPath()
        {
            return Path.Combine(GetUserDataDir(), ConfigFileName);
        }

        public static string GetLegacyConfigPath(string baseDir = null)
        {
            return Path.Combine(baseDir ?? GetInstallDir(), ConfigFileName);
        }

        public static ArgyllConfig Load(string baseDir = null)
        {
            var userPath = GetUserConfigPath();
            var legacyPath = GetLegacyConfigPath(baseDir);

            string pathToRead = File.Exists(userPath) ? userPath : (File.Exists(legacyPath) ? legacyPath : null);
            if (pathToRead == null)
                return new ArgyllConfig { Enabled = true };

            try
            {
                var json = File.ReadAllText(pathToRead, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var cfg = ser.Deserialize<ArgyllConfig>(json);
                if (cfg == null)
                    return new ArgyllConfig { Enabled = true };
                // Older versions saved the then-default Display mode for everyone; move those to Projector once.
                if (cfg.SettingsVersion < 2 && string.Equals(cfg.MeasureMode, "e", StringComparison.OrdinalIgnoreCase))
                    cfg.MeasureMode = "p";
                if (cfg.SettingsVersion < 3 && ser.Deserialize<Dictionary<string, object>>(json).TryGetValue("WhiteTargetEnabled", out var white) &&
                    white is bool on && on)
                    cfg.ColorFix = true;
                var savedObserver = (cfg.Observer ?? "").Trim();
                cfg.Observer = NormalizeObserver(savedObserver);
                if (savedObserver.Length > 0 && !string.Equals(savedObserver, cfg.Observer, StringComparison.OrdinalIgnoreCase))
                    cfg.ReplacedObserver = savedObserver;
                return cfg;
            }
            catch
            {
                return new ArgyllConfig { Enabled = true };
            }
        }

        public void SaveUserConfig()
        {
            var dir = GetUserDataDir();
            Directory.CreateDirectory(dir);
            var path = GetUserConfigPath();
            SettingsVersion = CurrentSettingsVersion;
            var ser = new JavaScriptSerializer();
            File.WriteAllText(path, PrettyPrintJson(ser.Serialize(this)), Encoding.UTF8);
        }

        public string ResolveSpotreadPath(string baseDir = null)
        {
            var p = string.IsNullOrWhiteSpace(SpotreadPath) ? @"ArgyllCMS\spotread.exe" : SpotreadPath.Trim();
            if (Path.IsPathRooted(p))
                return p;
            return Path.GetFullPath(Path.Combine(baseDir ?? GetInstallDir(), p));
        }

        public string ResolveCorrectionPath(string baseDir = null)
        {
            if (string.IsNullOrWhiteSpace(CorrectionFile))
                return null;
            var p = CorrectionFile.Trim();
            if (Path.IsPathRooted(p))
                return p;
            return Path.GetFullPath(Path.Combine(baseDir ?? GetInstallDir(), p));
        }

        public string BuildSpotreadArgs(string baseDir = null) => BuildSpotreadArgs(baseDir, null);

        /// <summary>
        /// Options the picked meter can't take are left out: spectrometers get no correction or display type,
        /// Klein meters only .ccmx corrections. <paramref name="fallbacks"/> drops what spotread itself rejected.
        /// </summary>
        public string BuildSpotreadArgs(string baseDir, SpotreadFallbacks fallbacks)
        {
            var args = new List<string>();
            var kind = MeterKinds.Classify(MeterName);

            var mode = (MeasureMode ?? "p").Trim().ToLowerInvariant();
            if (mode == "e") args.Add("-e");
            else if (mode == "a") args.Add("-a");
            else args.Add(fallbacks != null && fallbacks.UseDisplayMode ? "-e" : "-p");

            if (PortIndex > 0)
                args.Add("-c " + PortIndex);

            var corr = EffectiveCorrection(baseDir, fallbacks, kind);

            bool useDisplayType = MeterKinds.UsesDisplayType(kind) && !(fallbacks != null && fallbacks.DropDisplayType);
            if (!string.IsNullOrEmpty(corr))
            {
                args.Add("-X \"" + corr + "\"");
            }
            else if (useDisplayType && !string.IsNullOrWhiteSpace(DisplayType))
            {
                args.Add("-y " + DisplayType.Trim());
            }

            if (ObserverInEffect(baseDir, fallbacks))
                args.Add("-Q " + SpotreadObserverName(Observer, fallbacks != null && fallbacks.OldObserverNames));

            if (HighRes)
                args.Add("-H");

            if (DisableAutoCal)
                args.Add("-N");

            if (NonAdaptive)
                args.Add("-Y A");

            var extra = StripObserverArg(ExtraArgs, out _);
            if (!string.IsNullOrWhiteSpace(extra))
                args.Add(extra.Trim());

            return string.Join(" ", args);
        }

        private string EffectiveCorrection(string baseDir, SpotreadFallbacks fallbacks, MeterKind kind)
        {
            var corr = ResolveCorrectionPath(baseDir);
            if (fallbacks != null && fallbacks.DropCorrection)
                return null;
            return MeterKinds.UsesCorrection(kind, corr) ? corr : null;
        }

        /// <summary>
        /// spotread only changes observer for spectral data: a spectrometer, or a colorimeter given a .ccss.
        /// A .ccmx is a fixed 1931 matrix. Without a correction a colorimeter isn't relied on to change observer.
        /// </summary>
        public static bool ObserverCanChange(MeterKind kind, string correctionPath)
        {
            if (kind == MeterKind.Spectrometer) return true;
            if (kind == MeterKind.Klein) return false;
            return !string.IsNullOrWhiteSpace(correctionPath) &&
                   correctionPath.Trim().EndsWith(".ccss", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when spotread is given the 2015 observer. BuildSpotreadArgs and the session's record of the observer
        /// in use both take it from here, so they can't disagree.
        /// </summary>
        public bool ObserverInEffect(string baseDir, SpotreadFallbacks fallbacks)
        {
            if (!Uses2015Observer || (fallbacks != null && fallbacks.ObserverUnavailable))
                return false;
            var kind = MeterKinds.Classify(MeterName);
            return ObserverCanChange(kind, EffectiveCorrection(baseDir, fallbacks, kind));
        }

        // One command-line token: runs of non-space characters, with "quoted parts" kept whole.
        private static readonly Regex TokenRegex = new Regex(@"(?:""[^""]*""?|[^\s""])+", RegexOptions.Compiled);

        /// <summary>
        /// Removes any -Q option ("-Q 2015_2", "-Q2015_2", "-Q \"my.cmf\"") from the extra arguments: the observer
        /// comes only from the Observer setting. Quoted values are
        /// left alone, and an option after a bare -Q is not taken as its value. <paramref name="removed"/> says whether
        /// there was one.
        /// </summary>
        public static string StripObserverArg(string extraArgs, out bool removed)
        {
            removed = false;
            if (string.IsNullOrWhiteSpace(extraArgs)) return extraArgs ?? "";
            var tokens = new List<string>();
            foreach (Match m in TokenRegex.Matches(extraArgs))
                tokens.Add(m.Value);
            var kept = new List<string>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (!t.StartsWith("-Q", StringComparison.Ordinal))
                {
                    kept.Add(t);
                    continue;
                }
                removed = true;
                if (t == "-Q" && i + 1 < tokens.Count && !tokens[i + 1].StartsWith("-", StringComparison.Ordinal))
                    i++; // its value
            }
            return removed ? string.Join(" ", kept) : extraArgs;
        }

        internal static string PrettyPrintJson(string json)
        {
            var sb = new StringBuilder();
            bool inQuotes = false;
            int indent = 0;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"')
                {
                    int backslashes = 0;
                    for (int b = i - 1; b >= 0 && json[b] == '\\'; b--)
                        backslashes++;
                    if ((backslashes % 2) == 0)
                        inQuotes = !inQuotes;
                }

                if (!inQuotes)
                {
                    if (ch == '{' || ch == '[')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        indent++;
                        sb.Append(' ', indent * 2);
                    }
                    else if (ch == '}' || ch == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(' ', indent * 2);
                        sb.Append(ch);
                    }
                    else if (ch == ',')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                    }
                    else if (ch == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(ch))
                    {
                        sb.Append(ch);
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }
    }
}
