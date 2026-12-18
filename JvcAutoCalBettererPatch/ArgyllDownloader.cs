using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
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
        // The ArgyllCMS release this patcher was tested with, and the SHA-256 of each zip as argyllcms.com served it
        // (35,511,159 and 31,203,065 bytes).
        private const string PinnedWin64ZipUrl = "https://www.argyllcms.com/Argyll_V3.5.0_win64_exe.zip";
        private const string PinnedWin32ZipUrl = "https://www.argyllcms.com/Argyll_V3.5.0_win32_exe.zip";
        private static readonly Dictionary<string, string> PinnedSha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Argyll_V3.5.0_win64_exe.zip", "c80f78ba30e715079a00a14c2e7c9f533c58e6c8fdbc27f2d32b3d7813f9d132" },
            { "Argyll_V3.5.0_win32_exe.zip", "54848d3ffdaef7436e25c80ac3edd08db4d085586b709ed7293cbe1454941a31" },
        };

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

                    // The pinned, tested release first, checked against its SHA-256 below. Only if argyllcms.com no
                    // longer serves it, the latest release its download page links to (argyllcms.com over HTTPS only).
                    // Any other failure (a server error, a dropped connection) is an error to retry, never a reason to
                    // install an unchecked release.
                    string zipUrl = Environment.Is64BitOperatingSystem ? PinnedWin64ZipUrl : PinnedWin32ZipUrl;
                    tempZip = TempZipPath(zipUrl);
                    if (!await DownloadFileAsync(http, zipUrl, tempZip, progress, ct).ConfigureAwait(false))
                    {
                        progress?.Report(new DownloadProgressInfo { Status = "ArgyllCMS 3.5.0 is no longer on argyllcms.com; checking the latest release...", Percent = 10 });
                        var latest = await FindLatestZipUrlAsync(http).ConfigureAwait(false);
                        if (latest == null || string.Equals(latest, zipUrl, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "ArgyllCMS 3.5.0, the release this patcher was tested with, is no longer on argyllcms.com, and no newer " +
                                "release could be found there. Install ArgyllCMS yourself, or try again later.");
                        try { File.Delete(tempZip); } catch { }
                        zipUrl = latest;
                        tempZip = TempZipPath(zipUrl);
                        if (!await DownloadFileAsync(http, zipUrl, tempZip, progress, ct).ConfigureAwait(false))
                            throw new InvalidOperationException("argyllcms.com links " + zipUrl + " but doesn't serve it. Try again later.");
                    }

                    var zipFileName = Path.GetFileName(new Uri(zipUrl).LocalPath);
                    if (PinnedSha256.TryGetValue(zipFileName, out var expected))
                    {
                        var actual = Sha256Of(tempZip);
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                $"The downloaded {zipFileName} doesn't match the tested release (SHA-256 {actual}, expected {expected}), " +
                                "so it was not installed. Try again later, or install ArgyllCMS yourself.");
                        progress?.Report(new DownloadProgressInfo { Status = $"Checked {zipFileName} (SHA-256 matches the tested release).", Percent = 88 });
                    }
                    else
                    {
                        progress?.Report(new DownloadProgressInfo { Status = $"{zipFileName} is newer than the release this patcher was tested with, so it has no checksum to check.", Percent = 88 });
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

        /// <summary>
        /// Downloads <paramref name="url"/> to <paramref name="path"/>, reporting progress. Returns false only when the
        /// server says the file is gone (404 Not Found or 410 Gone); throws for any other failure, and refuses a
        /// redirect away from argyllcms.com over HTTPS.
        /// </summary>
        private static async Task<bool> DownloadFileAsync(HttpClient http, string url, string path, IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            var zipFileName = Path.GetFileName(new Uri(url).LocalPath);
            progress?.Report(new DownloadProgressInfo { Status = $"Downloading {zipFileName}...", Percent = 10 });

            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (resp.StatusCode == HttpStatusCode.NotFound || resp.StatusCode == HttpStatusCode.Gone)
                    return false;
                resp.EnsureSuccessStatusCode();
                if (!IsOfficialHttps(resp.RequestMessage?.RequestUri))
                    throw new InvalidOperationException("The ArgyllCMS download was redirected away from https://www.argyllcms.com: " +
                                                        resp.RequestMessage?.RequestUri);
                var totalBytes = resp.Content.Headers.ContentLength ?? -1L;

                using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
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
            return true;
        }

        private static string TempZipPath(string zipUrl) =>
            Path.Combine(Path.GetTempPath(), "JvcAutoCalBettererPatch_" + Guid.NewGuid().ToString("N") + "_" +
                                             Path.GetFileName(new Uri(zipUrl).LocalPath));

        /// <summary>The latest Windows zip argyllcms.com's download page links to, or null (only argyllcms.com over HTTPS).</summary>
        private static async Task<string> FindLatestZipUrlAsync(HttpClient http)
        {
            try
            {
                var html = await http.GetStringAsync(DownloadPageUrl).ConfigureAwait(false);
                var m = (Environment.Is64BitOperatingSystem ? Win64ZipRegex : Win32ZipRegex).Match(html);
                if (!m.Success) return null;
                // The zip is extracted into Program Files by the elevated patcher, and AutoCal runs the spotread.exe in it.
                var linked = new Uri(new Uri(DownloadPageUrl), m.Groups[1].Value);
                return IsOfficialHttps(linked) ? linked.AbsoluteUri : null;
            }
            catch
            {
                return null;
            }
        }

        private static string Sha256Of(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>True for an HTTPS address on argyllcms.com (with or without www).</summary>
        private static bool IsOfficialHttps(Uri uri) =>
            uri != null && uri.Scheme == Uri.UriSchemeHttps &&
            (string.Equals(uri.Host, "www.argyllcms.com", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "argyllcms.com", StringComparison.OrdinalIgnoreCase));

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
