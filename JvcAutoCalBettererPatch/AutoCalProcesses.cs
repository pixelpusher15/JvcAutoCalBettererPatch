using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace JvcAutoCalBettererPatch
{
    /// <summary>
    /// Finds running AutoCal instances, including the "hidden" kind: AutoCal hides its main menu while another
    /// screen is open, and none of those screens show it again when closed with the title-bar X, so AutoCal keeps
    /// running with no window at all. Such an instance can still be closed normally through its hidden main menu.
    /// </summary>
    internal static class AutoCalProcesses
    {
        private const string MainWindowTitle = "Projector Calibration Software";
        private const uint WM_CLOSE = 0x0010;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint PROCESS_TERMINATE = 0x0001;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint STILL_ACTIVE = 259;
        private const int ERROR_ACCESS_DENIED = 5;

        /// <summary>An AutoCal younger than this may simply not have shown its window yet.</summary>
        private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(20);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr h, out uint exitCode);

        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

        /// <summary>Every running AutoCal this patcher supports (13 and 14 share the main window title).</summary>
        public static Process[] GetAutoCal() =>
            StillRunning(AutoCalTarget.All.SelectMany(t => Process.GetProcessesByName(t.ProcessName)));

        public static Process[] GetSpotread() => StillRunning(Process.GetProcessesByName("spotread"));

        /// <summary>
        /// Drops processes that have already exited (AutoCal takes a moment to disconnect and quit). Uses only the
        /// limited access Windows grants even for a process running as Administrator, where Process.HasExited throws.
        /// </summary>
        private static Process[] StillRunning(IEnumerable<Process> processes)
        {
            var list = new List<Process>();
            foreach (var p in processes)
            {
                if (IsRunning(p)) list.Add(p);
                else p.Dispose();
            }
            return list.ToArray();
        }

        private static bool IsRunning(Process p)
        {
            var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero)
            {
                // Access denied: it exists but belongs to someone this patcher can't query, so treat it as running.
                // Anything else (the ID no longer exists) means it exited after the process list was taken.
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            }
            try
            {
                return !GetExitCodeProcess(h, out uint code) || code == STILL_ACTIVE;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        /// <summary>True when the process is younger than <see cref="StartupGrace"/>: it may still be opening its window.</summary>
        public static bool IsStarting(Process p)
        {
            var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero) return false;
            try
            {
                if (!GetProcessTimes(h, out long created, out _, out _, out _)) return false;
                return DateTime.UtcNow - DateTime.FromFileTimeUtc(created) < StartupGrace;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        /// <summary>
        /// False when this patcher may not close or end the process: it runs as Administrator (or as another user)
        /// and the patcher does not. Windows then also drops the WM_CLOSE posted to its window.
        /// </summary>
        public static bool CanControl(Process p)
        {
            var h = OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero)
                return Marshal.GetLastWin32Error() != ERROR_ACCESS_DENIED; // otherwise it has just exited: nothing to stop
            CloseHandle(h);
            return true;
        }

        /// <summary>True when the process has no visible top-level window (AutoCal left running in the background).</summary>
        public static bool IsHidden(Process p)
        {
            try
            {
                // Window enumeration needs no access to the process, so this also works for an elevated AutoCal.
                foreach (var h in TopLevelWindows(p.Id))
                    if (IsWindowVisible(h)) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void DisposeAll(IEnumerable<Process> processes)
        {
            foreach (var p in processes) p.Dispose();
        }

        /// <summary>
        /// Asks a hidden AutoCal to close the way its own window would: WM_CLOSE to its hidden main menu, which runs
        /// AutoCal's shutdown (saves its settings, disconnects the projector and meter). Waits for it to exit.
        /// </summary>
        public static bool CloseGracefully(Process p, int timeoutMs)
        {
            try
            {
                if (p.HasExited) return true;
                foreach (var h in TopLevelWindows(p.Id))
                {
                    var sb = new StringBuilder(256);
                    GetWindowText(h, sb, sb.Capacity);
                    if (sb.ToString().StartsWith(MainWindowTitle, StringComparison.Ordinal))
                        PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                return p.WaitForExit(timeoutMs);
            }
            catch
            {
                return false;
            }
        }

        public static bool ForceQuit(Process p, int timeoutMs)
        {
            try
            {
                if (p.HasExited) return true;
                p.Kill();
                return p.WaitForExit(timeoutMs);
            }
            catch
            {
                return false;
            }
        }

        private static List<IntPtr> TopLevelWindows(int pid)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint owner);
                if (owner == (uint)pid) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }
    }
}
