using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// Finds which names a spotread.exe takes for the CIE 2015 observers. ArgyllCMS 3.4 and later call them "2015_2" and
    /// "2015_10"; earlier versions call them "2012_2" and "2012_10" and treat the new names as .cmf file names, refusing
    /// to start. The two were renamed together, so the 2° name tells which set a spotread uses.
    /// </summary>
    internal static class SpotreadObserverNames
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, bool?> Cache = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);

        // spotread's usage text lists the observer names that version's parser accepts.
        private static readonly string[] UsageNames = { ArgyllConfig.Observer2015, ArgyllConfig.Observer2015OldName };

        /// <summary>
        /// Returns true when it could tell: <paramref name="oldNames"/> is false for the current names, true for the
        /// pre-3.4 ones, or null when this spotread accepts neither. Returns false when it couldn't tell (spotread
        /// missing or not runnable).
        /// </summary>
        /// <param name="running">Told about each spotread started to ask (and null once it is gone), so the caller can
        /// kill it if the user stops.</param>
        public static bool TryFind(string spotreadExe, out bool? oldNames, Action<string> log = null, Action<Process> running = null)
        {
            oldNames = null;
            string name = null;
            if (string.IsNullOrWhiteSpace(spotreadExe) || !File.Exists(spotreadExe))
                return false;

            string key;
            try { key = Path.GetFullPath(spotreadExe) + "|" + File.GetLastWriteTimeUtc(spotreadExe).Ticks; }
            catch { return false; }
            lock (Sync)
            {
                if (Cache.TryGetValue(key, out oldNames))
                    return true;
            }

            // Fast: the usage text is a plain string in the exe.
            bool known = false;
            try
            {
                var text = Encoding.ASCII.GetString(File.ReadAllBytes(spotreadExe));
                foreach (var candidate in UsageNames)
                {
                    if (text.IndexOf("1964_10, " + candidate + ",", StringComparison.Ordinal) >= 0)
                    {
                        name = candidate;
                        known = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("Could not read spotread.exe to find its observer names: " + ex.Message);
            }

            // Otherwise ask spotread itself: with a valid -Q, "-?" gets as far as "Usage requested"; with an unknown
            // name the -Q fails first and only the usage text is printed.
            if (!known)
            {
                bool allRan = true;
                foreach (var candidate in new[] { ArgyllConfig.Observer2015, ArgyllConfig.Observer2015OldName })
                {
                    var output = Run(spotreadExe, "-Q " + candidate + " -?", running);
                    if (output == null) { allRan = false; continue; }
                    if (output.IndexOf("Usage requested", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        name = candidate;
                        known = true;
                        break;
                    }
                    if (output.IndexOf("usage: spotread", StringComparison.OrdinalIgnoreCase) < 0)
                        allRan = false; // didn't get as far as the usage text: can't tell
                }
                if (!known && allRan)
                    known = true; // both names refused: name stays null
            }

            if (!known)
                return false;
            if (name != null)
                oldNames = name == ArgyllConfig.Observer2015OldName;
            lock (Sync)
                Cache[key] = oldNames;
            return true;
        }

        private static string Run(string exe, string args, Action<Process> running)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["ARGYLL_NOT_INTERACTIVE"] = "1";
                using (var p = Process.Start(psi))
                {
                    if (p == null) return null;
                    running?.Invoke(p);
                    try
                    {
                        var stdout = p.StandardOutput.ReadToEndAsync();
                        var stderr = p.StandardError.ReadToEndAsync();
                        // The usage text lists meters, which probes serial ports: allow as long as the meter scan does.
                        if (!p.WaitForExit(30000))
                        {
                            try { p.Kill(); } catch { }
                            return null;
                        }
                        return (stdout.Wait(2000) ? stdout.Result : "") + "\n" + (stderr.Wait(2000) ? stderr.Result : "");
                    }
                    finally
                    {
                        running?.Invoke(null);
                    }
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
