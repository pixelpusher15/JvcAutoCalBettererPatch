using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JvcAutoCalBettererPatch
{
    /// <summary>One AutoCal found on this PC: a folder holding a "Projector Calibration Software NN.exe".</summary>
    public sealed class AutoCalInstall
    {
        public string Dir { get; private set; }
        /// <summary>The supported build in this folder, or null for an AutoCal this patch doesn't support.</summary>
        public AutoCalTarget Target { get; private set; }
        /// <summary>"AutoCal 14 v1.2", from the exe name and its file version.</summary>
        public string Name { get; private set; }

        public bool IsSupported => Target != null;

        /// <summary>The text shown for this install in the folder list.</summary>
        public string Label => Name + (IsSupported ? "" : "  (not supported)") + "  —  " + Dir;

        // Shown in the combo box's edit field once picked, so the field always holds a folder path.
        public override string ToString() => Dir;

        private static readonly Regex ExePattern =
            new Regex(@"^Projector Calibration Software (\d+)\.exe$", RegexOptions.IgnoreCase);

        /// <summary>
        /// AutoCal installs in the usual JVCKENWOOD folders, supported builds first, newest first. JVC's
        /// installers don't record their folder in the registry, so the folders are looked for directly.
        /// </summary>
        public static List<AutoCalInstall> FindAll()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            }
            .Where(r => !string.IsNullOrEmpty(r))
            .Select(r => Path.Combine(r, "JVCKENWOOD"))
            .Distinct(StringComparer.OrdinalIgnoreCase);

            var found = new List<AutoCalInstall>();
            foreach (var root in roots)
            {
                string[] dirs;
                try { dirs = Directory.Exists(root) ? Directory.GetDirectories(root) : new string[0]; }
                catch { continue; }
                foreach (var dir in dirs)
                {
                    var install = Identify(dir);
                    if (install != null) found.Add(install);
                }
            }

            return found
                .OrderBy(i => i.IsSupported ? 0 : 1)
                .ThenByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>What AutoCal is in this folder, or null when there is none.</summary>
        public static AutoCalInstall Identify(string dir)
        {
            if (!AutoCalTarget.IsUsableDir(dir)) return null;

            var target = AutoCalTarget.Detect(dir);
            if (target != null)
                return new AutoCalInstall { Dir = dir, Target = target, Name = target.Name };

            string[] exes;
            try { exes = Directory.GetFiles(dir, "Projector Calibration Software *.exe"); }
            catch { return null; }
            foreach (var exe in exes.OrderByDescending(e => e, StringComparer.OrdinalIgnoreCase))
            {
                var m = ExePattern.Match(Path.GetFileName(exe));
                if (!m.Success) continue;
                var version = ShortVersion(AutoCalTarget.GetExeFileVersion(exe));
                var name = "AutoCal " + m.Groups[1].Value + (version != null ? " v" + version : "");
                return new AutoCalInstall { Dir = dir, Name = name };
            }
            return null;
        }

        /// <summary>"1.11.0.0" → "1.11", "2.0.0.0" → "2.0".</summary>
        private static string ShortVersion(string fileVersion)
        {
            if (string.IsNullOrEmpty(fileVersion)) return null;
            var parts = fileVersion.Split('.').ToList();
            while (parts.Count > 2 && parts[parts.Count - 1] == "0")
                parts.RemoveAt(parts.Count - 1);
            return string.Join(".", parts);
        }
    }
}
