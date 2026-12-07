using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace JvcAutoCalBettererPatch
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);
        private const int ATTACH_PARENT_PROCESS = -1;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length >= 2)
            {
                if (string.Equals(args[0], "--patch", StringComparison.OrdinalIgnoreCase))
                {
                    AttachConsole(ATTACH_PARENT_PROCESS);
                    var dir = args[1];
                    bool enableWin = true, enableArgyll = true, skipDownload = false;
                    foreach (var a in args)
                    {
                        if (string.Equals(a, "--no-windows", StringComparison.OrdinalIgnoreCase)) enableWin = false;
                        if (string.Equals(a, "--no-argyll", StringComparison.OrdinalIgnoreCase)) enableArgyll = false;
                        if (string.Equals(a, "--skip-download", StringComparison.OrdinalIgnoreCase)) skipDownload = true;
                    }

                    if (enableArgyll && !skipDownload)
                    {
                        try
                        {
                            var prog = new Progress<DownloadProgressInfo>(p =>
                            {
                                if (p.LogLine) Console.WriteLine("[DL] " + p.Status);
                            });
                            ArgyllDownloader.EnsureArgyllInstalledAsync(
                                Path.Combine(dir, "ArgyllCMS"), forceDownload: false, prog, CancellationToken.None)
                                .GetAwaiter().GetResult();
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("[ERROR] ArgyllCMS download failed: " + ex.Message);
                            return 1;
                        }
                    }

                    var report = AutoCalPatcher.Apply(new PatchOptions
                    {
                        AutoCalDir = dir,
                        EnableScorpioWindows = enableWin,
                        UnlockWindowsAllModes = enableWin,
                        EnableArgyllCms = enableArgyll
                    });

                    foreach (var s in report.Steps) Console.WriteLine("[OK] " + s);
                    if (!report.Success)
                    {
                        Console.Error.WriteLine("[ERROR] " + report.Error);
                        return 1;
                    }
                    return 0;
                }
                if (string.Equals(args[0], "--restore", StringComparison.OrdinalIgnoreCase))
                {
                    AttachConsole(ATTACH_PARENT_PROCESS);
                    var report = AutoCalPatcher.RestoreOriginals(args[1]);
                    foreach (var s in report.Steps) Console.WriteLine("[OK] " + s);
                    if (!report.Success)
                    {
                        Console.Error.WriteLine("[ERROR] " + report.Error);
                        return 1;
                    }
                    return 0;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string initialDir = (args != null && args.Length >= 1 && Directory.Exists(args[0]))
                ? args[0]
                : null;

            // The window's checkbox choices, carried over when it relaunches itself as Administrator.
            bool windows = true, allModes = true, argyll = true;
            foreach (var a in args ?? new string[0])
            {
                if (string.Equals(a, "--no-windows", StringComparison.OrdinalIgnoreCase)) windows = false;
                if (string.Equals(a, "--no-all-modes", StringComparison.OrdinalIgnoreCase)) allModes = false;
                if (string.Equals(a, "--no-argyll", StringComparison.OrdinalIgnoreCase)) argyll = false;
            }

            Application.Run(new MainForm(initialDir, windows, allModes, argyll));
            return 0;
        }
    }
}
