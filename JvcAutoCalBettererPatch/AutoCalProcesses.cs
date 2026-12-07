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

        /// <summary>Every running AutoCal this patcher supports (13 and 14 share the main window title).</summary>
        public static Process[] GetAutoCal() =>
            AutoCalTarget.All.SelectMany(t => Process.GetProcessesByName(t.ProcessName)).ToArray();

        public static Process[] GetSpotread() => Process.GetProcessesByName("spotread");

        /// <summary>True when the process has no visible top-level window (AutoCal left running in the background).</summary>
        public static bool IsHidden(Process p)
        {
            try
            {
                if (p.HasExited) return false;
                bool anyVisible = false;
                foreach (var h in TopLevelWindows(p.Id))
                    if (IsWindowVisible(h)) { anyVisible = true; break; }
                return !anyVisible;
            }
            catch
            {
                return false;
            }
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
