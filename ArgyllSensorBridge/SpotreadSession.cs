using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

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
        private bool _disposed;

        public string LastError { get; private set; }
        public string InstrumentSummary { get; private set; }

        public SpotreadSession(ArgyllConfig config, string baseDir = null, Func<string, bool> calibrationPromptCallback = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _baseDir = baseDir ?? ArgyllConfig.GetInstallDir();
            _calibrationPromptCallback = calibrationPromptCallback ?? DefaultCalibrationPrompt;
        }

        /// <summary>
        /// Immediately kills any running spotread.exe and signals waiters without acquiring _sync,
        /// so calling CloseDevice() from the UI thread never blocks waiting for a slow reading.
        /// </summary>
        public void ForceStop()
        {
            _cancelled = true;
            _needsResync = true;
            var p = _process;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                        p.Kill();
                }
                catch { }
            }
            try { _dataSignal.Set(); } catch { }
        }

        public bool Start()
        {
            lock (_sync)
            {
                _cancelled = false;
                return StartLocked();
            }
        }

        private bool StartLocked()
        {
            StopInternal();
            LastError = null;
            _needsResync = false;

            var exe = _config.ResolveSpotreadPath(_baseDir);
            if (!File.Exists(exe))
            {
                LastError = "spotread.exe not found at: " + exe;
                Log("ERROR: " + LastError);
                return false;
            }

            var args = _config.BuildSpotreadArgs(_baseDir);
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

            try
            {
                _exited = false;
                ClearBuffer();
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    LastError = "Failed to start spotread.exe process.";
                    Log("ERROR: " + LastError);
                    return false;
                }
                _process = proc;

                _stdoutThread = new Thread(() => ReadStreamLoop(proc.StandardOutput, "OUT")) { IsBackground = true };
                _stderrThread = new Thread(() => ReadStreamLoop(proc.StandardError, "ERR")) { IsBackground = true };
                _stdoutThread.Start();
                _stderrThread.Start();

                if (!WaitUntilReady(_config.TimeoutMs))
                {
                    if (string.IsNullOrEmpty(LastError))
                        LastError = "Timed out waiting for instrument to initialize.\nOutput:\n" + GetBufferSnapshot();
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
                    if (!_calibrationPromptCallback(CleanPromptText(existing)))
                    {
                        LastError = "Calibration cancelled by user.";
                        try { SendLine("Q"); } catch { }
                        return false;
                    }
                    ClearBuffer();
                    SendLine("");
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
                    ClearBuffer();
                    SendLine("");

                    var sw = Stopwatch.StartNew();
                    var timeout = Math.Max(5000, _config.TimeoutMs);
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
                                RawLine = m.Value
                            };
                            Log($"Reading XYZ=({x:F4}, {y:F4}, {z:F4}) xy=({reading.ChromaticityX:F4}, {reading.ChromaticityY:F4})");
                            return true;
                        }

                        if (IsCalibrationPrompt(text))
                        {
                            Log("Mid-session calibration prompt detected: " + text.Trim());
                            if (!_calibrationPromptCallback(CleanPromptText(text)))
                            {
                                LastError = "Calibration cancelled by user.";
                                try { SendLine("Q"); } catch { }
                                return false;
                            }
                            ClearBuffer();
                            SendLine("");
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
                    return true;

                if (IsCalibrationPrompt(text))
                {
                    Log("Initial calibration prompt: " + text.Trim());
                    if (!_calibrationPromptCallback(CleanPromptText(text)))
                    {
                        LastError = "Instrument calibration was cancelled by the user.";
                        try { SendLine("Q"); } catch { }
                        return false;
                    }
                    ClearBuffer();
                    SendLine("");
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

            bool hasCalWord =
                text.IndexOf("calibrat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("white tile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("reference tile", StringComparison.OrdinalIgnoreCase) >= 0 ||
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

        private static bool HasFatalError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("Diagnostic: No instrument", StringComparison.OrdinalIgnoreCase) >= 0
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

        private static bool DefaultCalibrationPrompt(string message)
        {
            var result = MessageBox.Show(
                message + "\n\nClick OK when ready to calibrate, or Cancel to abort.",
                "ArgyllCMS Instrument Calibration",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Information);
            return result == DialogResult.OK;
        }

        private void SendLine(string text)
        {
            var p = _process;
            if (p == null || p.HasExited) return;
            p.StandardInput.Write(text + "\n");
            p.StandardInput.Flush();
        }

        private void ReadStreamLoop(StreamReader reader, string tag)
        {
            var buf = new char[512];
            try
            {
                while (true)
                {
                    int n = reader.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    var chunk = new string(buf, 0, n);
                    lock (_bufLock)
                    {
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
                if (tag == "OUT")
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
                    if (!p.WaitForExit(8000))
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
