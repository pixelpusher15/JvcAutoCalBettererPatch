using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace JvcAutoCalBettererPatch
{
    public sealed class DownloadProgressInfo
    {
        public string Status { get; set; }
        public int Percent { get; set; }
        public bool LogLine { get; set; } = true;
    }

    public static class ArgyllDownloader
    {
        private const string DownloadPageUrl = "https://www.argyllcms.com/downloadwin.html";
        private const string FallbackWin64ZipUrl = "https://www.argyllcms.com/Argyll_V3.5.0_win64_exe.zip";
        private const string FallbackWin32ZipUrl = "https://www.argyllcms.com/Argyll_V3.5.0_win32_exe.zip";

        private static readonly Regex Win64ZipRegex = new Regex(
            @"href\s*=\s*[""']([^""']*Argyll_V[\d\.]+_win64_exe\.zip)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex Win32ZipRegex = new Regex(
            @"href\s*=\s*[""']([^""']*Argyll_V[\d\.]+_win32_exe\.zip)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static async Task<string> EnsureArgyllInstalledAsync(
            string targetArgyllDir,
            bool forceDownload,
            IProgress<DownloadProgressInfo> progress,
            CancellationToken ct)
        {
            var targetSpotread = Path.Combine(targetArgyllDir, "spotread.exe");
            if (!forceDownload && File.Exists(targetSpotread))
            {
                progress?.Report(new DownloadProgressInfo { Status = "ArgyllCMS already installed.", Percent = 100 });
                return targetSpotread;
            }

            var bundledDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ArgyllCMS");
            var bundledSpotread = Path.Combine(bundledDir, "spotread.exe");
            if (!forceDownload && File.Exists(bundledSpotread))
            {
                progress?.Report(new DownloadProgressInfo { Status = "Copying bundled ArgyllCMS...", Percent = 50 });
                Directory.CreateDirectory(targetArgyllDir);
                CopyDirectory(bundledDir, targetArgyllDir);
                progress?.Report(new DownloadProgressInfo { Status = "Copied bundled ArgyllCMS.", Percent = 100 });
                return targetSpotread;
            }

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string tempZip = null;

            try
            {
                using (var http = new HttpClient())
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("JvcAutoCalBettererPatch/1.0");
                    http.Timeout = TimeSpan.FromMinutes(5);

                    progress?.Report(new DownloadProgressInfo { Status = "Checking latest ArgyllCMS release on argyllcms.com...", Percent = 5 });
                    string zipUrl = Environment.Is64BitOperatingSystem ? FallbackWin64ZipUrl : FallbackWin32ZipUrl;
                    try
                    {
                        var html = await http.GetStringAsync(DownloadPageUrl).ConfigureAwait(false);
                        var rx = Environment.Is64BitOperatingSystem ? Win64ZipRegex : Win32ZipRegex;
                        var m = rx.Match(html);
                        if (m.Success)
                        {
                            var href = m.Groups[1].Value;
                            zipUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                ? href
                                : new Uri(new Uri(DownloadPageUrl), href).AbsoluteUri;
                        }
                    }
                    catch
                    {
                        // Use fallback URL
                    }

                    var zipFileName = Path.GetFileName(new Uri(zipUrl).LocalPath);
                    tempZip = Path.Combine(Path.GetTempPath(), "JvcAutoCalBettererPatch_" + Guid.NewGuid().ToString("N") + "_" + zipFileName);

                    progress?.Report(new DownloadProgressInfo { Status = $"Downloading {zipFileName}...", Percent = 10 });

                    using (var resp = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        var totalBytes = resp.Content.Headers.ContentLength ?? -1L;

                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            var buf = new byte[81920];
                            long readTotal = 0;
                            int lastReportedPct = 10;
                            int lastLoggedBucket = 0;
                            var sw = Stopwatch.StartNew();
                            int read;
                            while ((read = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, read, ct).ConfigureAwait(false);
                                readTotal += read;
                                if (totalBytes > 0)
                                {
                                    int pct = 10 + (int)(readTotal * 75 / totalBytes);
                                    int dlPct = (int)(readTotal * 100 / totalBytes);
                                    int bucket = dlPct / 20; // Log every 20% milestone instead of every chunk
                                    bool shouldLog = bucket > lastLoggedBucket;
                                    if (shouldLog || (pct != lastReportedPct && sw.ElapsedMilliseconds >= 250))
                                    {
                                        lastReportedPct = pct;
                                        if (shouldLog) lastLoggedBucket = bucket;
                                        sw.Restart();
                                        progress?.Report(new DownloadProgressInfo
                                        {
                                            Status = $"Downloading {zipFileName}... {dlPct}% ({readTotal / 1048576.0:F1} / {totalBytes / 1048576.0:F1} MB)",
                                            Percent = Math.Min(85, pct),
                                            LogLine = shouldLog
                                        });
                                    }
                                }
                            }
                        }
                    }

                    progress?.Report(new DownloadProgressInfo { Status = "Extracting ArgyllCMS (spotread.exe, oeminst.exe, USB drivers)...", Percent = 90 });

                    Directory.CreateDirectory(targetArgyllDir);
                    string fullTargetRoot = Path.GetFullPath(targetArgyllDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                    using (var archive = ZipFile.OpenRead(tempZip))
                    {
                        foreach (var entry in archive.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name)) continue;
                            var normalized = entry.FullName.Replace('\\', '/');

                            if (normalized.EndsWith("/bin/spotread.exe", StringComparison.OrdinalIgnoreCase) ||
                                normalized.EndsWith("/bin/oeminst.exe", StringComparison.OrdinalIgnoreCase) ||
                                normalized.EndsWith("/bin/ccxxmake.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                var outPath = Path.Combine(targetArgyllDir, entry.Name);
                                entry.ExtractToFile(outPath, overwrite: true);
                            }
                            else if (normalized.IndexOf("/usb/", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                int usbIdx = normalized.IndexOf("/usb/", StringComparison.OrdinalIgnoreCase);
                                var rel = normalized.Substring(usbIdx + 1).Replace('/', Path.DirectorySeparatorChar);
                                var outPath = Path.GetFullPath(Path.Combine(targetArgyllDir, rel));
                                // Zip Slip protection
                                if (!outPath.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                                entry.ExtractToFile(outPath, overwrite: true);
                            }
                            else if (entry.Name.Equals("License.txt", StringComparison.OrdinalIgnoreCase) ||
                                     entry.Name.Equals("Readme.txt", StringComparison.OrdinalIgnoreCase))
                            {
                                var outPath = Path.Combine(targetArgyllDir, entry.Name);
                                entry.ExtractToFile(outPath, overwrite: true);
                            }
                        }
                    }

                    if (!File.Exists(targetSpotread))
                        throw new InvalidOperationException("Downloaded ArgyllCMS archive did not contain bin/spotread.exe.");

                    progress?.Report(new DownloadProgressInfo { Status = "ArgyllCMS installed successfully (" + zipFileName + ").", Percent = 100 });
                    return targetSpotread;
                }
            }
            finally
            {
                if (tempZip != null)
                {
                    try { File.Delete(tempZip); } catch { }
                }
            }
        }

        private static void CopyDirectory(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
                File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
            foreach (var dir in Directory.GetDirectories(srcDir))
                CopyDirectory(dir, Path.Combine(dstDir, Path.GetFileName(dir)));
        }
    }
}
