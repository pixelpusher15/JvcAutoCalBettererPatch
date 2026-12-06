using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace ArgyllSensorBridge
{
    public sealed class ArgyllConfig
    {
        /// <summary>True = use ArgyllCMS (spotread.exe); False = pass through to JVC's native driver.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Relative to AutoCal directory (default ArgyllCMS\spotread.exe) or absolute path.</summary>
        public string SpotreadPath { get; set; } = @"ArgyllCMS\spotread.exe";

        /// <summary>"e" = Emissive/Display, "p" = Projector/Telephoto, "a" = Ambient</summary>
        public string MeasureMode { get; set; } = "e";

        /// <summary>Optional -y display type character ("", "l", "c")</summary>
        public string DisplayType { get; set; } = "";

        /// <summary>Optional path to .ccss or .ccmx meter correction file (-X)</summary>
        public string CorrectionFile { get; set; } = "";

        /// <summary>CIE Observer (-Q): "1931_2", "1964_10", "2015_2", "2015_10", "1955_2", "1978_2", "shaw"</summary>
        public string Observer { get; set; } = "1931_2";

        /// <summary>-H High-resolution 3.3nm spectral mode (i1Pro/ColorMunki)</summary>
        public bool HighRes { get; set; } = false;

        /// <summary>-N Disable automatic instrument calibration</summary>
        public bool DisableAutoCal { get; set; } = false;

        /// <summary>-Y A Disable adaptive integration time</summary>
        public bool NonAdaptive { get; set; } = false;

        /// <summary>Instrument port index (-c N). 0 = auto (first detected).</summary>
        public int PortIndex { get; set; } = 0;

        /// <summary>Optional extra raw CLI arguments appended to spotread</summary>
        public string ExtraArgs { get; set; } = "";

        /// <summary>Optional constant multiplier on X, Y, Z (default 1.0)</summary>
        public double YScale { get; set; } = 1.0;

        /// <summary>Measurement timeout in milliseconds (dark patches can take 10-25s)</summary>
        public int TimeoutMs { get; set; } = 30000;

        /// <summary>Write diagnostic logs to %LocalAppData%\JvcAutoCalBettererPatch\argyll_bridge.log</summary>
        public bool EnableLog { get; set; } = true;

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
                return cfg ?? new ArgyllConfig { Enabled = true };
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

        public string BuildSpotreadArgs(string baseDir = null)
        {
            var args = new List<string>();

            var mode = (MeasureMode ?? "e").Trim().ToLowerInvariant();
            if (mode == "p") args.Add("-p");
            else if (mode == "a") args.Add("-a");
            else args.Add("-e");

            if (PortIndex > 0)
                args.Add("-c " + PortIndex);

            var corr = ResolveCorrectionPath(baseDir);
            if (!string.IsNullOrEmpty(corr))
            {
                args.Add("-X \"" + corr + "\"");
            }
            else if (!string.IsNullOrWhiteSpace(DisplayType))
            {
                args.Add("-y " + DisplayType.Trim());
            }

            if (!string.IsNullOrWhiteSpace(Observer) &&
                !string.Equals(Observer.Trim(), "1931_2", StringComparison.OrdinalIgnoreCase))
            {
                var obs = Observer.Trim();
                args.Add(obs.Contains(" ") ? "-Q \"" + obs + "\"" : "-Q " + obs);
            }

            if (HighRes)
                args.Add("-H");

            if (DisableAutoCal)
                args.Add("-N");

            if (NonAdaptive)
                args.Add("-Y A");

            if (!string.IsNullOrWhiteSpace(ExtraArgs))
                args.Add(ExtraArgs.Trim());

            return string.Join(" ", args);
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
