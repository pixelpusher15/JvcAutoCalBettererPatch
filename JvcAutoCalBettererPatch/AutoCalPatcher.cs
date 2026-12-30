using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ArgyllSensorBridge;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace JvcAutoCalBettererPatch
{
    /// <summary>
    /// One exact AutoCal build the patcher supports. Every patch is written against that build's code,
    /// and the SHA-256 values refuse anything else.
    /// </summary>
    public sealed class AutoCalTarget
    {
        /// <summary>AutoCal 14 v2.0: NZ500, NZ700, NZ800 and NZ900.</summary>
        public static readonly AutoCalTarget V14 = new AutoCalTarget
        {
            Name = "AutoCal 14 v2.0",
            ExeName = "Projector Calibration Software 14.exe",
            DefaultInstallDir = @"C:\Program Files (x86)\JVCKENWOOD\Projector Calibration Software 14 v2.0",
            ExeFileVersion = "2.0.0.0",
            WindowModels = "NZ500 / NZ700",
            PristineExeSha256 = "5960209bbe2c4aebe8e5beb1ad3950052395babf7d9b42a13b7b91029b274f74",
            PristineSensorSha256 = "32979f446f964ebbee1acba37840dd6902bb4d921daa762ef2ca4a71ba145ab8",
        };

        /// <summary>
        /// AutoCal 13 v1.20: NZ7/NZ8/NZ9 (and NP5). It has no window option at all, so the patch adds
        /// AutoCal 14's. It runs on .NET 3.5, so ArgyllCMS also needs its .exe.config switched to .NET 4.
        /// </summary>
        public static readonly AutoCalTarget V13 = new AutoCalTarget
        {
            Name = "AutoCal 13 v1.20",
            ExeName = "Projector Calibration Software 13.exe",
            DefaultInstallDir = @"C:\Program Files (x86)\JVCKENWOOD\Projector Calibration Software 13 v1.20",
            ExeFileVersion = "1.2.0.0",
            WindowModels = "NZ7 / NZ8 / NZ9",
            PristineExeSha256 = "fae425d1a1dfbc9096e520be5577cec96b8987e602647bd5b72096fa22fee4ee",
            PristineSensorSha256 = "641ba6a2886446e4f1b01e2ef61b8b1970de25c45c26d077cc0a464426fe1d7c",
            PristineConfigSha256 = "83233e66d0f47f016ac44626c179f9006bdb15c22586ee737278a281a8e0a503",
            PristineConfigText = "<?xml version=\"1.0\"?>\r\n<configuration>\r\n" +
                "<startup><supportedRuntime version=\"v2.0.50727\"/></startup></configuration>\r\n",
            RunsOnNet35 = true,
        };

        public static IReadOnlyList<AutoCalTarget> All { get; } = new[] { V14, V13 };

        public string Name { get; private set; }
        public string ExeName { get; private set; }
        public string DefaultInstallDir { get; private set; }
        /// <summary>
        /// The exe's file version. Other AutoCal 14 releases (v1.11, v1.2) use the same exe name, so the name alone
        /// doesn't identify the build. Patching keeps the version resource, so a patched exe still matches.
        /// </summary>
        public string ExeFileVersion { get; private set; }
        /// <summary>The projectors that get the measurement-window option from this patch.</summary>
        public string WindowModels { get; private set; }
        public string PristineExeSha256 { get; private set; }
        public string PristineSensorSha256 { get; private set; }
        /// <summary>Only for targets whose .exe.config the patch may rewrite.</summary>
        public string PristineConfigSha256 { get; private set; }
        /// <summary>JVC's original .exe.config, byte for byte (ASCII, no BOM), so it can be put back without a backup.</summary>
        public string PristineConfigText { get; private set; }
        public bool RunsOnNet35 { get; private set; }

        public string ProcessName => Path.GetFileNameWithoutExtension(ExeName);
        public string ConfigName => ExeName + ".config";

        /// <summary>The supported AutoCal in this folder, or null.</summary>
        public static AutoCalTarget Detect(string dir)
        {
            if (!IsUsableDir(dir)) return null;
            return All.FirstOrDefault(t => GetExeFileVersion(Path.Combine(dir, t.ExeName)) == t.ExeFileVersion)
                // An exe with no readable version (missing, or damaged by a failed copy) next to this patcher's
                // pristine backup is still that build, so it can be repaired or restored from the backup.
                ?? All.FirstOrDefault(t =>
                    GetExeFileVersion(Path.Combine(dir, t.ExeName)) == null &&
                    GetExeFileVersion(Path.Combine(dir, t.ExeName + ".orig")) == t.ExeFileVersion);
        }

        /// <summary>The exe's file version (e.g. "1.11.0.0"), or null when it is missing or unreadable.</summary>
        public static string GetExeFileVersion(string exePath)
        {
            try
            {
                var v = File.Exists(exePath) ? FileVersionInfo.GetVersionInfo(exePath).FileVersion?.Trim() : null;
                return string.IsNullOrEmpty(v) ? null : v;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// True for an existing folder given as a valid path. Typed text can hold characters such as quotes
        /// (from Explorer's "Copy as path"), which Path.Combine rejects.
        /// </summary>
        public static bool IsUsableDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            try { return Directory.Exists(dir); }
            catch { return false; }
        }

        public override string ToString() => Name;
    }

    public sealed class PatchOptions
    {
        public string AutoCalDir { get; set; }
        /// <summary>The measurement-window patch: NZ500/NZ700/NZ800/NZ900 in AutoCal 14, NZ7/NZ8/NZ9 in AutoCal 13.</summary>
        public bool EnableScorpioWindows { get; set; } = true;
        /// <summary>AutoCal 14 only: show the window choice in every mode. AutoCal 13 always shows it.</summary>
        public bool UnlockWindowsAllModes { get; set; } = true;
        public bool EnableArgyllCms { get; set; } = true;
    }

    public sealed class PatchReport
    {
        public bool Success { get; set; }
        public List<string> Steps { get; } = new List<string>();
        public string Error { get; set; }
    }

    public static class AutoCalPatcher
    {
        public const string SensorDllName = "Sensor_Library.dll";
        public const string BridgeDllName = "ArgyllSensorBridge.dll";
        public const string WindowMaskDllName = "AutoCalWindowMask.dll";

        /// <summary>The newest supported AutoCal; the patcher looks here first.</summary>
        public static string DefaultInstallDir => AutoCalTarget.V14.DefaultInstallDir;

        /// <summary>The first default install folder that holds a supported AutoCal, or AutoCal 14's.</summary>
        public static string FindDefaultInstallDir()
        {
            foreach (var t in AutoCalTarget.All)
                if (IsValidAutoCalDir(t.DefaultInstallDir))
                    return t.DefaultInstallDir;
            return DefaultInstallDir;
        }

        public static bool HasBackups(string dir)
        {
            var target = AutoCalTarget.Detect(dir);
            if (target == null) return false;
            return File.Exists(Path.Combine(dir, target.ExeName + ".orig"))
                || File.Exists(Path.Combine(dir, SensorDllName + ".orig"))
                || (target.PristineConfigText != null && IsOurConfig(Path.Combine(dir, target.ConfigName)));
        }

        public static bool IsValidAutoCalDir(string dir)
        {
            return AutoCalTarget.Detect(dir) != null
                && File.Exists(Path.Combine(dir, SensorDllName));
        }

        /// <summary>Running AutoCal (13 or 14) or spotread, which would lock the files being patched.</summary>
        public static string CheckRunningProcesses()
        {
            var running = new List<string>();
            try
            {
                foreach (var t in AutoCalTarget.All)
                    if (Process.GetProcessesByName(t.ProcessName).Length > 0)
                        running.Add(t.ExeName);
                if (Process.GetProcessesByName("spotread").Length > 0)
                    running.Add("spotread.exe");
            }
            catch { }

            return running.Count > 0
                ? "Close " + string.Join(" and ", running) + " first"
                : null;
        }

        public static PatchReport RestoreOriginals(string dir)
        {
            var report = new PatchReport();
            try
            {
                var runningErr = CheckRunningProcesses();
                if (runningErr != null)
                    throw new InvalidOperationException(runningErr + ".");

                if (!Directory.Exists(dir))
                    throw new DirectoryNotFoundException("AutoCal directory not found: " + dir);

                var t = AutoCalTarget.Detect(dir)
                    ?? throw new InvalidOperationException("No supported AutoCal was found in this folder.");

                // Check every pair before copying anything, so a stale backup never half-restores.
                foreach (var (name, sha) in new[] { (t.ExeName, t.PristineExeSha256), (SensorDllName, t.PristineSensorSha256) })
                {
                    var target = Path.Combine(dir, name);
                    if (File.Exists(target + ".orig"))
                        CheckTargetAndBackup(target, target + ".orig", sha, name, t);
                }
                bool restoredAny = false;
                var names = new List<string> { t.ExeName, SensorDllName };
                foreach (var name in names)
                {
                    var target = Path.Combine(dir, name);
                    var backup = target + ".orig";
                    if (File.Exists(backup))
                    {
                        File.Copy(backup, target, overwrite: true);
                        report.Steps.Add($"Restored original {name} from backup.");
                        restoredAny = true;
                    }
                }

                // The .exe.config goes last: AutoCal's original exe runs on either .NET.
                if (t.PristineConfigText != null)
                {
                    var config = Path.Combine(dir, t.ConfigName);
                    if (PutBackOriginalConfig(config, t))
                    {
                        report.Steps.Add($"Restored original {t.ConfigName}.");
                        restoredAny = true;
                    }
                    RemoveOldConfigBackup(config, t, report);
                }

                if (!restoredAny)
                    throw new InvalidOperationException("No .orig backup files were found in this directory.");

                report.Success = true;
            }
            catch (Exception ex)
            {
                report.Success = false;
                report.Error = ex.Message;
            }
            return report;
        }

        public static PatchReport Apply(PatchOptions options)
        {
            var report = new PatchReport();
            string exeTmp = null;
            string sensorTmp = null;

            try
            {
                var runningErr = CheckRunningProcesses();
                if (runningErr != null)
                    throw new InvalidOperationException(runningErr + ".");

                var t = AutoCalTarget.Detect(options.AutoCalDir);
                if (t == null || !IsValidAutoCalDir(options.AutoCalDir))
                    throw new InvalidOperationException(
                        "Selected folder does not contain a supported AutoCal (" +
                        string.Join(" or ", AutoCalTarget.All.Select(x => x.Name)) + ").");

                var exePath = Path.Combine(options.AutoCalDir, t.ExeName);
                var sensorPath = Path.Combine(options.AutoCalDir, SensorDllName);
                var exeOrig = exePath + ".orig";
                var sensorOrig = sensorPath + ".orig";
                var configPath = Path.Combine(options.AutoCalDir, t.ConfigName);
                bool managesConfig = t.PristineConfigText != null;

                // 1. Check the exact supported files BEFORE creating .orig, so .orig is never an already-patched
                //    file and an old .orig never overwrites a newer AutoCal.
                CheckTargetAndBackup(exePath, exeOrig, t.PristineExeSha256, t.ExeName, t);
                CheckTargetAndBackup(sensorPath, sensorOrig, t.PristineSensorSha256, SensorDllName, t);
                if (managesConfig && options.EnableArgyllCms)
                    CheckConfigCanBeSwitched(configPath, t);

                // 2. Ensure pristine backups exist (never overwrite existing .orig). JVC's .exe.config needs
                //    none: its exact text is known (PristineConfigText).
                BackUpOnce(exePath, exeOrig, t.ExeName, report);
                BackUpOnce(sensorPath, sensorOrig, SensorDllName, report);

                // 3. Stage ArgyllSensorBridge.dll and AutoCalWindowMask.dll (needed for metadata import when patching)
                string bridgeSrc = typeof(ArgyllBridge).Assembly.Location;
                string bridgeDst = Path.Combine(options.AutoCalDir, BridgeDllName);
                string maskSrc = typeof(AutoCalWindowMask.TestPatternWindow).Assembly.Location;
                string maskDst = Path.Combine(options.AutoCalDir, WindowMaskDllName);
                bool needsMaskDll = t == AutoCalTarget.V13 && options.EnableScorpioWindows;

                // 4. Patch both modules to temporary files FIRST so any failure leaves target files untouched
                exeTmp = exePath + ".patch.tmp";
                sensorTmp = sensorPath + ".patch.tmp";

                if (options.EnableScorpioWindows || options.EnableArgyllCms)
                {
                    if (t == AutoCalTarget.V13)
                        PatchExeV13(exeOrig, exeTmp, bridgeSrc, maskSrc, options, report);
                    else
                        PatchExe(exeOrig, exeTmp, bridgeSrc, options, report);
                }
                else
                {
                    File.Copy(exeOrig, exeTmp, overwrite: true);
                    report.Steps.Add("No exe patches selected; staging pristine " + t.ExeName);
                }

                if (options.EnableArgyllCms)
                {
                    PatchSensorLibrary(sensorOrig, sensorTmp, bridgeSrc, report);
                }
                else
                {
                    File.Copy(sensorOrig, sensorTmp, overwrite: true);
                    report.Steps.Add("ArgyllCMS disabled; staging pristine " + SensorDllName);
                }

                // 5. Commit all staged files. Each step leaves AutoCal runnable if a later one fails:
                //    - switching to .NET 4 goes first, because JVC's exe runs fine on .NET 4 but a bridge-patched
                //      exe cannot start its meter screen on .NET 3.5;
                //    - switching back to .NET 3.5 goes last, after the exe no longer needs the bridge;
                //    - JVC's own files go back before the DLLs are replaced: an exe patched by an earlier version calls
                //      things in its DLL that this one no longer has.
                if (managesConfig && options.EnableArgyllCms)
                {
                    WriteConfig(configPath, Net4Config);
                    report.Steps.Add("Set " + t.ConfigName + " to start AutoCal 13 on .NET 4, which the ArgyllCMS bridge needs.");
                }

                PutBackPristine(exeOrig, exePath, t.PristineExeSha256);
                PutBackPristine(sensorOrig, sensorPath, t.PristineSensorSha256);
                if (options.EnableArgyllCms)
                    InstallDll(bridgeSrc, bridgeDst, BridgeDllName, report);
                if (needsMaskDll)
                    InstallDll(maskSrc, maskDst, WindowMaskDllName, report);

                File.Copy(exeTmp, exePath, overwrite: true);
                File.Copy(sensorTmp, sensorPath, overwrite: true);

                if (managesConfig && !options.EnableArgyllCms && PutBackOriginalConfig(configPath, t))
                    report.Steps.Add("Put back JVC's original " + t.ConfigName + " (.NET 3.5).");
                if (managesConfig)
                    RemoveOldConfigBackup(configPath, t, report);

                report.Success = true;
            }
            catch (Exception ex)
            {
                report.Success = false;
                report.Error = ex.Message;
            }
            finally
            {
                if (exeTmp != null) { try { File.Delete(exeTmp); } catch { } }
                if (sensorTmp != null) { try { File.Delete(sensorTmp); } catch { } }
            }
            return report;
        }

        /// <summary>
        /// AutoCal 13 is built for .NET 3.5 (CLR 2), which cannot load the .NET 4 ArgyllCMS bridge. With this
        /// config it starts on .NET 4 instead, which runs .NET 3.5 programs; v2.0 stays listed as a fallback.
        /// </summary>
        internal const string Net4Config =
            "<?xml version=\"1.0\"?>\r\n" +
            "<configuration>\r\n" +
            "<startup useLegacyV2RuntimeActivationPolicy=\"true\">" +
            "<supportedRuntime version=\"v4.0\" sku=\".NETFramework,Version=v4.6.2\"/>" +
            "<supportedRuntime version=\"v2.0.50727\"/>" +
            "</startup></configuration>\r\n";

        private static void BackUpOnce(string path, string backup, string name, PatchReport report)
        {
            if (!File.Exists(backup))
            {
                File.Copy(path, backup, overwrite: false);
                report.Steps.Add("Created backup: " + name + ".orig");
            }
            else
            {
                report.Steps.Add("Using existing pristine backup: " + name + ".orig");
            }
        }

        private static void PutBackPristine(string backup, string path, string sha256)
        {
            if (!File.Exists(path) || !HasSha256(path, sha256))
                File.Copy(backup, path, overwrite: true);
        }

        private static void InstallDll(string src, string dst, string name, PatchReport report)
        {
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                return;
            File.Copy(src, dst, overwrite: true);
            report.Steps.Add("Installed " + name);
        }

        /// <summary>
        /// Refuses to go on unless the backup (if any) is the exact official file, and the installed
        /// file is either that same file or our own patch of it. Our patches keep the module MVID, so a
        /// matching MVID means "built from this exact JVC build"; a reinstalled or updated AutoCal has a
        /// different one, and we must not overwrite it with the old backup.
        /// </summary>
        private static void CheckTargetAndBackup(string target, string backup, string expectedSha256, string name, AutoCalTarget t)
        {
            if (File.Exists(backup))
            {
                if (!HasSha256(backup, expectedSha256))
                    throw new InvalidOperationException(
                        name + ".orig is not the official " + t.Name + " file this patch was built for. " +
                        "Reinstall " + t.Name + ", delete the .orig files, and patch again.");

                if (!File.Exists(target) || HasSha256(target, expectedSha256))
                    return;

                // A file that isn't a readable .NET module at all (truncated by a failed copy, say) is damaged, not
                // a newer AutoCal: replacing it from the pristine backup is exactly what the backup is for.
                var targetMvid = ReadMvid(target);
                if (targetMvid != null && targetMvid != ReadMvid(backup))
                    throw new InvalidOperationException(
                        name + " has changed since it was backed up (was AutoCal updated or reinstalled?). " +
                        "Nothing was changed: the old backup will not be copied over it. " +
                        "This patch supports only " + string.Join(" and ", AutoCalTarget.All.Select(x => x.Name)) + ".");
                return;
            }

            if (!HasSha256(target, expectedSha256))
                throw new InvalidOperationException(
                    name + " is not the official, unmodified " + t.Name + " file, and there is no .orig backup. " +
                    "This patch supports only that exact version: reinstall " + t.Name + " first.");
        }

        /// <summary>
        /// Before switching AutoCal 13 to .NET 4: the installed .exe.config must be JVC's original, the one this
        /// patcher writes, or missing. Anything else was edited by hand and is not overwritten.
        /// </summary>
        private static void CheckConfigCanBeSwitched(string path, AutoCalTarget t)
        {
            if (!File.Exists(path) || HasSha256(path, t.PristineConfigSha256) || IsOurConfig(path) || IsDamagedConfig(path))
                return;
            throw new InvalidOperationException(
                t.ConfigName + " has been changed by something other than this patcher, so it was not replaced. " +
                "Nothing was changed. Put back JVC's original " + t.ConfigName + " (or reinstall " + t.Name +
                "), or untick ArgyllCMS, which doesn't need it.");
        }

        private static bool IsOurConfig(string path)
        {
            // Any failure to read (locked, no permission) means "not known to be ours"; this runs from the
            // window's status refresh, where an exception would crash the patcher.
            try { return File.Exists(path) && File.ReadAllText(path) == Net4Config; }
            catch { return false; }
        }

        /// <summary>
        /// Not readable as XML: cut off or emptied, by a power cut while it was written, say. AutoCal can't start with one
        /// like that, so nobody edited it to be so.
        /// </summary>
        private static bool IsDamagedConfig(string path)
        {
            try
            {
                using (var reader = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore }))
                    while (reader.Read()) { }
                return false;
            }
            catch (System.Xml.XmlException) { return true; }
            catch { return false; } // Locked or no permission says nothing about what is in it.
        }

        /// <summary>
        /// The first AutoCal 13 build of this patcher backed the .exe.config up as .orig; the original text is now
        /// built in, so a .orig that is JVC's exact file is no longer needed. Anything else is left alone.
        /// </summary>
        private static void RemoveOldConfigBackup(string configPath, AutoCalTarget t, PatchReport report)
        {
            var old = configPath + ".orig";
            try
            {
                if (File.Exists(old) && HasSha256(old, t.PristineConfigSha256))
                {
                    File.Delete(old);
                    report.Steps.Add("Removed " + t.ConfigName + ".orig from an earlier version of this patcher (no longer needed).");
                }
            }
            catch
            {
                // Harmless if it stays.
            }
        }

        /// <summary>
        /// Puts JVC's .exe.config back when it is this patcher's .NET 4 one, damaged or missing. A hand-edited config
        /// is left alone. Returns true when it wrote the file.
        /// </summary>
        private static bool PutBackOriginalConfig(string path, AutoCalTarget t)
        {
            if (File.Exists(path) && !IsOurConfig(path) && !IsDamagedConfig(path))
                return false;
            WriteConfig(path, t.PristineConfigText);
            return true;
        }

        private static void WriteConfig(string path, string text)
        {
            if (File.Exists(path))
            {
                var attrs = File.GetAttributes(path);
                if ((attrs & System.IO.FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attrs & ~System.IO.FileAttributes.ReadOnly);
            }
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static bool HasSha256(string path, string expected)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                var actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static Guid? ReadMvid(string path)
        {
            try
            {
                using (var mod = ModuleDefMD.Load(File.ReadAllBytes(path)))
                    return mod.Mvid;
            }
            catch
            {
                return null;
            }
        }

        private static void PatchExe(string sourceOrigPath, string destTempPath, string bridgeDllPath, PatchOptions options, PatchReport report)
        {
            var resolver = new AssemblyResolver();
            resolver.PreSearchPaths.Add(Path.GetDirectoryName(sourceOrigPath));
            var modCtx = new ModuleContext(resolver);
            resolver.DefaultModuleContext = modCtx;

            var bytes = File.ReadAllBytes(sourceOrigPath);
            using (var mod = ModuleDefMD.Load(bytes, modCtx))
            {
                var appControl = FindType(mod, "AppCtrl.AppControl");
                var program = FindType(mod, "AppCtrl.Program");
                var mainCtrlField = FindField(program, "mainCtrl");

                if (options.EnableScorpioWindows)
                {
                    var setItem = FindType(mod, "AppCtrl.SetItem");
                    var doCalib = FindType(mod, "AppCtrl.doCalib");

                    var calmanTypeField = FindField(appControl, "color_calman_type");
                    var setMaskMethod = FindMethod(appControl, "setTestPatternMask");
                    var clrMaskMethod = FindMethod(appControl, "clrTestPatternMask");

                    int c1 = ClearScorpioFlags(setMaskMethod);
                    if (c1 < 2) throw new InvalidOperationException($"Expected 2 Scorpio flag checks in setTestPatternMask, found {c1}.");
                    report.Steps.Add("Patched AppControl.setTestPatternMask (unlocked NZ500/NZ700).");

                    int c2 = ClearScorpioFlags(clrMaskMethod);
                    if (c2 < 2) throw new InvalidOperationException($"Expected 2 Scorpio flag checks in clrTestPatternMask, found {c2}.");
                    report.Steps.Add("Patched AppControl.clrTestPatternMask (unlocked NZ500/NZ700).");

                    var setItemLoad = FindMethod(setItem, "SetItem_Load");
                    int c3 = ClearScorpioFlags(setItemLoad);
                    if (c3 < 2) throw new InvalidOperationException($"Expected 2 Scorpio flag checks in SetItem.SetItem_Load, found {c3}.");
                    report.Steps.Add("Patched SetItem.SetItem_Load (unlocked window-size selector for NZ500/NZ700).");

                    if (options.UnlockWindowsAllModes)
                    {
                        UnlockAllModesInSetItemLoad(setItemLoad);
                        report.Steps.Add("Patched SetItem.SetItem_Load (enabled 10%-100% selector in Gamma, Color, and Log modes on NZ500/NZ700/NZ800/NZ900, defaulting to 10%).");
                    }

                    var doCalibScorpio = FindMethod(doCalib, "DoCalib_SCORPIO");
                    PatchDoCalibScorpio(doCalibScorpio, mainCtrlField, calmanTypeField, setMaskMethod, clrMaskMethod, report);
                }

                PatchClosing(mod, report);

                if (options.EnableArgyllCms)
                {
                    var selectItem = FindType(mod, "AppCtrl.SelectItem");
                    AttachArgyllButtonToSelectItem(selectItem, mod, bridgeDllPath, report);
                    PatchObserverColourTemp(mod, bridgeDllPath, report);
                    PatchResultFix(mod, bridgeDllPath, report);
                }

                mod.Write(destTempPath);
            }
        }

        /// <summary>
        /// AutoCal 13 v1.20. It has no measurement-window code, so this adds calls into AutoCalWindowMask.dll
        /// at the places AutoCal 14 v2.0 calls its own setTestPatternMask/clrTestPatternMask: the meter
        /// placement screen (SetItem) and the four measurement loops of DoCalib_LEO3_LD, the routine
        /// AutoCal 13 runs for the NZ7/NZ8/NZ9.
        /// </summary>
        private static void PatchExeV13(string sourceOrigPath, string destTempPath, string bridgeDllPath,
            string maskDllPath, PatchOptions options, PatchReport report)
        {
            var resolver = new AssemblyResolver();
            resolver.PreSearchPaths.Add(Path.GetDirectoryName(sourceOrigPath));
            var modCtx = new ModuleContext(resolver);
            resolver.DefaultModuleContext = modCtx;

            var bytes = File.ReadAllBytes(sourceOrigPath);
            using (var mod = ModuleDefMD.Load(bytes, modCtx))
            {
                PatchClosing(mod, report);

                if (options.EnableScorpioWindows)
                {
                    using (var maskMod = ModuleDefMD.Load(File.ReadAllBytes(maskDllPath)))
                    {
                        var window = FindType(maskMod, "AutoCalWindowMask.TestPatternWindow");
                        var mOnLoad = mod.Import(FindMethod(window, "OnSetItemLoad"));
                        var mApply = mod.Import(FindMethod(window, "Apply"));
                        var mClear = mod.Import(FindMethod(window, "Clear"));

                        var setItem = FindType(mod, "AppCtrl.SetItem");
                        var doCalib = FindType(mod, "AppCtrl.doCalib");

                        // SetItem_Load: show the size choice and the window once AutoCal has put up its pattern,
                        // before the meter-reading thread starts (AutoCal 14 does it at the same point).
                        var load = FindMethod(setItem, "SetItem_Load");
                        load.Body.SimplifyBranches();
                        var ldftn = load.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldftn &&
                            i.Operand is IMethod m && m.Name == "getMeasuredVal").ToList();
                        if (ldftn.Count != 1)
                            throw new InvalidOperationException($"Expected 1 sensor thread start in SetItem.SetItem_Load, found {ldftn.Count}.");
                        int ldftnIdx = load.Body.Instructions.IndexOf(ldftn[0]);
                        var threadStart = load.Body.Instructions[ldftnIdx - 2];
                        if (threadStart.OpCode != OpCodes.Ldarg_0 || load.Body.Instructions[ldftnIdx - 1].OpCode != OpCodes.Ldarg_0)
                            throw new InvalidOperationException("SetItem.SetItem_Load does not start its sensor thread the expected way.");
                        InsertBefore(load.Body, threadStart, new[]
                        {
                            Instruction.Create(OpCodes.Ldarg_0),
                            Instruction.Create(OpCodes.Call, mOnLoad)
                        }, redirectBranches: true);
                        load.Body.OptimizeBranches();
                        report.Steps.Add("Patched SetItem.SetItem_Load (added the 100% / 25% / 10% window choice for NZ7/NZ8/NZ9, defaulting to 10%).");

                        PrependCall(FindMethod(setItem, "SetItem_FormClosing"), mClear);
                        report.Steps.Add("Patched SetItem.SetItem_FormClosing (back to a full-screen pattern).");

                        PatchDoCalibLeo3Ld(FindMethod(doCalib, "DoCalib_LEO3_LD"), mApply, mClear, report);

                        // Only after AutoCal has aborted the calibration thread: until then that one may be sending too, and
                        // two threads take each other's answers.
                        var calibClosing = FindMethod(doCalib, "doCalib_FormClosing");
                        AppendCallBeforeReturns(calibClosing, mClear);
                        report.Steps.Add("Patched doCalib.doCalib_FormClosing (back to a full-screen pattern if calibration is stopped).");
                    }
                }

                if (options.EnableArgyllCms)
                {
                    var selectItem = FindType(mod, "AppCtrl.SelectItem");
                    AttachArgyllButtonToSelectItem(selectItem, mod, bridgeDllPath, report);
                    PatchObserverColourTemp(mod, bridgeDllPath, report);
                    PatchResultFix(mod, bridgeDllPath, report);
                }

                mod.Write(destTempPath);
            }
        }

        /// <summary>
        /// Closing the calibration window (Alt+F4, or Windows shutting down) ends the calibration the way AutoCal's own Stop
        /// does: it waits while a color matrix or gamma table is being written. AutoCal doesn't wait here, and AutoCal 14
        /// even sends the command for a full-screen pattern first, while the calibration may be in the middle of storing a
        /// matrix. That now comes last, once the calibration has ended and its last answer is in.
        /// </summary>
        private static void PatchClosing(ModuleDefMD mod, PatchReport report)
        {
            var doCalib = FindType(mod, "AppCtrl.doCalib");
            var appControl = FindType(mod, "AppCtrl.AppControl");
            var method = FindMethod(doCalib, "doCalib_FormClosing");
            var body = method.Body;
            var sync = FindField(doCalib, "syncObject");
            var thread = FindField(doCalib, "calibThread");
            if (body.HasExceptionHandlers)
                throw new InvalidOperationException("doCalib.doCalib_FormClosing has exception handlers; expected none.");
            body.SimplifyBranches();
            var code = body.Instructions;

            // Program.mainCtrl.clrTestPatternMask(), AutoCal 14 only.
            Instruction[] fullScreen = null;
            var clears = FindCallIndices(code, "clrTestPatternMask");
            if (clears.Count > 1 || clears.Count == 1 && !(clears[0] == 2 && code[0].OpCode == OpCodes.Nop && code[1].OpCode == OpCodes.Ldsfld))
                throw new InvalidOperationException("doCalib.doCalib_FormClosing doesn't start the expected way.");
            if (clears.Count == 1)
            {
                fullScreen = new[] { code[1], code[2] };
                code.RemoveAt(2);
                code.RemoveAt(1);
            }

            var aborts = Enumerable.Range(2, Math.Max(0, code.Count - 2)).Where(i =>
                code[i].Operand is IMethod called && called.Name == "Abort" && code[i - 2].OpCode == OpCodes.Ldarg_0 &&
                code[i - 1].OpCode == OpCodes.Ldfld && code[i - 1].Operand is IField f && f.Name == "calibThread").ToList();
            if (aborts.Count != 1)
                throw new InvalidOperationException($"Expected 1 stop of the calibration thread in doCalib.doCalib_FormClosing, found {aborts.Count}.");
            var first = code[aborts[0] - 2];
            var abort = code[aborts[0]];
            var next = code[aborts[0] + 1];

            var types = mod.CorLibTypes;
            var monitor = types.GetTypeRef("System.Threading", "Monitor");
            var threads = types.GetTypeRef("System.Threading", "Thread");
            var enter = new MemberRefUser(mod, "Enter", MethodSig.CreateStatic(types.Void, types.Object), monitor);
            var exit = new MemberRefUser(mod, "Exit", MethodSig.CreateStatic(types.Void, types.Object), monitor);
            var alive = new MemberRefUser(mod, "get_IsAlive", MethodSig.CreateInstance(types.Boolean), threads);
            var join = new MemberRefUser(mod, "Join", MethodSig.CreateInstance(types.Boolean, types.Int32), threads);

            // lock (syncObject) { calibThread.Abort(); }  if (calibThread.IsAlive) calibThread.Join(3000);
            InsertBefore(body, first, new[]
            {
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, sync),
                Instruction.Create(OpCodes.Call, enter)
            }, redirectBranches: true);
            var afterLock = Instruction.Create(OpCodes.Ldarg_0);
            var release = Instruction.Create(OpCodes.Ldarg_0);
            InsertBefore(body, next, new[]
            {
                Instruction.Create(OpCodes.Leave, afterLock),
                release,
                Instruction.Create(OpCodes.Ldfld, sync),
                Instruction.Create(OpCodes.Call, exit),
                Instruction.Create(OpCodes.Endfinally),
                afterLock,
                Instruction.Create(OpCodes.Ldfld, thread),
                Instruction.Create(OpCodes.Callvirt, alive),
                Instruction.Create(OpCodes.Brfalse, next),
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, thread),
                Instruction.Create(OpCodes.Ldc_I4, 3000),
                Instruction.Create(OpCodes.Callvirt, join),
                Instruction.Create(OpCodes.Pop)
            }, redirectBranches: false);
            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
            {
                TryStart = first,
                TryEnd = release,
                HandlerStart = release,
                HandlerEnd = afterLock
            });

            if (fullScreen != null)
            {
                var wait = AddWaitForReply(mod, appControl);
                foreach (var ret in code.Where(i => i.OpCode == OpCodes.Ret).ToList())
                    InsertBefore(body, ret, new[]
                    {
                        Instruction.Create(OpCodes.Call, wait),
                        Instruction.Create(fullScreen[0].OpCode, (IField)fullScreen[0].Operand),
                        Instruction.Create(fullScreen[1].OpCode, (IMethod)fullScreen[1].Operand)
                    }, redirectBranches: true);
            }
            body.MaxStack = Math.Max(body.MaxStack, (ushort)8);
            body.OptimizeBranches();
            report.Steps.Add("Patched doCalib.doCalib_FormClosing (closing the window waits like Stop does).");
        }

        /// <summary>
        /// Adds AppControl.waitForReply: the calibration may have ended between a command and its answer, and a command sent
        /// before that answer is in can be lost. for (int i = 0; i &lt; 100 &amp;&amp; rcv_flag; i++) Thread.Sleep(20);
        /// </summary>
        private static MethodDef AddWaitForReply(ModuleDefMD mod, TypeDef appControl)
        {
            var flag = FindField(appControl, "rcv_flag");
            if (!flag.IsStatic) throw new InvalidOperationException("AppControl.rcv_flag isn't static.");
            var types = mod.CorLibTypes;
            var sleep = new MemberRefUser(mod, "Sleep", MethodSig.CreateStatic(types.Void, types.Int32), types.GetTypeRef("System.Threading", "Thread"));
            var method = new MethodDefUser("waitForReply", MethodSig.CreateStatic(types.Void),
                MethodImplAttributes.IL | MethodImplAttributes.Managed,
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
            var body = method.Body = new CilBody { InitLocals = true, MaxStack = 8 };
            var count = body.Variables.Add(new Local(types.Int32));
            var done = Instruction.Create(OpCodes.Ret);
            var test = Instruction.Create(OpCodes.Ldloc, count);
            foreach (var i in new[]
            {
                test,
                Instruction.Create(OpCodes.Ldc_I4, 100),
                Instruction.Create(OpCodes.Bge, done),
                Instruction.Create(OpCodes.Ldsfld, flag),
                Instruction.Create(OpCodes.Brfalse, done),
                Instruction.Create(OpCodes.Ldc_I4, 20),
                Instruction.Create(OpCodes.Call, sleep),
                Instruction.Create(OpCodes.Ldloc, count),
                Instruction.Create(OpCodes.Ldc_I4_1),
                Instruction.Create(OpCodes.Add),
                Instruction.Create(OpCodes.Stloc, count),
                Instruction.Create(OpCodes.Br, test),
                done
            }) body.Instructions.Add(i);
            appControl.Methods.Add(method);
            return method;
        }

        /// <summary>
        /// With a CIE 2015 observer the ArgyllCMS readings reach AutoCal unconverted, so AutoCal's 1931 Robertson table
        /// would give the result screen a wrong colour temperature. AppControl.calcColotTemp (the same in AutoCal 13 v1.20
        /// and 14 v2.0) reads that table (uvt) through ArgyllSensorBridge.ObserverColourTemp.RobertsonForDisplay, which
        /// returns the table for the observer in use, or AutoCal's own with CIE 1931.
        /// </summary>
        private static void PatchObserverColourTemp(ModuleDefMD mod, string bridgeDllPath, PatchReport report)
        {
            using (var bridgeMod = ModuleDefMD.Load(File.ReadAllBytes(bridgeDllPath)))
            {
                var hook = FindType(bridgeMod, "ArgyllSensorBridge.ObserverColourTemp");
                var mRobertson = mod.Import(FindMethod(hook, "RobertsonForDisplay"));
                var appControl = FindType(mod, "AppCtrl.AppControl");
                int loads = WrapFieldLoads(FindMethod(appControl, "calcColotTemp"), mRobertson, "uvt");
                if (loads == 0)
                    throw new InvalidOperationException("Expected the Robertson table in AppControl.calcColotTemp.");
                report.Steps.Add($"Patched AppControl.calcColotTemp ({loads} Robertson table reads follow the ArgyllCMS observer).");
            }
        }

        /// <summary>
        /// Runs ArgyllSensorBridge.ResultFix (color and grey corrections) at the end of the laser models' calibration, once
        /// AutoCal has put the picture back and before it logs the finish time: DoCalib_SCORPIO for the NZ500/NZ700 (AutoCal
        /// 14), DoCalib_LEO3_LD for the NZ800/NZ900 (AutoCal 14) and the NZ7/NZ8/NZ9 (AutoCal 13). It is also told which
        /// readings are the gamma stage's, and of which channel and step, and which are the color stage's. Every place that
        /// aborts the calibration thread first lets the step put the projector back.
        /// </summary>
        private static void PatchResultFix(ModuleDefMD mod, string bridgeDllPath, PatchReport report)
        {
            using (var bridgeMod = ModuleDefMD.Load(File.ReadAllBytes(bridgeDllPath)))
            {
                var hook = FindType(bridgeMod, "ArgyllSensorBridge.ResultFix");
                IMethod Hook(string name, int args)
                {
                    var m = hook.Methods.FirstOrDefault(x => x.Name == name && x.Parameters.Count == args && x.IsStatic && x.IsPublic);
                    if (m == null) throw new InvalidOperationException($"ArgyllSensorBridge.ResultFix.{name} ({args} arguments) not found.");
                    return mod.Import(m);
                }

                var doCalib = FindType(mod, "AppCtrl.doCalib");
                // AutoCal 14 has both, AutoCal 13 only the second.
                var routines = doCalib.Methods.Where(m => m.Name == "DoCalib_SCORPIO" || m.Name == "DoCalib_LEO3_LD").ToList();
                if (routines.Count == 0) throw new InvalidOperationException("Could not find the calibration of the laser models.");
                foreach (var routine in routines)
                    PatchCalibrationEnd(routine, Hook("OnCalibrationStart", 1), Hook("OnColorsBackedUp", 0), Hook("OnColorPattern", 0),
                        Hook("OnFinishing", 1), report);

                var log = FindMethod(FindType(mod, "AppCtrl.AppControl"), "logCalib_leo3");
                log.Body.SimplifyBranches();
                log.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Call, Hook("OnOtherPattern", 0)));
                log.Body.OptimizeBranches();
                var gamma = FindMethod(FindType(mod, "AppCtrl.AppControl"), "gammaCalib_leo3");
                gamma.Body.SimplifyBranches();
                gamma.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Call, Hook("OnGammaPattern", 2)));
                gamma.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldarg_2));
                gamma.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldarg_1));
                gamma.Body.OptimizeBranches();
                report.Steps.Add("Patched AppControl.gammaCalib_leo3 and logCalib_leo3 (corrections: gamma readings).");

                int aborts = 0;
                foreach (var method in doCalib.Methods.Where(m => m.HasBody))
                {
                    var code = method.Body.Instructions;
                    var calls = Enumerable.Range(1, Math.Max(0, code.Count - 1)).Where(i =>
                        code[i].Operand is IMethod called && called.Name == "Abort" &&
                        code[i - 1].OpCode == OpCodes.Ldfld && code[i - 1].Operand is IField f && f.Name == "calibThread")
                        .Select(i => code[i]).ToList();
                    if (calls.Count == 0) continue;
                    method.Body.SimplifyBranches();
                    // Stack-neutral: a static void() call between loading the thread and aborting it.
                    foreach (var call in calls)
                        InsertBefore(method.Body, call, new[] { Instruction.Create(OpCodes.Call, Hook("BeforeAbort", 0)) }, redirectBranches: false);
                    method.Body.OptimizeBranches();
                    aborts += calls.Count;
                }
                if (aborts == 0)
                    throw new InvalidOperationException("Could not locate where doCalib stops the calibration thread.");
                report.Steps.Add($"Patched doCalib (corrections: put the projector back before stopping, {aborts} places).");

                // Closing the window or Windows: before AutoCal sends the projector anything itself.
                var closing = FindMethod(doCalib, "doCalib_FormClosing");
                closing.Body.SimplifyBranches();
                closing.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Call, Hook("BeforeClosing", 0)));
                closing.Body.OptimizeBranches();
                report.Steps.Add("Patched doCalib.doCalib_FormClosing (corrections: stop them first).");

                PatchLeaving(mod, Hook("OnLeaving", 0), Hook("OnRestoring", 0), report);

                var reflect = FindMethod(FindType(mod, "AppCtrl.resultCalib"), "saveColor_RtA_LD");
                reflect.Body.SimplifyBranches();
                var stores = FindCallIndices(reflect.Body.Instructions, "writeM2ToSPIROM_RtA");
                if (stores.Count != 1)
                    throw new InvalidOperationException($"Expected 1 writeM2ToSPIROM_RtA call in saveColor_RtA_LD, found {stores.Count}.");
                // Stack-neutral: a static void() call between loading AppControl and calling it.
                InsertBefore(reflect.Body, reflect.Body.Instructions[stores[0]],
                    new[] { Instruction.Create(OpCodes.Call, Hook("OnReflectColors", 0)) }, redirectBranches: false);
                reflect.Body.OptimizeBranches();
                report.Steps.Add("Patched resultCalib.saveColor_RtA_LD (corrections: Reflect to All keeps corrected colors).");

                AppendCallBeforeReturns(FindMethod(FindType(mod, "AppCtrl.resultCalib"), "resultCalib_Load"), Hook("OnResultScreen", 1));
                report.Steps.Add("Patched resultCalib.resultCalib_Load (corrections: report the result).");
            }
        }

        /// <summary>
        /// The six ways out of a calibration without SAVE. AutoCal 14 puts the earlier colors back in each of them, just before
        /// it turns Dynamic Control on again. There the bridge first makes sure that it has a copy of them. AutoCal 13 doesn't
        /// put them back, and its unused function for it (resetM2BankLeo3) writes to the wrong addresses, so the bridge does it.
        /// </summary>
        private static void PatchLeaving(ModuleDefMD mod, IMethod leaving, IMethod restoring, PatchReport report)
        {
            const string Restore = "resetM2BankLeo3";
            var ways = new[] { "doCalib.showMessage", "doCalib.showErrorMessage", "doCalib.totop_MouseUp",
                "resultCalib.showMessage", "resultCalib.totop_MouseUp", "resultCalib.formClose" }
                .Select(w => w.Split('.')).Select(w => FindMethod(FindType(mod, "AppCtrl." + w[0]), w[1])).ToList();
            int all = mod.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).Sum(m => FindCallIndices(m.Body.Instructions, Restore).Count);
            bool own = all > 0;
            if (own && (all != ways.Count || ways.Any(m => FindCallIndices(m.Body.Instructions, Restore).Count != 1)))
                throw new InvalidOperationException("AutoCal puts the earlier colors back in other places than expected.");
            foreach (var method in ways)
            {
                method.Body.SimplifyBranches();
                var calls = FindCallIndices(method.Body.Instructions, own ? Restore : "setDynamic_OFF");
                if (calls.Count != 1)
                    throw new InvalidOperationException($"Expected 1 setDynamic_OFF call in {method.Name}, found {calls.Count}.");
                // Stack-neutral: a static void() call between pushing the arguments and the call itself.
                InsertBefore(method.Body, method.Body.Instructions[calls[0]],
                    new[] { Instruction.Create(OpCodes.Call, own ? restoring : leaving) }, redirectBranches: false);
                method.Body.OptimizeBranches();
            }
            report.Steps.Add(own
                ? "Patched doCalib and resultCalib (corrections: AutoCal only puts back earlier colors it has a copy of, 6 places)."
                : "Patched doCalib and resultCalib (corrections: leaving without SAVE brings the earlier colors back, 6 places).");
        }

        /// <summary>
        /// One of doCalib's calibration routines: tells the bridge when it starts, when AutoCal has backed up the stored colors
        /// (before it first sets the laser itself), before each reading of the color stage, and when it is through, just before
        /// "finish time" goes in the log. DoCalib_LEO3_LD switches Low Latency and Clear Motion Drive off for the calibration
        /// and on again right before that. There the end is before it does, so that they stay off for the corrections too.
        /// Checks that its stages are where they are expected.
        /// </summary>
        private static void PatchCalibrationEnd(MethodDef routine, IMethod start, IMethod backedUp, IMethod color, IMethod finishing, PatchReport report)
        {
            var name = routine.Name.String;
            routine.Body.SimplifyBranches();
            var instrs = routine.Body.Instructions;
            var finish = instrs.Where(i => i.OpCode == OpCodes.Ldstr && i.Operand is string s && s.Contains("finish time")).ToList();
            if (finish.Count != 1)
                throw new InvalidOperationException($"Expected 1 finish time message in {name}, found {finish.Count}.");
            int at = instrs.IndexOf(finish[0]);
            var logs = FindCallIndices(instrs, "logCalib_leo3");
            if (logs.Concat(FindCallIndices(instrs, "setDynamic_OFF")).Any(i => i > at))
                throw new InvalidOperationException(name + " still measures after its finish time message.");
            var reads = FindCallIndices(instrs, "getValue");
            var gammas = FindCallIndices(instrs, "gammaCalib_leo3");
            // AutoCal 14 shows the color patterns with the first, AutoCal 13 with the second.
            var colors = FindCallIndices(instrs, "showTestPatternCMSControl").Concat(FindCallIndices(instrs, "colorCalib_Leo3")).OrderBy(i => i).ToList();
            var maths = FindCallIndices(instrs, "makeM2Data");
            // One reading each for the log, gamma, color (a second one is Calibrator Mode's, NZ800/NZ900) and the log again.
            if (logs.Count != 2 || gammas.Count != 1 || colors.Count == 0 || maths.Count < 1 || maths.Count > 2 || reads.Count != maths.Count + 3)
                throw new InvalidOperationException(name + " does not have the expected log, gamma and color stages.");
            var colorReads = reads.Skip(2).Take(maths.Count).ToList();
            if (!(logs[0] < reads[0] && reads[0] < gammas[0] && gammas[0] < reads[1] && reads[1] < colors[0] && colors[0] < colorReads[0] &&
                  colorReads.Zip(maths, (r, m) => r < m).All(ok => ok) && maths.Zip(colorReads.Skip(1), (m, r) => m < r).All(ok => ok) &&
                  maths.Last() < logs[1] && logs[1] < reads.Last()))
                throw new InvalidOperationException(name + "'s meter reads are not in the expected order (log, gamma, color, log).");
            var reading = colorReads.Select(i => instrs[i]).ToList();
            var backups = FindCallIndices(instrs, "backupM2BankLeo3");
            var lasers = FindCallIndices(instrs, "setForceAllLDCurrent");
            if (backups.Count != 1 || lasers.Count != 1 || !(reads[1] < backups[0] && backups[0] < lasers[0] && lasers[0] < colors[0]))
                throw new InvalidOperationException(name + " doesn't back up the stored colors where expected.");
            var laser = instrs[lasers[0]];
            var end = finish[0];
            var latency = FindCallIndices(instrs, "setLowLatencyStatus");
            if (latency.Count > 0)
            {
                // "if (cmd_status_before > 0)", after Dynamic Control is back.
                var dynamic = FindCallIndices(instrs, "setDynamic_OFF").Last();
                var status = Enumerable.Range(dynamic, at - dynamic).Where(i => instrs[i].OpCode == OpCodes.Ldfld &&
                    instrs[i].Operand is IField f && f.Name == "cmd_status_before").ToList();
                if (latency.Count != 2 || status.Count == 0 || !(status[0] < latency[1] && latency[1] < at) ||
                    instrs[status[0] - 1].OpCode != OpCodes.Ldarg_0 || instrs[status[0] - 2].OpCode != OpCodes.Pop)
                    throw new InvalidOperationException(name + " doesn't put Low Latency back where expected.");
                end = instrs[status[0] - 1];
            }
            InsertBefore(routine.Body, end, new[]
            {
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Call, finishing)
            }, redirectBranches: true);
            // Stack-neutral: a static void() call between pushing getValue's arguments and the call itself.
            InsertBefore(routine.Body, laser, new[] { Instruction.Create(OpCodes.Call, backedUp) }, redirectBranches: false);
            foreach (var read in reading)
                InsertBefore(routine.Body, read, new[] { Instruction.Create(OpCodes.Call, color) }, redirectBranches: false);
            instrs.Insert(0, Instruction.Create(OpCodes.Call, start));
            instrs.Insert(0, Instruction.Create(OpCodes.Ldarg_0));
            routine.Body.OptimizeBranches();
            report.Steps.Add($"Patched doCalib.{name} (corrections: extra steps at the end).");
        }

        /// <summary>
        /// Puts "callee(value)" right after every "ldfld" of one of <paramref name="fieldNames"/> in
        /// <paramref name="method"/>, so the callee can hand back a different array. Returns how many it wrapped.
        /// </summary>
        private static int WrapFieldLoads(MethodDef method, IMethod callee, params string[] fieldNames)
        {
            method.Body.SimplifyBranches();
            var loads = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldfld && i.Operand is IField f &&
                fieldNames.Contains(f.Name.String)).ToList();
            foreach (var load in loads)
            {
                var next = method.Body.Instructions[method.Body.Instructions.IndexOf(load) + 1];
                InsertBefore(method.Body, next, new[] { Instruction.Create(OpCodes.Call, callee) }, redirectBranches: false);
            }
            method.Body.OptimizeBranches();
            return loads.Count;
        }

        /// <summary>
        /// The four measurement loops of DoCalib_LEO3_LD, wrapped the way AutoCal 14 v2.0 wraps the same loops:
        /// window on just before each loop, off just after it.
        /// </summary>
        private static void PatchDoCalibLeo3Ld(MethodDef method, IMethod apply, IMethod clear, PatchReport report)
        {
            method.Body.SimplifyBranches();
            var instrs = method.Body.Instructions;

            var logCalls = FindCallIndices(instrs, "logCalib_leo3");
            var gammaCalls = FindCallIndices(instrs, "gammaCalib_leo3");
            var colorCalls = FindCallIndices(instrs, "colorCalib_Leo3");

            if (logCalls.Count != 2)
                throw new InvalidOperationException($"Expected 2 logCalib_leo3 calls in DoCalib_LEO3_LD, found {logCalls.Count}.");
            if (gammaCalls.Count != 1)
                throw new InvalidOperationException($"Expected 1 gammaCalib_leo3 call in DoCalib_LEO3_LD, found {gammaCalls.Count}.");
            if (colorCalls.Count != 1)
                throw new InvalidOperationException($"Expected 1 colorCalib_Leo3 call in DoCalib_LEO3_LD, found {colorCalls.Count}.");

            var loops = new List<(Instruction Start, Instruction After, string Label)>();

            var (preStart, preAfter) = FindEnclosingForLoop(instrs, logCalls[0]);
            loops.Add((preStart, preAfter, "pre-calibration log"));

            // Gamma: for (colour) { for (step) { gammaCalib_leo3 } }, so wrap the outer loop.
            var (gammaInner, _) = FindEnclosingForLoop(instrs, gammaCalls[0]);
            var (gammaStart, gammaAfter) = FindEnclosingForLoop(instrs, instrs.IndexOf(gammaInner));
            loops.Add((gammaStart, gammaAfter, "gamma"));

            // Colour: for (LD current step) { for (colour) { colorCalib_Leo3 } }, so wrap the outer loop.
            var (colorInner, _) = FindEnclosingForLoop(instrs, colorCalls[0]);
            var (colorStart, colorAfter) = FindEnclosingForLoop(instrs, instrs.IndexOf(colorInner));
            loops.Add((colorStart, colorAfter, "colour"));

            var (postStart, postAfter) = FindEnclosingForLoop(instrs, logCalls[1]);
            loops.Add((postStart, postAfter, "post-calibration log"));

            foreach (var (start, after, label) in loops)
            {
                InsertBefore(method.Body, start, new[]
                {
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Call, apply)
                }, redirectBranches: true);
                InsertBefore(method.Body, after, new[]
                {
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Call, clear)
                }, redirectBranches: false);
                report.Steps.Add("Wrapped the " + label + " measurements in doCalib.DoCalib_LEO3_LD with the measurement window.");
            }

            method.Body.OptimizeBranches();
        }

        /// <summary>Puts "TestPatternWindow.Clear(this)" at the very start of an instance method.</summary>
        private static void PrependCall(MethodDef method, IMethod callee)
        {
            method.Body.SimplifyBranches();
            var instrs = method.Body.Instructions;
            instrs.Insert(0, Instruction.Create(OpCodes.Call, callee));
            instrs.Insert(0, Instruction.Create(OpCodes.Ldarg_0));
            method.Body.OptimizeBranches();
        }

        /// <summary>Puts "callee(this)" before every ret of a void instance method with no exception handlers.</summary>
        private static void AppendCallBeforeReturns(MethodDef method, IMethod callee)
        {
            // A ret can't be inside a try or a finally, so one with handlers is fine as long as none ends at it.
            if (method.Body.ExceptionHandlers.Any(h => h.HandlerEnd == null || h.HandlerEnd.OpCode == OpCodes.Ret))
                throw new InvalidOperationException(method.FullName + " ends in an exception handler; expected none.");
            method.Body.SimplifyBranches();
            var rets = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
            if (rets.Count == 0)
                throw new InvalidOperationException(method.FullName + " has no ret.");
            foreach (var ret in rets)
                InsertBefore(method.Body, ret, new[]
                {
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Call, callee)
                }, redirectBranches: true);
            method.Body.OptimizeBranches();
        }

        private static void AttachArgyllButtonToSelectItem(
            TypeDef selectItem,
            ModuleDefMD mod,
            string bridgeDllPath,
            PatchReport report)
        {
            var ctor = selectItem.Methods.FirstOrDefault(m => m.IsConstructor && m.Parameters.Count == 1);
            if (ctor == null || !ctor.HasBody)
                throw new InvalidOperationException("Could not locate AppCtrl.SelectItem constructor.");

            using (var bridgeMod = ModuleDefMD.Load(File.ReadAllBytes(bridgeDllPath)))
            {
                var bridgeType = FindType(bridgeMod, "ArgyllSensorBridge.ArgyllBridge");
                var mAttach = mod.Import(FindMethod(bridgeType, "AttachArgyllButton"));

                ctor.Body.SimplifyBranches();
                var instrs = ctor.Body.Instructions;
                var retInstr = instrs.LastOrDefault(i => i.OpCode == OpCodes.Ret);
                if (retInstr == null)
                    throw new InvalidOperationException("Could not locate ret in SelectItem..ctor.");

                var seq = new[]
                {
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Call, mAttach)
                };
                InsertBefore(ctor.Body, retInstr, seq, redirectBranches: true);
                ctor.Body.OptimizeBranches();
            }

            report.Steps.Add("Added dedicated 'ArgyllCMS' sensor button (i1Display Pro / Calibrite / any Argyll meter) to SelectItem.");
        }

        private static int ClearScorpioFlags(MethodDef method)
        {
            int replaced = 0;
            var instrs = method.Body.Instructions;
            for (int i = 0; i < instrs.Count; i++)
            {
                if (instrs[i].OpCode == OpCodes.Ldsfld && instrs[i].Operand is IField fld &&
                    (fld.Name == "b_scorpio_H_flag" || fld.Name == "b_scorpio_L_flag"))
                {
                    instrs[i].OpCode = OpCodes.Ldc_I4_0;
                    instrs[i].Operand = null;
                    replaced++;
                }
            }
            return replaced;
        }

        /// <summary>
        /// Shows the window-size selector, defaulting to 10%, in every calibration mode on the NZ500/NZ700 (AutoCal's
        /// b_scorpio_H/L flags) and the NZ800/NZ900 (b_leo4_flag). Stock AutoCal shows it only in Calibrator Mode, or with
        /// neither Gamma nor Color picked. On the NZ800/NZ900 it already sets and clears the window around every stage.
        /// </summary>
        private static void UnlockAllModesInSetItemLoad(MethodDef setItemLoad)
        {
            setItemLoad.Body.SimplifyBranches();
            var instrs = setItemLoad.Body.Instructions;
            var appControl = setItemLoad.Module.Find("AppCtrl.AppControl", false)
                ?? throw new InvalidOperationException("Could not locate AppCtrl.AppControl.");
            var scorpioH = appControl.FindField("b_scorpio_H_flag")
                ?? throw new InvalidOperationException("Could not locate AppControl.b_scorpio_H_flag.");
            var scorpioL = appControl.FindField("b_scorpio_L_flag")
                ?? throw new InvalidOperationException("Could not locate AppControl.b_scorpio_L_flag.");
            var leo4 = appControl.FindField("b_leo4_flag")
                ?? throw new InvalidOperationException("Could not locate AppControl.b_leo4_flag.");

            int colorCalibIdx = -1;
            for (int i = 0; i < instrs.Count; i++)
            {
                if (instrs[i].OpCode == OpCodes.Ldfld && instrs[i].Operand is IField f && f.Name == "colorCalibType")
                {
                    colorCalibIdx = i;
                    break;
                }
            }
            if (colorCalibIdx < 0)
                throw new InvalidOperationException("Could not locate colorCalibType check in SetItem.SetItem_Load.");

            bool patched = false;
            for (int i = colorCalibIdx + 1; i < Math.Min(instrs.Count - 2, colorCalibIdx + 40); i++)
            {
                if (IsStloc(instrs[i]) && IsLdloc(instrs[i + 1]) && instrs[i + 2].OpCode == OpCodes.Brfalse)
                {
                    InsertBefore(setItemLoad.Body, instrs[i + 2], new[]
                    {
                        Instruction.Create(OpCodes.Ldsfld, scorpioH),
                        Instruction.Create(OpCodes.Or),
                        Instruction.Create(OpCodes.Ldsfld, scorpioL),
                        Instruction.Create(OpCodes.Or),
                        Instruction.Create(OpCodes.Ldsfld, leo4),
                        Instruction.Create(OpCodes.Or)
                    }, redirectBranches: false);
                    patched = true;
                    break;
                }
            }

            if (!patched)
                throw new InvalidOperationException("Could not locate mode-gating branch in SetItem.SetItem_Load.");

            setItemLoad.Body.OptimizeBranches();
        }

        private static void PatchDoCalibScorpio(
            MethodDef method,
            FieldDef mainCtrlField,
            FieldDef calmanTypeField,
            MethodDef setMaskMethod,
            MethodDef clrMaskMethod,
            PatchReport report)
        {
            method.Body.SimplifyBranches();
            var instrs = method.Body.Instructions;

            var logCalls = FindCallIndices(instrs, "logCalib_leo3");
            var gammaCalls = FindCallIndices(instrs, "gammaCalib_leo3");
            var colorCalls = FindCallIndices(instrs, "changeLDCurrentStep_scorpio");

            if (logCalls.Count != 2)
                throw new InvalidOperationException($"Expected 2 logCalib_leo3 calls in DoCalib_SCORPIO, found {logCalls.Count}.");
            if (gammaCalls.Count != 1)
                throw new InvalidOperationException($"Expected 1 gammaCalib_leo3 call in DoCalib_SCORPIO, found {gammaCalls.Count}.");
            if (colorCalls.Count < 1)
                throw new InvalidOperationException("Could not locate changeLDCurrentStep_scorpio call in DoCalib_SCORPIO.");

            var anchors = new List<(Instruction Anchor, bool IsSet, bool RedirectBranches, string Label)>();

            var (preSet, preClr) = FindEnclosingForLoop(instrs, logCalls[0]);
            anchors.Add((preSet, true, true, "Pre-log setTestPatternMask"));
            anchors.Add((preClr, false, false, "Pre-log clrTestPatternMask"));

            var (gammaInnerStart, _) = FindEnclosingForLoop(instrs, gammaCalls[0]);
            int gammaInnerIdx = instrs.IndexOf(gammaInnerStart);
            var (gammaSet, gammaClr) = FindEnclosingForLoop(instrs, gammaInnerIdx);
            anchors.Add((gammaSet, true, true, "Gamma setTestPatternMask"));
            anchors.Add((gammaClr, false, false, "Gamma clrTestPatternMask"));

            var (colorSet, colorClr) = FindEnclosingForLoop(instrs, colorCalls[0]);
            anchors.Add((colorSet, true, true, "Color setTestPatternMask"));
            anchors.Add((colorClr, false, false, "Color clrTestPatternMask"));

            var (postSet, postClr) = FindEnclosingForLoop(instrs, logCalls[1]);
            anchors.Add((postSet, true, true, "Post-log setTestPatternMask"));
            anchors.Add((postClr, false, false, "Post-log clrTestPatternMask"));

            foreach (var (anchor, isSet, redirectBranches, label) in anchors)
            {
                var seq = isSet
                    ? new[]
                    {
                        Instruction.Create(OpCodes.Ldsfld, mainCtrlField),
                        Instruction.Create(OpCodes.Ldsfld, mainCtrlField),
                        Instruction.Create(OpCodes.Ldfld, calmanTypeField),
                        Instruction.Create(OpCodes.Callvirt, setMaskMethod)
                    }
                    : new[]
                    {
                        Instruction.Create(OpCodes.Ldsfld, mainCtrlField),
                        Instruction.Create(OpCodes.Callvirt, clrMaskMethod)
                    };

                InsertBefore(method.Body, anchor, seq, redirectBranches);
                report.Steps.Add("Injected " + label + " in doCalib.DoCalib_SCORPIO.");
            }

            method.Body.OptimizeBranches();
        }

        private static (Instruction LoopStart, Instruction AfterLoop) FindEnclosingForLoop(
            IList<Instruction> instrs, int targetIdx)
        {
            for (int i = targetIdx - 1; i >= 2; i--)
            {
                if (instrs[i].OpCode != OpCodes.Br) continue;
                if (!(instrs[i].Operand is Instruction condTarget)) continue;
                int condIdx = instrs.IndexOf(condTarget);
                if (condIdx <= targetIdx) continue;

                if (instrs[i - 2].OpCode != OpCodes.Ldc_I4_0 || !IsStloc(instrs[i - 1]))
                    continue;

                Instruction loopBodyEntry = instrs[i + 1];
                for (int j = condIdx; j < Math.Min(instrs.Count - 1, condIdx + 12); j++)
                {
                    if (instrs[j].OpCode == OpCodes.Brtrue && instrs[j].Operand == loopBodyEntry)
                        return (instrs[i - 2], instrs[j + 1]);
                }
            }

            throw new InvalidOperationException($"Could not locate enclosing for-loop around instruction index {targetIdx}.");
        }

        private static void InsertBefore(CilBody body, Instruction anchor, Instruction[] toInsert, bool redirectBranches)
        {
            var instrs = body.Instructions;
            int idx = instrs.IndexOf(anchor);
            if (idx < 0)
                throw new InvalidOperationException("Anchor instruction not found in method body.");

            for (int k = 0; k < toInsert.Length; k++)
                instrs.Insert(idx + k, toInsert[k]);

            if (redirectBranches)
            {
                var firstNew = toInsert[0];
                foreach (var ins in instrs)
                {
                    if (ins.Operand == anchor)
                        ins.Operand = firstNew;
                    else if (ins.Operand is Instruction[] targets)
                    {
                        for (int t = 0; t < targets.Length; t++)
                            if (targets[t] == anchor) targets[t] = firstNew;
                    }
                }
                foreach (var eh in body.ExceptionHandlers)
                {
                    if (eh.TryStart == anchor) eh.TryStart = firstNew;
                    if (eh.HandlerStart == anchor) eh.HandlerStart = firstNew;
                    if (eh.FilterStart == anchor) eh.FilterStart = firstNew;
                }
            }
        }

        private static void PatchSensorLibrary(string sourceOrigPath, string destTempPath, string bridgeDllPath, PatchReport report)
        {
            var resolver = new AssemblyResolver();
            resolver.PreSearchPaths.Add(Path.GetDirectoryName(sourceOrigPath));
            var modCtx = new ModuleContext(resolver);
            resolver.DefaultModuleContext = modCtx;

            var bytes = File.ReadAllBytes(sourceOrigPath);
            using (var mod = ModuleDefMD.Load(bytes, modCtx))
            using (var bridgeMod = ModuleDefMD.Load(File.ReadAllBytes(bridgeDllPath)))
            {
                var sensorLib = FindType(mod, "Sensor_Library.SensorLib");
                var deviceTypeField = FindField(sensorLib, "device_type");
                var xField = FindField(sensorLib, "_X");
                var yField = FindField(sensorLib, "_Y");
                var zField = FindField(sensorLib, "_Z");

                var bridgeType = FindType(bridgeMod, "ArgyllSensorBridge.ArgyllBridge");
                var mIsActive = mod.Import(FindMethod(bridgeType, "IsActive"));
                var mOpen = mod.Import(FindMethod(bridgeType, "OpenDevice"));
                var mClose = mod.Import(FindMethod(bridgeType, "CloseDevice"));
                var mDoMeas = mod.Import(FindMethod(bridgeType, "DoMeasurement"));
                var mGetMeas = mod.Import(FindMethod(bridgeType, "GetMeasData"));
                var mSetLed = mod.Import(FindMethod(bridgeType, "SetLed"));
                var mGetSerial = mod.Import(FindMethod(bridgeType, "GetSerialNo"));

                const int I1ProEnumValue = 7; // SensorLib.DeviceType.I1PRO == 7

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLOpenDevice"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[] { Instruction.Create(OpCodes.Call, mOpen), Instruction.Create(OpCodes.Ret) });

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLCloseDevice"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[] { Instruction.Create(OpCodes.Call, mClose), Instruction.Create(OpCodes.Ret) });

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLDoMeasurement"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[]
                    {
                        Instruction.Create(OpCodes.Ldarg_2),
                        Instruction.Create(OpCodes.Call, mDoMeas),
                        Instruction.Create(OpCodes.Ret)
                    });

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLGetMeasData"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[]
                    {
                        Instruction.Create(OpCodes.Ldarg_0),
                        Instruction.Create(OpCodes.Ldflda, xField),
                        Instruction.Create(OpCodes.Ldarg_0),
                        Instruction.Create(OpCodes.Ldflda, yField),
                        Instruction.Create(OpCodes.Ldarg_0),
                        Instruction.Create(OpCodes.Ldflda, zField),
                        Instruction.Create(OpCodes.Call, mGetMeas),
                        Instruction.Create(OpCodes.Ret)
                    });

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLSetLED"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[]
                    {
                        Instruction.Create(OpCodes.Ldarg_1),
                        Instruction.Create(OpCodes.Call, mSetLed),
                        Instruction.Create(OpCodes.Ret)
                    });

                PrependI1ProHook(
                    FindMethod(sensorLib, "SLGetSerialNo"),
                    deviceTypeField, I1ProEnumValue, mIsActive,
                    new[]
                    {
                        Instruction.Create(OpCodes.Ldarg_2),
                        Instruction.Create(OpCodes.Call, mGetSerial),
                        Instruction.Create(OpCodes.Ret)
                    });

                report.Steps.Add("Patched Sensor_Library.SensorLib (routed I1PRO device slot to ArgyllSensorBridge when ArgyllCMS is chosen).");
                mod.Write(destTempPath);
            }
        }

        private static void PrependI1ProHook(
            MethodDef method,
            FieldDef deviceTypeField,
            int targetDeviceEnumVal,
            IMethod isActiveRef,
            Instruction[] hookBody)
        {
            method.Body.SimplifyBranches();
            var instrs = method.Body.Instructions;
            var origFirst = instrs[0];

            var prefix = new List<Instruction>
            {
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, deviceTypeField),
                Instruction.Create(OpCodes.Ldc_I4, targetDeviceEnumVal),
                Instruction.Create(OpCodes.Bne_Un, origFirst),
                Instruction.Create(OpCodes.Call, isActiveRef),
                Instruction.Create(OpCodes.Brfalse, origFirst)
            };
            prefix.AddRange(hookBody);

            for (int i = 0; i < prefix.Count; i++)
                instrs.Insert(i, prefix[i]);

            method.Body.OptimizeBranches();
        }

        private static List<int> FindCallIndices(IList<Instruction> instrs, string methodName)
        {
            var result = new List<int>();
            for (int i = 0; i < instrs.Count; i++)
            {
                if ((instrs[i].OpCode == OpCodes.Call || instrs[i].OpCode == OpCodes.Callvirt) &&
                    instrs[i].Operand is IMethod m && m.Name == methodName)
                {
                    result.Add(i);
                }
            }
            return result;
        }

        private static bool IsStloc(Instruction ins)
        {
            var code = ins.OpCode.Code;
            return code == Code.Stloc || code == Code.Stloc_S ||
                   code == Code.Stloc_0 || code == Code.Stloc_1 || code == Code.Stloc_2 || code == Code.Stloc_3;
        }

        private static bool IsLdloc(Instruction ins)
        {
            var code = ins.OpCode.Code;
            return code == Code.Ldloc || code == Code.Ldloc_S ||
                   code == Code.Ldloc_0 || code == Code.Ldloc_1 || code == Code.Ldloc_2 || code == Code.Ldloc_3;
        }

        private static TypeDef FindType(ModuleDefMD mod, string fullName)
        {
            var t = mod.Find(fullName, isReflectionName: false);
            if (t == null) throw new InvalidOperationException("Type not found: " + fullName);
            return t;
        }

        private static FieldDef FindField(TypeDef type, string name)
        {
            var f = type.Fields.FirstOrDefault(x => x.Name == name);
            if (f == null) throw new InvalidOperationException($"Field {type.FullName}.{name} not found.");
            return f;
        }

        private static MethodDef FindMethod(TypeDef type, string name)
        {
            var m = type.Methods.FirstOrDefault(x => x.Name == name);
            if (m == null) throw new InvalidOperationException($"Method {type.FullName}.{name} not found.");
            return m;
        }
    }
}
