using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ArgyllSensorBridge
{
    /// <summary>A meter correction (.ccss / .ccmx) the settings dialog can offer without browsing.</summary>
    public sealed class CorrectionEntry
    {
        public string DisplayName { get; }
        public string Path { get; }

        public CorrectionEntry(string displayName, string path)
        {
            DisplayName = displayName;
            Path = path;
        }
    }

    /// <summary>
    /// Keeps the corrections bundled in this DLL unpacked in %LocalAppData%\JvcAutoCalBettererPatch\Corrections
    /// and lists everything in that folder, so a .ccss/.ccmx the user drops there shows up as a preset too.
    /// </summary>
    public static class CorrectionLibrary
    {
        private const string ResourcePrefix = "Corrections/";
        private static readonly Regex DescriptorRegex = new Regex("^\\s*DESCRIPTOR\\s+\"(?<d>[^\"]+)\"", RegexOptions.Multiline);

        public static string GetFolder() => System.IO.Path.Combine(ArgyllConfig.GetUserDataDir(), "Corrections");

        public static IReadOnlyList<CorrectionEntry> GetPresets()
        {
            var dir = GetFolder();
            try { UnpackBundled(dir); } catch { /* still list whatever is already there */ }

            if (!Directory.Exists(dir))
                return new CorrectionEntry[0];

            return Directory.EnumerateFiles(dir)
                .Where(f => f.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase))
                .Select(f => new CorrectionEntry(ReadDisplayName(f), f))
                .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void UnpackBundled(string dir)
        {
            var asm = typeof(CorrectionLibrary).Assembly;
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
            {
                var target = System.IO.Path.Combine(dir, res.Substring(ResourcePrefix.Length));
                using (var s = asm.GetManifestResourceStream(res))
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    var bytes = ms.ToArray();
                    if (File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(bytes))
                        continue;
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(target, bytes);
                }
            }
        }

        private static string ReadDisplayName(string path)
        {
            try
            {
                // The DESCRIPTOR keyword sits in the header, well inside the first 4 KB.
                var head = new char[4096];
                int n;
                using (var r = new StreamReader(path, Encoding.ASCII))
                    n = r.ReadBlock(head, 0, head.Length);
                var m = DescriptorRegex.Match(new string(head, 0, n));
                if (m.Success)
                    return m.Groups["d"].Value.Trim();
            }
            catch { }
            return System.IO.Path.GetFileNameWithoutExtension(path);
        }
    }
}
