using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace ArgyllSensorBridge
{
    public sealed class SpotreadReading
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double ChromaticityX => (X + Y + Z) > 1e-9 ? X / (X + Y + Z) : 0;
        public double ChromaticityY => (X + Y + Z) > 1e-9 ? Y / (X + Y + Z) : 0;
        public string RawLine { get; set; }

        /// <summary>
        /// The CIE 2015 observer the meter read with (<see cref="ArgyllConfig.Observer2015"/> or
        /// <see cref="ArgyllConfig.Observer2015_10"/>); null for CIE 1931. X/Y/Z are that observer's values, unconverted.
        /// </summary>
        public string Observer { get; set; }
    }

    public sealed class DetectedMeter
    {
        public int PortIndex { get; set; }
        public string Description { get; set; }
        public bool IsSerialPort =>
            !string.IsNullOrEmpty(Description) &&
            (Description.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
             Description.IndexOf("Serial", StringComparison.OrdinalIgnoreCase) >= 0);

        public override string ToString() => $"#{PortIndex}: {Description}";
    }

    /// <summary>What to do when the meter refuses to read because its diffuser (or dial) is in the wrong position.</summary>
    public enum WrongPositionChoice
    {
        /// <summary>The user moved the meter: read again in the same mode.</summary>
        Retry,
        /// <summary>Switch to the mode that matches the diffuser (<see cref="WrongPositionPrompt.SwitchMode"/>) and read again.</summary>
        Switch,
        /// <summary>Fail the reading.</summary>
        Stop
    }

    public sealed class WrongPositionPrompt
    {
        public string Title { get; set; }
        /// <summary>The first line: what to do.</summary>
        public string Instruction { get; set; }
        /// <summary>Optional second line.</summary>
        public string Details { get; set; }
        /// <summary>The reading mode that matches the diffuser ("a" or "p"); null when no switch can be offered.</summary>
        public string SwitchMode { get; set; }
    }

    /// <summary>
    /// Options spotread refused for the connected meter, learned from its startup errors so the
    /// next start leaves them out instead of failing again.
    /// </summary>
    public sealed class SpotreadFallbacks
    {
        /// <summary>Fallback notes that change nothing about the readings: Connect Meter doesn't warn about them.</summary>
        public const string OldObserverNameNote =
            "This ArgyllCMS version may use the older name for the CIE 2015 observer (2012_2 or 2012_10), so that name is tried.";
        public const string DisplayModeNote =
            "This meter has no projector (telephoto) mode, so Display mode is used. Readings are the same absolute values.";

        /// <summary>The meter has no telephoto mode: read with -e instead of -p.</summary>
        public bool UseDisplayMode { get; private set; }
        /// <summary>The meter can't take the selected .ccss/.ccmx: leave -X out.</summary>
        public bool DropCorrection { get; private set; }
        /// <summary>The meter doesn't know the selected display type: leave -y out.</summary>
        public bool DropDisplayType { get; private set; }
        /// <summary>True once it is known (or, after a refusal, assumed) which names this spotread takes for the CIE 2015 observers.</summary>
        public bool ObserverNamesKnown { get; private set; }
        /// <summary>
        /// This spotread uses ArgyllCMS's names from before 3.4, "2012_2" and "2012_10", for the CIE 2015 observers
        /// (see <see cref="ArgyllConfig.SpotreadObserverName"/>).
        /// </summary>
        public bool OldObserverNames { get; private set; }
        /// <summary>This spotread knows no name for the CIE 2015 observer: read with CIE 1931.</summary>
        public bool ObserverUnsupported { get; private set; }
        /// <summary>
        /// The meter can't change observer (a colorimeter without .ccss support, e.g. SpyderX): read with CIE 1931.
        /// </summary>
        public bool ObserverRefused { get; private set; }

        /// <summary>True when the 2015 observer can't be used, for either reason.</summary>
        public bool ObserverUnavailable => ObserverUnsupported || ObserverRefused;

        /// <summary>True when a learned fallback changed a setting the dialog shows.</summary>
        public bool ChangesSettings => UseDisplayMode || DropCorrection || DropDisplayType || ObserverUnavailable;

        /// <summary>
        /// Records what <see cref="SpotreadObserverNames"/> found: true for the old names, false for the current ones,
        /// null when this spotread has no CIE 2015 observer.
        /// </summary>
        internal void SetObserverNames(bool? oldNames)
        {
            ObserverNamesKnown = true;
            OldObserverNames = oldNames == true;
            ObserverUnsupported = oldNames == null;
        }

        /// <summary>
        /// Looks for a refused option in spotread's output. Returns true, with a note for the user, when
        /// it found one not already worked around, so a retry without it can succeed.
        /// </summary>
        public bool LearnFrom(string output, string args, out string note)
        {
            note = null;
            if (string.IsNullOrEmpty(output)) return false;
            args = args ?? "";

            // spotread checks the observer before it loads the correction: a colorimeter that can't take a .ccss
            // (SpyderX, i1Display 2, DTP94...) stops here, before the correction refusal below could be seen.
            if (!ObserverRefused && args.Contains("-Q ") &&
                (output.IndexOf("Non standard observer needs spectral information", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 output.IndexOf("Need spectral information for custom illuminant or observer", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                ObserverRefused = true;
                note = "This meter can't switch observers. It's using CIE 1931.";
                return true;
            }

            // Only when the observer name couldn't be checked beforehand: a usage text without "Usage requested"
            // means an option failed to parse, most likely the observer name, so try the older names once.
            if (!ObserverNamesKnown && !ObserverUnavailable &&
                (args.Contains("-Q " + ArgyllConfig.Observer2015 + " ") || args.Contains("-Q " + ArgyllConfig.Observer2015_10 + " ") ||
                 args.EndsWith("-Q " + ArgyllConfig.Observer2015, StringComparison.Ordinal) ||
                 args.EndsWith("-Q " + ArgyllConfig.Observer2015_10, StringComparison.Ordinal)) &&
                output.IndexOf("usage: spotread", StringComparison.OrdinalIgnoreCase) >= 0 &&
                output.IndexOf("Usage requested", StringComparison.OrdinalIgnoreCase) < 0)
            {
                ObserverNamesKnown = true;
                OldObserverNames = true;
                note = OldObserverNameNote;
                return true;
            }

            if (!UseDisplayMode && args.Contains("-p") &&
                output.IndexOf("Need telephoto spot capability", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                UseDisplayMode = true;
                note = DisplayModeNote;
                return true;
            }

            if (!DropCorrection && args.Contains("-X ") &&
                (output.IndexOf("doesn't have Colorimeter Calibration Spectral Sample capability", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 output.IndexOf("doesn't have Colorimeter Correction Matrix capability", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                DropCorrection = true;
                note = "This meter can't use the selected correction. It's measuring without one.";
                return true;
            }

            if (!DropDisplayType && args.Contains("-y ") &&
                (output.IndexOf("Failed to locate display type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 output.IndexOf("Setting display type ix", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                DropDisplayType = true;
                note = "This meter doesn't support the selected display type. It's using its default.";
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Manages a persistent interactive spotread.exe process using ARGYLL_NOT_INTERACTIVE=1.
    /// Resilient to Thread.Abort() (used by AutoCal's SetItem_FormClosing and doCalib.Stop_MouseUp),
    /// non-fatal misreads, mid-session calibration prompts, and immediate ForceStop() cancellation.
    /// </summary>
    public sealed class SpotreadSession : IDisposable
    {
        // spotread always prints "Result is XYZ: %f %f %f, <Lab|Yxy|LCh|Yuv>: ...". Requiring the comma after
        // the third number means a line still arriving from the pipe can never match with a cut-off Z value.
        private static readonly Regex XyzRegex = new Regex(
            @"Result\s+is\s+XYZ:\s*([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s+([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s+([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s*,",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PortRegex = new Regex(
            @"^\s*(\d+)\s*=\s*'([^']+)'",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex NextOptionLineRegex = new Regex(
            @"(\r?\n)\s*-[a-zA-Z]\b",
            RegexOptions.Compiled);

        private readonly ArgyllConfig _config;
        private readonly string _baseDir;
        private readonly Func<string, bool> _calibrationPromptCallback;
        private readonly Func<bool> _repositionPromptCallback;
        private readonly Func<WrongPositionPrompt, WrongPositionChoice> _wrongPositionCallback;
        private DateTime _wrongPositionStoppedUtc = DateTime.MinValue;
        private readonly PromptGroup _prompts = new PromptGroup();

        /// <summary>Closes a question this session is waiting on, as if the user had closed it. The session stays usable.</summary>
        internal void DismissPrompts() => _prompts.Dismiss();
        private readonly SpotreadFallbacks _fallbacks = new SpotreadFallbacks();
        private readonly List<string> _adjustmentNotes = new List<string>();
        private readonly object _sync = new object();
        private readonly object _bufLock = new object();
        private readonly StringBuilder _buffer = new StringBuilder();
        private readonly AutoResetEvent _dataSignal = new AutoResetEvent(false);

        private volatile Process _process;
        private Thread _stdoutThread;
        private Thread _stderrThread;
        private volatile bool _exited;
        private volatile bool _cancelled;
        private volatile bool _needsResync;
        private volatile bool _repositionPending;
        // Set while a reading has cleared the buffer but not yet sent its newline: an abort there leaves spotread
        // idle at its ready prompt (already cleared from the buffer), with nothing to drain.
        private volatile bool _unsentRequest;
        // Counts spotread starts. Reader threads of an earlier spotread still running after a restart drop their
        // output, so it can't land in the new process's buffer or mark the new process as exited.
        private volatile int _generation;
        private string _lastStartOutput;
        private bool _disposed;
        // The CIE 2015 observer spotread reads with (null: CIE 1931). A string reference, so reads and writes are atomic.
        private volatile string _observer2015;
        private volatile Process _probeProcess;

        public string LastError { get; private set; }
        /// <summary>The CIE 2015 observer this session reads with, once started; null for CIE 1931.</summary>
        public string Observer2015 => _observer2015;
        public string InstrumentSummary { get; private set; }

        /// <summary>Options this session had to drop because the meter refused them (shown to the user).</summary>
        public IReadOnlyList<string> AdjustmentNotes => _adjustmentNotes;

        /// <summary>Options spotread refused for this meter so far.</summary>
        public SpotreadFallbacks Fallbacks => _fallbacks;

        /// <summary>The mode this session switched to to match the diffuser (already set in its config), or null.</summary>
        public string SwitchedToMode { get; private set; }

        /// <summary>True once <see cref="CheckPosition"/> got a reading, so the diffuser matches the reading mode.</summary>
        public bool PositionConfirmed { get; private set; }

        /// <summary>True once the user canceled the meter's own calibration, or aiming the meter again after it.</summary>
        public bool CalibrationCanceled { get; private set; }

        /// <summary>Returns <see cref="SwitchedToMode"/> and clears it, so a caller acts on each switch once.</summary>
        public string TakeModeSwitch()
        {
            var m = SwitchedToMode;
            SwitchedToMode = null;
            return m;
        }

        /// <param name="calibrationPromptCallback">Shows spotread's calibration instructions; false cancels.</param>
        /// <param name="repositionPromptCallback">After a calibration that moved the meter (white tile, cap,
        /// calibration position), asks the user to aim it at the screen again; false cancels.</param>
        /// <param name="wrongPositionCallback">Asks what to do when the diffuser (or dial) is in the wrong position.</param>
        public SpotreadSession(ArgyllConfig config, string baseDir = null, Func<string, bool> calibrationPromptCallback = null,
            Func<bool> repositionPromptCallback = null, Func<WrongPositionPrompt, WrongPositionChoice> wrongPositionCallback = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _baseDir = baseDir ?? ArgyllConfig.GetInstallDir();
            _calibrationPromptCallback = calibrationPromptCallback ?? DefaultCalibrationPrompt;
            _repositionPromptCallback = repositionPromptCallback ?? DefaultRepositionPrompt;
            _wrongPositionCallback = wrongPositionCallback ?? DefaultWrongPositionPrompt;
        }

        /// <summary>
        /// Immediately kills any running spotread.exe and signals waiters without acquiring _sync,
        /// so calling CloseDevice() from the UI thread never blocks waiting for a slow reading.
        /// </summary>
        public void ForceStop()
        {
            _cancelled = true;
            _needsResync = true;
            foreach (var p in new[] { _process, _probeProcess })
            {
                if (p == null) continue;
                try
                {
                    if (!p.HasExited)
                        p.Kill();
                }
                catch { }
            }
            // A reading waiting for an answer holds the locks, so whoever is stopping it would wait for the user too.
            _prompts.Close();
            try { _dataSignal.Set(); } catch { }
        }

        public bool Start()
        {
            lock (_sync)
            {
                // _cancelled is not reset: every session is new before Start, and a ForceStop that lands
                // before Start (a dialog closed while the session was being set up) must still stop it.
                return StartLocked();
            }
        }

        /// <summary>
        /// Starts spotread; if it refuses an option the meter doesn't support (telephoto mode, the correction file,
        /// the display type), starts it again without that option. One retry per kind of refusal at most.
        /// </summary>
        private bool StartLocked()
        {
            // Find the names this spotread uses for the 2015 observers once, before the first start that would pass it.
            // ForceStop kills the check's spotread too, so stopping a Test Reading doesn't wait for it.
            if (!_fallbacks.ObserverNamesKnown && !_fallbacks.ObserverUnavailable &&
                _config.ObserverInEffect(_baseDir, _fallbacks) &&
                SpotreadObserverNames.TryFind(_config.ResolveSpotreadPath(_baseDir), out bool? oldNames, Log,
                    p =>
                    {
                        _probeProcess = p;
                        if (p != null && (_cancelled || _disposed))
                            try { p.Kill(); } catch { }
                    }))
            {
                _fallbacks.SetObserverNames(oldNames);
                if (oldNames == null)
                    AddNote(ObserverUnsupportedNote);
                else
                    Log("spotread takes the CIE 2015 observer as -Q " + ArgyllConfig.SpotreadObserverName(_config.Observer, oldNames.Value));
            }
            if (_cancelled || _disposed)
            {
                LastError = "Cancelled.";
                return false;
            }

            // At most one retry per kind of refusal: telephoto, observer (twice: name, then meter), correction, display type.
            for (int attempt = 0; attempt < 6; attempt++)
            {
                var args = _config.BuildSpotreadArgs(_baseDir, _fallbacks);
                if (StartOnce(args))
                {
                    bool use2015 = _config.ObserverInEffect(_baseDir, _fallbacks);
                    _observer2015 = use2015 ? ArgyllConfig.NormalizeObserver(_config.Observer) : null;
                    if (_config.Uses2015Observer && !use2015 && !_fallbacks.ObserverUnavailable)
                        AddNote(MeterKinds.Classify(_config.MeterName) == MeterKind.Klein ? ObserverKleinNote : ObserverNotUsedNote);
                    ArgyllConfig.StripObserverArg(_config.ExtraArgs, out bool hadObserverArg);
                    if (hadObserverArg)
                        AddNote(ExtraObserverNote);
                    return true;
                }
                if (_cancelled || _disposed)
                    return false;
                if (!_fallbacks.LearnFrom(_lastStartOutput, args, out var note))
                    return false;
                Log("Retrying spotread: " + note);
                AddNote(note);
            }
            return false;
        }

        public const string ObserverNotUsedNote =
            "The CIE 2015 observer needs a spectro or a .ccss correction. It's using CIE 1931.";
        public const string ObserverKleinNote =
            "Klein meters can't switch observers. It's using CIE 1931.";
        public const string ObserverUnsupportedNote =
            "This version of ArgyllCMS doesn't support the CIE 2015 observer. It's using CIE 1931.";
        public const string ExtraObserverNote =
            "-Q in Extra spotread args is ignored. Pick the observer from the Observer list.";

        private void AddNote(string note)
        {
            Log("Note: " + note);
            if (!_adjustmentNotes.Contains(note))
                _adjustmentNotes.Add(note);
        }

        private bool StartOnce(string args)
        {
            StopInternal();
            LastError = null;
            _lastStartOutput = null;
            _needsResync = false;
            _repositionPending = false;

            var exe = _config.ResolveSpotreadPath(_baseDir);
            if (!File.Exists(exe))
            {
                LastError = "spotread.exe not found at: " + exe;
                Log("ERROR: " + LastError);
                return false;
            }

            Log($"Starting spotread: \"{exe}\" {args}");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? _baseDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.ASCII,
                StandardErrorEncoding = Encoding.ASCII
            };
            psi.EnvironmentVariables["ARGYLL_NOT_INTERACTIVE"] = "1";
            if (ArgyllConfig.TryParseUnlockCode(_config.UnlockCode, out var unlock) && unlock.Length > 0)
            {
                psi.EnvironmentVariables["I1D3_ESCAPE"] = unlock;
                Log("Using the unlock code from the settings.");
            }

            try
            {
                int generation = Interlocked.Increment(ref _generation);
                _exited = false;
                _unsentRequest = false;
                ClearBuffer();
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    LastError = "Failed to start spotread.exe process.";
                    Log("ERROR: " + LastError);
                    return false;
                }
                _process = proc;
                ChildProcessJob.Add(proc);

                _stdoutThread = new Thread(() => ReadStreamLoop(proc.StandardOutput, "OUT", generation)) { IsBackground = true };
                _stderrThread = new Thread(() => ReadStreamLoop(proc.StandardError, "ERR", generation)) { IsBackground = true };
                _stdoutThread.Start();
                _stderrThread.Start();

                if (!WaitUntilReady(_config.TimeoutMs))
                {
                    _lastStartOutput = GetBufferSnapshot();
                    if (string.IsNullOrEmpty(LastError))
                        LastError = "Timed out waiting for instrument to initialize.\nOutput:\n" + _lastStartOutput;
                    Log("ERROR: " + LastError);
                    StopInternal();
                    return false;
                }

                var initOut = GetBufferSnapshot();
                InstrumentSummary = ExtractSummary(initOut);
                Log("Instrument ready. " + InstrumentSummary);
                return true;
            }
            catch (Exception ex)
            {
                LastError = "Exception starting spotread: " + ex.Message;
                Log("ERROR: " + ex);
                StopInternal();
                return false;
            }
        }

        public bool TakeReading(out SpotreadReading reading)
        {
            reading = null;
            lock (_sync)
            {
                if (_cancelled || _disposed)
                {
                    LastError = "Session cancelled.";
                    return false;
                }

                // If previous measurement was aborted (e.g. SetItem_FormClosing Thread.Abort() or Stop_MouseUp)
                // or timed out while spotread was still integrating, drain stale output until spotread returns
                // cleanly to its ready prompt (or restart spotread if drain fails) so readings NEVER shift off-by-1.
                if (_needsResync)
                {
                    Log("Resyncing spotread after previous abort/timeout...");
                    if (!DrainUntilReadyOrRestart())
                    {
                        LastError = "Failed to resync instrument after previous interruption.";
                        Log("ERROR: " + LastError);
                        return false;
                    }
                }

                var proc = _process;
                if (proc == null || proc.HasExited || _exited)
                {
                    Log("spotread exited unexpectedly; attempting restart...");
                    if (!StartLocked())
                        return false;
                    proc = _process;
                }

                // Check if spotread already emitted a calibration prompt right after the last reading
                var existing = GetBufferSnapshot();
                if (IsCalibrationPrompt(existing))
                {
                    Log("Pending calibration prompt detected before reading: " + existing.Trim());
                    if (!AnswerCalibrationPrompt(existing))
                    {
                        LastError = "Calibration cancelled by user.";
                        return false;
                    }
                    if (!WaitUntilReady(_config.TimeoutMs))
                    {
                        _needsResync = true;
                        LastError = "Instrument did not return to ready state after calibration.";
                        return false;
                    }
                }

                bool completedCleanly = false;
                try
                {
                    _needsResync = true; // Armed before writing newline so ThreadAbortException always triggers resync
                    _unsentRequest = true;
                    ClearBuffer();
                    try { }
                    finally
                    {
                        // In a finally block, so a Thread.Abort can't land between sending and recording it.
                        SendLine("");
                        _unsentRequest = false;
                    }

                    var sw = Stopwatch.StartNew();
                    var timeout = ReadingTimeoutMs;
                    while (sw.ElapsedMilliseconds < timeout)
                    {
                        if (_cancelled || _disposed)
                        {
                            LastError = "Measurement cancelled.";
                            return false;
                        }

                        var text = GetBufferSnapshot();
                        var m = XyzRegex.Match(text);
                        if (m.Success)
                        {
                            double rawX = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                            double rawY = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                            double rawZ = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);

                            double scale = (_config.YScale > 0 && !double.IsNaN(_config.YScale)) ? _config.YScale : 1.0;
                            double x = Math.Max(1e-6, rawX * scale);
                            double y = Math.Max(1e-6, rawY * scale);
                            double z = Math.Max(1e-6, rawZ * scale);
                            var observer = _observer2015;

                            // Wait for spotread to print the next ready prompt (or calibration prompt) before clearing _needsResync
                            bool sawPrompt = WaitForPromptTail(3000);
                            if (sawPrompt)
                            {
                                _needsResync = false;
                                completedCleanly = true;
                            }

                            reading = new SpotreadReading
                            {
                                X = x,
                                Y = y,
                                Z = z,
                                RawLine = m.Value,
                                Observer = observer
                            };
                            Log($"Reading XYZ=({x:F4}, {y:F4}, {z:F4}) xy=({reading.ChromaticityX:F4}, {reading.ChromaticityY:F4})" +
                                (observer != null ? $", {observer} observer" : ""));
                            return true;
                        }

                        if (IsCalibrationPrompt(text))
                        {
                            Log("Mid-session calibration prompt detected: " + text.Trim());
                            if (!AnswerCalibrationPrompt(text))
                            {
                                LastError = "Calibration cancelled by user.";
                                return false;
                            }
                            // Let the calibration finish (and the meter be re-aimed), then take this reading again
                            // from the ready prompt rather than failing it.
                            if (!WaitUntilReady(_config.TimeoutMs))
                            {
                                if (string.IsNullOrEmpty(LastError))
                                    LastError = "Instrument did not return to ready state after calibration.";
                                return false;
                            }
                            ClearBuffer();
                            SendLine("");
                            sw.Restart();
                            continue;
                        }

                        // Diffuser (or ColorMunki dial) in the wrong position: ask, then retake the reading. spotread
                        // either waits at "any other key to retry" or, as with an i1Display Pro, is already back at its
                        // ready prompt, where another key would start a reading.
                        bool atRetryPrompt = IsRetryPrompt(text);
                        if (IsWrongPosition(text) && (atRetryPrompt || IsReadyPrompt(text)))
                        {
                            var choice = HandleWrongPosition();
                            if (choice == WrongPositionChoice.Stop)
                            {
                                LastError = "Meter sensor is in the wrong position for " + ModeName(CurrentMode) + " mode.";
                                Log("WARN: " + LastError);
                                // Answer the retry prompt so spotread is back at its ready prompt for the next reading.
                                if (atRetryPrompt)
                                {
                                    ClearBuffer();
                                    SendLine("");
                                }
                                if (!atRetryPrompt || WaitForPromptTail(5000))
                                {
                                    _needsResync = false;
                                    completedCleanly = true;
                                }
                                return false;
                            }

                            if (choice == WrongPositionChoice.Switch)
                            {
                                var from = CurrentMode;
                                var to = SuggestedMode(from);
                                _config.MeasureMode = to;
                                SwitchedToMode = to;
                                AddNote(ModeSwitchNotePrefix + "from " + ModeName(from) + " to " + ModeName(to) + " to match the diffuser.");
                                Log("Restarting spotread in " + ModeName(to) + " mode.");
                                if (!StartLocked())
                                    return false; // StartLocked set LastError
                                proc = _process;
                            }
                            else if (atRetryPrompt)
                            {
                                // Retry: the user moved the meter. Any key but Esc/Q takes spotread back to its ready prompt.
                                ClearBuffer();
                                SendLine("");
                                if (!WaitForReadyPrompt(5000))
                                {
                                    LastError = "The meter didn't return to its ready prompt after the position warning.";
                                    Log("ERROR: " + LastError);
                                    return false;
                                }
                            }

                            _needsResync = true;
                            _unsentRequest = true;
                            ClearBuffer();
                            try { }
                            finally
                            {
                                SendLine("");
                                _unsentRequest = false;
                            }
                            sw.Restart();
                            continue;
                        }

                        // Misread / comms failure / user abort: spotread waits at "any other key to retry".
                        // Answer it so spotread goes back to its ready prompt, then fail this reading quickly;
                        // AutoCal's getValue() already retries up to 3 times.
                        if (IsRetryPrompt(text))
                        {
                            LastError = "Instrument reported a failed reading:\n" + text.Trim();
                            Log("WARN: " + LastError);
                            ClearBuffer();
                            SendLine("");
                            if (WaitForPromptTail(5000))
                            {
                                _needsResync = false;
                                completedCleanly = true;
                            }
                            return false;
                        }

                        // Fast-fail on non-fatal misread where spotread returns directly to ready prompt without Result is XYZ
                        if (IsReadyPrompt(text))
                        {
                            LastError = "Instrument returned to prompt without a valid reading:\n" + text.Trim();
                            Log("WARN: " + LastError);
                            _needsResync = false;
                            completedCleanly = true;
                            return false;
                        }

                        if (HasFatalError(text) || _exited || proc.HasExited)
                        {
                            Thread.Sleep(100);
                            LastError = "spotread error during measurement:\n" + GetBufferSnapshot().Trim();
                            Log("ERROR: " + LastError);
                            return false;
                        }

                        _dataSignal.WaitOne(100);
                    }

                    LastError = "Measurement timed out after " + timeout + " ms.\nOutput:\n" + GetBufferSnapshot();
                    Log("ERROR: " + LastError);
                    return false;
                }
                catch (ThreadAbortException)
                {
                    _needsResync = true;
                    Log("TakeReading aborted via ThreadAbortException; marked session for resync.");
                    throw;
                }
                catch (Exception ex)
                {
                    _needsResync = true;
                    LastError = "Exception taking measurement: " + ex.Message;
                    Log("ERROR: " + ex);
                    return false;
                }
                finally
                {
                    if (!completedCleanly)
                        _needsResync = true;
                }
            }
        }

        private bool DrainUntilReadyOrRestart()
        {
            var proc = _process;
            if (proc == null || proc.HasExited || _exited)
                return StartLocked();

            if (_unsentRequest)
            {
                // The last reading stopped before asking spotread for anything: it is still at its ready prompt.
                Log("Previous reading stopped before it was requested; spotread is still ready.");
                _unsentRequest = false;
                _needsResync = false;
                return true;
            }

            // Wait up to 15s for the interrupted in-flight reading to finish and return to the ready prompt
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 15000)
            {
                if (_cancelled || _disposed) return false;
                var text = GetBufferSnapshot();
                if (IsReadyPrompt(text))
                {
                    Log("Resync drain succeeded (discarded stale output).");
                    ClearBuffer();
                    _needsResync = false;
                    return true;
                }
                if (IsCalibrationPrompt(text))
                {
                    // Leave calibration prompt intact for TakeReading's prompt handler
                    _needsResync = false;
                    return true;
                }
                if (IsRetryPrompt(text))
                {
                    // The interrupted reading failed; answer the retry prompt to get back to the ready prompt
                    ClearBuffer();
                    SendLine("");
                    continue;
                }
                if (_exited || proc.HasExited)
                    break;
                _dataSignal.WaitOne(100);
            }

            Log("Resync drain timed out; restarting spotread.exe cleanly.");
            return StartLocked();
        }

        private bool WaitUntilReady(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            var deadline = Math.Max(10000, timeoutMs);

            while (sw.ElapsedMilliseconds < deadline)
            {
                if (_cancelled || _disposed)
                {
                    LastError = "Cancelled.";
                    return false;
                }

                var text = GetBufferSnapshot();

                if (IsReadyPrompt(text))
                {
                    if (!ConfirmRepositionIfNeeded())
                    {
                        LastError = "Measurement was cancelled after instrument calibration.";
                        return false;
                    }
                    return true;
                }

                if (IsCalibrationPrompt(text))
                {
                    Log("Calibration prompt: " + text.Trim());
                    if (!AnswerCalibrationPrompt(text))
                    {
                        LastError = "Instrument calibration was cancelled by the user.";
                        return false;
                    }
                    sw.Restart();
                    continue;
                }

                if (HasFatalError(text) || _exited || (_process != null && _process.HasExited))
                {
                    Thread.Sleep(150);
                    LastError = "spotread failed to initialize:\n" + GetBufferSnapshot().Trim();
                    return false;
                }

                _dataSignal.WaitOne(100);
            }

            return false;
        }

        private bool WaitForPromptTail(int maxMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxMs)
            {
                if (_cancelled || _disposed) return false;
                var text = GetBufferSnapshot();
                if (IsReadyPrompt(text) || IsCalibrationPrompt(text))
                    return true;
                if (_exited || (_process != null && _process.HasExited))
                    return false;
                _dataSignal.WaitOne(50);
            }
            return false;
        }

        private static bool IsReadyPrompt(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("take a reading", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("any other key to measure", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// spotread's prompt after a misread, a communication failure or a user abort
        /// ("Hit Esc or Q to give up, any other key to retry:"). Any key other than Esc/Q goes back to the ready prompt.
        /// </summary>
        private static bool IsRetryPrompt(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("any other key to retry", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsCalibrationPrompt(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (IsReadyPrompt(text) || IsRetryPrompt(text)) return false;

            // Every step of Argyll's inst_handle_calibrate() ends with this line, whatever the meter asks for
            // ("Place the instrument on its reflective white reference", "Place cap on the instrument", ...).
            if (text.IndexOf("and then hit any key to continue", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            bool hasCalWord =
                text.IndexOf("calibrat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("white tile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("reference", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("light trap", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("dark", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("sensor cover", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (text.IndexOf("ambient", StringComparison.OrdinalIgnoreCase) >= 0 && text.IndexOf("position", StringComparison.OrdinalIgnoreCase) >= 0);

            bool hasKeyPrompt =
                text.IndexOf("hit any key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("to continue", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("to abort", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("press", StringComparison.OrdinalIgnoreCase) >= 0;

            return hasCalWord && hasKeyPrompt;
        }

        /// <summary>
        /// Shows spotread's calibration instructions and answers the prompt. Remembers whether the user had to
        /// move the meter (onto its white tile, cap or calibration position) so it can be re-aimed before measuring.
        /// </summary>
        private bool AnswerCalibrationPrompt(string text)
        {
            if (!_calibrationPromptCallback(CleanPromptText(text)))
            {
                CalibrationCanceled = true;
                try { SendLine("Q"); } catch { }
                return false;
            }
            if (NeedsMeterMoved(text))
                _repositionPending = true;
            ClearBuffer();
            SendLine("");
            return true;
        }

        private bool ConfirmRepositionIfNeeded()
        {
            if (!_repositionPending) return true;
            _repositionPending = false;
            Log("Calibration done; asking the user to aim the meter at the screen again.");
            if (_repositionPromptCallback()) return true;
            CalibrationCanceled = true;
            return false;
        }

        internal static bool NeedsMeterMoved(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var word in new[] { "tile", "position", "place", "cap", "cover" })
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        private static bool HasFatalError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("Diagnostic: No instrument", StringComparison.OrdinalIgnoreCase) >= 0
                // Options the meter can't do; StartLocked retries without them
                || text.IndexOf("Need telephoto spot capability", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("doesn't have Colorimeter", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Failed to locate display type", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Error -", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("spotread: Error", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("failed to open", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Unknown or inappropriate", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string CleanPromptText(string raw)
        {
            var lines = raw.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            foreach (var l in lines)
            {
                var t = l.Trim();
                if (t.Length > 0) sb.AppendLine(t);
            }
            return sb.ToString().Trim();
        }

        private static string ExtractSummary(string text)
        {
            var lines = text.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var l in lines)
            {
                if (l.IndexOf("Instrument", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("Connected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("Serial", StringComparison.OrdinalIgnoreCase) >= 0)
                    return l.Trim();
            }
            return lines.Length > 0 ? lines[0].Trim() : "";
        }

        // ---------- the meter's sensor in the wrong position ----------

        /// <summary>How the note about a mode switch the user just picked starts.</summary>
        internal const string ModeSwitchNotePrefix = "Switched Reading mode ";

        /// <summary>Shown on Connect Meter when Reading mode is Ambient: how to place the meter.</summary>
        public const string AmbientAimInstruction = "Ambient is set up. Point the meter at the projector";

        /// <summary>Goes below <see cref="AmbientAimInstruction"/>. Only confirms what's known to be right.</summary>
        internal static string AmbientAimDetails(bool diffuserOn, bool gamma)
        {
            var confirmed = diffuserOn && gamma ? "The diffuser is on and Calibration Type is Gamma.\n\n"
                : diffuserOn ? "The diffuser is on.\n\n"
                : gamma ? "Calibration Type is Gamma.\n\n"
                : "";
            return confirmed + "Put the meter at the screen, facing the lens. AutoCal's next page says to face the screen, " +
                   "but that's not for Ambient.";
        }

        /// <summary>spotread's "Spot read failed due to the sensor being in the wrong position".</summary>
        internal static bool IsWrongPosition(string text) =>
            !string.IsNullOrEmpty(text) && text.IndexOf("wrong position", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The reading mode this session uses: "p", "e" or "a".</summary>
        private string CurrentMode
        {
            get
            {
                var m = (_config.MeasureMode ?? "p").Trim().ToLowerInvariant();
                return m == "a" || m == "e" ? m : "p";
            }
        }

        /// <summary>The mode that matches the diffuser when <paramref name="mode"/> doesn't: Ambient, or back to Projector.</summary>
        internal static string SuggestedMode(string mode) => mode == "a" ? "p" : "a";

        internal static string ModeName(string mode)
        {
            switch (mode)
            {
                case "a": return "Ambient";
                case "e": return "Display";
                default: return "Projector";
            }
        }

        /// <summary>
        /// What to show when a reading fails on the meter's position. Ambient isn't offered when the calibration
        /// includes Color (<paramref name="colorStage"/>), since Color needs the screen.
        /// </summary>
        /// <param name="environment">AutoCal 13's Environment Setting, which needs Ambient.</param>
        internal static WrongPositionPrompt BuildWrongPositionPrompt(string meterName, string mode, bool colorStage,
            bool environment)
        {
            if (!MeterKinds.HasDiffuser(meterName))
            {
                return new WrongPositionPrompt
                {
                    Title = "Meter in the Wrong Position",
                    Instruction = "Set the meter to its " + ModeName(mode) + " position",
                    Details = "On a ColorMunki, turn the dial."
                };
            }

            if (environment)
            {
                return mode == "a"
                    ? new WrongPositionPrompt
                    {
                        Title = "Diffuser Isn't Covering the Sensor",
                        Instruction = "Cover the sensor with the diffuser",
                        Details = "Environment Setting measures the projector's light through it."
                    }
                    : new WrongPositionPrompt
                    {
                        Title = "Diffuser Is Covering the Sensor",
                        Instruction = "Switch to Ambient",
                        Details = "Environment Setting measures the projector's light through the diffuser, so leave it on.",
                        SwitchMode = "a"
                    };
            }

            if (mode == "a")
            {
                return new WrongPositionPrompt
                {
                    Title = "Diffuser Isn't Covering the Sensor",
                    Instruction = "Cover the sensor with the diffuser",
                    Details = "Ambient measures through the diffuser. To measure the screen instead, switch to Projector.",
                    SwitchMode = "p"
                };
            }

            if (colorStage)
            {
                return new WrongPositionPrompt
                {
                    Title = "Diffuser Is Covering the Sensor",
                    Instruction = "Move the diffuser off the sensor",
                    Details = "Color calibration has to measure the screen, so it won't work through the diffuser."
                };
            }

            return new WrongPositionPrompt
            {
                Title = "Diffuser Is Covering the Sensor",
                Instruction = "Move the diffuser off the sensor",
                Details = "Or, to measure through the diffuser, switch to Ambient. Ambient is only for Gamma calibration.",
                SwitchMode = "a"
            };
        }

        /// <summary>
        /// Takes one reading to find out whether the diffuser matches the reading mode, asking the user if it doesn't.
        /// False if they canceled, or if spotread wouldn't start in the mode they switched to (then
        /// <paramref name="error"/> says why). The reading itself isn't used, and one that fails for another reason is
        /// left for the calibration to report. Only for meters whose diffuser spotread can tell apart.
        /// </summary>
        public bool CheckPosition(out string error)
        {
            error = null;
            if (!MeterKinds.HasDiffuser(_config.MeterName)) return true;
            var before = _wrongPositionStoppedUtc;
            if (TakeReading(out _))
            {
                PositionConfirmed = true;
                return true;
            }
            if (_wrongPositionStoppedUtc != before) return false;
            if (SwitchedToMode != null && (_process == null || _process.HasExited))
            {
                error = LastError ?? "";
                return false;
            }
            return true;
        }

        private WrongPositionChoice HandleWrongPosition()
        {
            // AutoCal retries a failed reading a few times: after a Stop, fail those without asking again.
            if (DateTime.UtcNow - _wrongPositionStoppedUtc < TimeSpan.FromSeconds(20))
            {
                Log("Meter still in the wrong position just after Stop; failing the reading without asking again.");
                return WrongPositionChoice.Stop;
            }

            var prompt = BuildWrongPositionPrompt(_config.MeterName, CurrentMode, AutoCalRunsColorStage(),
                AutoCalMeasuresEnvironment());
            Log("Meter in the wrong position for " + ModeName(CurrentMode) + " mode; asking the user.");
            var choice = _wrongPositionCallback(prompt);
            if (choice == WrongPositionChoice.Switch && prompt.SwitchMode == null)
                choice = WrongPositionChoice.Retry;
            Log(_cancelled ? "Wrong position: stopped before the user answered." : "Wrong position: user chose " + choice + ".");
            if (choice == WrongPositionChoice.Stop)
                _wrongPositionStoppedUtc = DateTime.UtcNow;
            return choice;
        }

        /// <summary>
        /// True in AutoCal 13's Environment Setting (focusForm 4), which measures the projector's light with the
        /// diffuser on and has nothing to do with Calibration Type. AutoCal 14 doesn't have it.
        /// </summary>
        internal static bool AutoCalMeasuresEnvironment()
        {
            try { return ArgyllBridge.ReadAutoCalField("focusForm") is int form && form == 4; }
            catch { return false; }
        }

        /// <summary>True when AutoCal's Calibration Type includes Color and it's used for what's being measured.</summary>
        internal static bool AutoCalRunsColorStage()
        {
            if (AutoCalMeasuresEnvironment()) return false;
            try { return ArgyllBridge.ReadAutoCalField("swColor") is bool color && color; }
            catch { return false; }
        }

        private bool WaitForReadyPrompt(int maxMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxMs)
            {
                if (_cancelled || _disposed) return false;
                if (IsReadyPrompt(GetBufferSnapshot())) return true;
                if (_exited || (_process != null && _process.HasExited)) return false;
                _dataSignal.WaitOne(50);
            }
            return false;
        }

        private WrongPositionChoice DefaultWrongPositionPrompt(WrongPositionPrompt prompt)
        {
            var buttons = prompt.SwitchMode != null
                ? new[] { "Try Again", "Switch to " + ModeName(prompt.SwitchMode), "Cancel" }
                : new[] { "Try Again", "Cancel" };
            int i = Prompt.ShowIn(_prompts, null, prompt.Title, prompt.Instruction, prompt.Details, PromptIcon.Warning, 0, buttons);
            if (i == 0) return WrongPositionChoice.Retry;
            if (i == 1 && prompt.SwitchMode != null) return WrongPositionChoice.Switch;
            return WrongPositionChoice.Stop;
        }

        /// <summary>
        /// spotread's instructions for calibrating the meter, as a dialog: what to do first ("Place the instrument on its
        /// reflective white reference"), without spotread's keyboard prompts.
        /// </summary>
        private bool DefaultCalibrationPrompt(string message)
        {
            SplitCalibrationText(message, out var instruction, out var details);
            return Prompt.ShowIn(_prompts, null, "Calibrate the Meter", instruction, details, PromptIcon.None, 0, "Calibrate", "Cancel") == 0;
        }

        /// <summary>Turns spotread's calibration prompt into an instruction and optional detail, dropping its key prompts.</summary>
        internal static void SplitCalibrationText(string message, out string instruction, out string details)
        {
            var text = Regex.Replace(message ?? "", @"\s+", " ");
            foreach (var p in new[]
            {
                @",?\s*and then hit any key to continue", @",?\s*or hit Esc or Q to (abort|give up)(,?\s*or S to skip)?",
                @"hit any key to retry,?\s*or Esc or Q to abort", @"hit any key to continue", @"Hit Esc or Q to (abort|give up)",
                @"press any key to continue"
            })
                text = Regex.Replace(text, p, "", RegexOptions.IgnoreCase);
            text = text.Trim().TrimEnd(':', ',', '.', ' ');
            if (text.Length == 0)
            {
                instruction = "Get the meter ready to calibrate";
                details = null;
                return;
            }
            int i = text.IndexOf(". ", StringComparison.Ordinal);
            instruction = (i < 0 ? text : text.Substring(0, i)).TrimEnd('.', ',');
            details = i < 0 ? null : text.Substring(i + 2).Trim();
            if (instruction.Length > 0)
                instruction = char.ToUpperInvariant(instruction[0]) + instruction.Substring(1);
            if (!string.IsNullOrEmpty(details) && !details.EndsWith("."))
                details += ".";
        }

        private bool DefaultRepositionPrompt() =>
            Prompt.ShowIn(_prompts, null, "Meter Calibrated", "Aim the meter at the screen again",
                "Put it back where it measures, then continue.", PromptIcon.None, 0, "Continue", "Cancel") == 0;

        /// <summary>
        /// How long one reading may take. Spectrometers (JETI, i1Pro) integrate for a long time on near-black patches,
        /// so they get at least 90 s; a timed-out reading costs a resync and AutoCal gives up after three.
        /// </summary>
        private int ReadingTimeoutMs =>
            MeterKinds.Classify(_config.MeterName) == MeterKind.Spectrometer
                ? Math.Max(90000, _config.TimeoutMs)
                : Math.Max(5000, _config.TimeoutMs);

        private void SendLine(string text)
        {
            var p = _process;
            if (p == null || p.HasExited) return;
            p.StandardInput.Write(text + "\n");
            p.StandardInput.Flush();
        }

        private void ReadStreamLoop(StreamReader reader, string tag, int generation)
        {
            // Read the pipe itself: when more than the buffer arrives at once, StreamReader.Read holds back the rest until
            // spotread prints something else. The end of its prompt never showed up, and the reading stalled.
            var stream = reader.BaseStream;
            var decoder = reader.CurrentEncoding.GetDecoder();
            var bytes = new byte[4096];
            var buf = new char[reader.CurrentEncoding.GetMaxCharCount(bytes.Length)];
            try
            {
                while (true)
                {
                    int read = stream.Read(bytes, 0, bytes.Length);
                    if (read <= 0) break;
                    int n = decoder.GetChars(bytes, 0, read, buf, 0);
                    if (n == 0) continue;
                    var chunk = new string(buf, 0, n);
                    lock (_bufLock)
                    {
                        if (generation != _generation) break; // an earlier spotread's output, after a restart
                        _buffer.Append(chunk);
                    }
                    _dataSignal.Set();
                }
            }
            catch
            {
                // Process closed
            }
            finally
            {
                if (tag == "OUT" && generation == _generation)
                    _exited = true;
                try { _dataSignal.Set(); } catch { }
            }
        }

        private void ClearBuffer()
        {
            lock (_bufLock)
            {
                _buffer.Length = 0;
            }
        }

        private string GetBufferSnapshot()
        {
            lock (_bufLock)
            {
                return _buffer.ToString();
            }
        }

        public static List<DetectedMeter> DetectDevices(string spotreadExePath, out string rawOutput)
        {
            var list = new List<DetectedMeter>();
            rawOutput = "";

            if (string.IsNullOrWhiteSpace(spotreadExePath) || !File.Exists(spotreadExePath))
            {
                rawOutput = "spotread.exe not found.";
                return list;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = spotreadExePath,
                    Arguments = "-?",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["ARGYLL_NOT_INTERACTIVE"] = "1";

                using (var p = Process.Start(psi))
                {
                    var stdoutTask = p.StandardOutput.ReadToEndAsync();
                    var stderrTask = p.StandardError.ReadToEndAsync();
                    // JETI and Klein are serial meters: spotread probes each COM port at several baud rates
                    // before printing the list, which can take a while on PCs with many (e.g. Bluetooth) ports.
                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch { }
                        p.WaitForExit(1000);
                    }
                    rawOutput = (stdoutTask.Wait(2000) ? stdoutTask.Result : "") + "\n" +
                                (stderrTask.Wait(2000) ? stderrTask.Result : "");
                }

                int idx = rawOutput.IndexOf("-c listno", StringComparison.OrdinalIgnoreCase);
                string section = idx >= 0 ? rawOutput.Substring(idx) : rawOutput;

                // Stop at the next CLI option line (e.g., "\n -t ...") rather than matching "-t" inside a device name
                var endMatch = NextOptionLineRegex.Match(section, Math.Min(section.Length, 10));
                if (endMatch.Success)
                    section = section.Substring(0, endMatch.Index);

                foreach (Match m in PortRegex.Matches(section))
                {
                    if (int.TryParse(m.Groups[1].Value, out int port))
                    {
                        list.Add(new DetectedMeter
                        {
                            PortIndex = port,
                            Description = m.Groups[2].Value.Trim()
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                rawOutput = "Error running spotread -?: " + ex.Message;
            }

            return list;
        }

        private void StopInternal()
        {
            var p = _process;
            _process = null;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        try
                        {
                            p.StandardInput.Write("Q\n");
                            p.StandardInput.Flush();
                        }
                        catch { }
                        if (!p.WaitForExit(1500))
                        {
                            try { p.Kill(); } catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ForceStop();
            lock (_sync)
            {
                StopInternal();
            }
            try { _dataSignal.Dispose(); } catch { }
        }

        private void Log(string msg)
        {
            if (!_config.EnableLog) return;
            try
            {
                var logDir = ArgyllConfig.GetUserDataDir();
                Directory.CreateDirectory(logDir);
                var logPath = Path.Combine(logDir, "argyll_bridge.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
