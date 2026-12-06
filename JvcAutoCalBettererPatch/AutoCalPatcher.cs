using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ArgyllSensorBridge;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace JvcAutoCalBettererPatch
{
    public sealed class PatchOptions
    {
        public string AutoCalDir { get; set; }
        public bool EnableScorpioWindows { get; set; } = true;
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
        public const string ExeName = "Projector Calibration Software 14.exe";
        public const string SensorDllName = "Sensor_Library.dll";
        public const string BridgeDllName = "ArgyllSensorBridge.dll";
        public const string DefaultInstallDir = @"C:\Program Files (x86)\JVCKENWOOD\Projector Calibration Software 14 v2.0";

        // SHA-256 of the official, unmodified AutoCal 14 v2.0 files every patch below was written and checked against.
        private const string PristineExeSha256 = "5960209bbe2c4aebe8e5beb1ad3950052395babf7d9b42a13b7b91029b274f74";
        private const string PristineSensorSha256 = "32979f446f964ebbee1acba37840dd6902bb4d921daa762ef2ca4a71ba145ab8";

        public static bool HasBackups(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            return File.Exists(Path.Combine(dir, ExeName + ".orig"))
                || File.Exists(Path.Combine(dir, SensorDllName + ".orig"));
        }

        public static bool IsValidAutoCalDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, ExeName))
                && File.Exists(Path.Combine(dir, SensorDllName));
        }

        public static string CheckRunningProcesses()
        {
            var running = new List<string>();
            try
            {
                if (Process.GetProcessesByName("Projector Calibration Software 14").Length > 0)
                    running.Add("Projector Calibration Software 14.exe");
                if (Process.GetProcessesByName("spotread").Length > 0)
                    running.Add("spotread.exe");
            }
            catch { }

            return running.Count > 0
                ? "Please close " + string.Join(" and ", running) + " before modifying AutoCal files."
                : null;
        }

        public static PatchReport RestoreOriginals(string dir)
        {
            var report = new PatchReport();
            try
            {
                var runningErr = CheckRunningProcesses();
                if (runningErr != null)
                    throw new InvalidOperationException(runningErr);

                if (!Directory.Exists(dir))
                    throw new DirectoryNotFoundException("AutoCal directory not found: " + dir);

                // Check every pair before copying anything, so a stale backup never half-restores.
                foreach (var (name, sha) in new[] { (ExeName, PristineExeSha256), (SensorDllName, PristineSensorSha256) })
                {
                    var target = Path.Combine(dir, name);
                    if (File.Exists(target + ".orig"))
                        CheckTargetAndBackup(target, target + ".orig", sha, name);
                }

                bool restoredAny = false;
                foreach (var name in new[] { ExeName, SensorDllName })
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
                    throw new InvalidOperationException(runningErr);

                if (!IsValidAutoCalDir(options.AutoCalDir))
                    throw new InvalidOperationException("Selected folder does not contain AutoCal 14 v2.0 (" + ExeName + " and " + SensorDllName + ").");

                var exePath = Path.Combine(options.AutoCalDir, ExeName);
                var sensorPath = Path.Combine(options.AutoCalDir, SensorDllName);
                var exeOrig = exePath + ".orig";
                var sensorOrig = sensorPath + ".orig";

                // 1. Check the exact v2.0 files BEFORE creating .orig, so .orig is never an already-patched
                //    file and an old .orig never overwrites a newer AutoCal.
                CheckTargetAndBackup(exePath, exeOrig, PristineExeSha256, ExeName);
                CheckTargetAndBackup(sensorPath, sensorOrig, PristineSensorSha256, SensorDllName);

                // 2. Ensure pristine backups exist (never overwrite existing .orig)
                if (!File.Exists(exeOrig))
                {
                    File.Copy(exePath, exeOrig, overwrite: false);
                    report.Steps.Add("Created backup: " + ExeName + ".orig");
                }
                else
                {
                    report.Steps.Add("Using existing pristine backup: " + ExeName + ".orig");
                }

                if (!File.Exists(sensorOrig))
                {
                    File.Copy(sensorPath, sensorOrig, overwrite: false);
                    report.Steps.Add("Created backup: " + SensorDllName + ".orig");
                }
                else
                {
                    report.Steps.Add("Using existing pristine backup: " + SensorDllName + ".orig");
                }

                // 3. Stage ArgyllSensorBridge.dll (needed for metadata import when patching)
                string bridgeSrc = typeof(ArgyllBridge).Assembly.Location;
                string bridgeDst = Path.Combine(options.AutoCalDir, BridgeDllName);

                // 4. Patch both modules to temporary files FIRST so any failure leaves target files untouched
                exeTmp = exePath + ".patch.tmp";
                sensorTmp = sensorPath + ".patch.tmp";

                if (options.EnableScorpioWindows || options.EnableArgyllCms)
                {
                    PatchExe(exeOrig, exeTmp, bridgeSrc, options, report);
                }
                else
                {
                    File.Copy(exeOrig, exeTmp, overwrite: true);
                    report.Steps.Add("No exe patches selected; staging pristine " + ExeName);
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

                // 5. Commit all staged files
                if (options.EnableArgyllCms)
                {
                    if (!string.Equals(Path.GetFullPath(bridgeSrc), Path.GetFullPath(bridgeDst), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(bridgeSrc, bridgeDst, overwrite: true);
                        report.Steps.Add("Installed " + BridgeDllName);
                    }
                }

                File.Copy(exeTmp, exePath, overwrite: true);
                File.Copy(sensorTmp, sensorPath, overwrite: true);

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
        /// Refuses to go on unless the backup (if any) is the exact official v2.0 file, and the installed
        /// file is either that same file or our own patch of it. Our patches keep the module MVID, so a
        /// matching MVID means "built from this exact JVC build"; a reinstalled or updated AutoCal has a
        /// different one, and we must not overwrite it with the old v2.0 backup.
        /// </summary>
        private static void CheckTargetAndBackup(string target, string backup, string expectedSha256, string name)
        {
            if (File.Exists(backup))
            {
                if (!HasSha256(backup, expectedSha256))
                    throw new InvalidOperationException(
                        name + ".orig is not the official AutoCal 14 v2.0 file this patch was built for. " +
                        "Reinstall AutoCal 14 v2.0, delete the .orig files, and patch again.");

                if (!File.Exists(target) || HasSha256(target, expectedSha256))
                    return;

                var targetMvid = ReadMvid(target);
                if (targetMvid == null || targetMvid != ReadMvid(backup))
                    throw new InvalidOperationException(
                        name + " has changed since it was backed up (was AutoCal updated or reinstalled?). " +
                        "Nothing was changed: the old v2.0 backup will not be copied over it. " +
                        "This patch supports only AutoCal 14 v2.0.");
                return;
            }

            if (!HasSha256(target, expectedSha256))
                throw new InvalidOperationException(
                    name + " is not the official, unmodified AutoCal 14 v2.0 file, and there is no .orig backup. " +
                    "This patch supports only that exact version: reinstall AutoCal 14 v2.0 first.");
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
                        report.Steps.Add("Patched SetItem.SetItem_Load (enabled 10%-100% selector in Gamma, Color, and Log modes, defaulting to 10%).");
                    }

                    var doCalibScorpio = FindMethod(doCalib, "DoCalib_SCORPIO");
                    PatchDoCalibScorpio(doCalibScorpio, mainCtrlField, calmanTypeField, setMaskMethod, clrMaskMethod, report);
                }

                if (options.EnableArgyllCms)
                {
                    var selectItem = FindType(mod, "AppCtrl.SelectItem");
                    AttachArgyllButtonToSelectItem(selectItem, mod, bridgeDllPath, report);
                }

                mod.Write(destTempPath);
            }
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

        private static void UnlockAllModesInSetItemLoad(MethodDef setItemLoad)
        {
            setItemLoad.Body.SimplifyBranches();
            var instrs = setItemLoad.Body.Instructions;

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
                    instrs[i + 1].OpCode = OpCodes.Ldc_I4_1;
                    instrs[i + 1].Operand = null;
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
