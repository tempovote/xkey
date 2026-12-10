using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XKey.Models;

namespace XKey.Services;

public sealed record ReleaseInfo(
    string Version,
    string Notes,
    string PageUrl,
    string? DownloadUrl,
    string? AssetName,
    string? ChecksumUrl);

public enum UpdateStateKind
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Failed
}

public sealed record UpdateState(
    UpdateStateKind Kind,
    ReleaseInfo? Info = null,
    double Progress = 0,
    string? Message = null);

public sealed class UpdateService : IDisposable
{
    private const string RepoSlug = "tempovote/xkey";
    private const string LatestApiUrl = $"https://api.github.com/repos/{RepoSlug}/releases/latest";
    private static readonly TimeSpan MinInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(6);

    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private readonly System.Threading.Timer _timer;
    private CancellationTokenSource? _downloadCts;

    public UpdateState State { get; private set; } = new(UpdateStateKind.Idle);

    public string CurrentVersion
    {
        get
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.6.0";
        }
    }

    public event Action<UpdateState>? StateChanged;
    public event Action<ReleaseInfo>? UpdateDiscoveredInBackground;
    public event Action? RequestAppShutdownForInstall;

    public UpdateService(AppSettings settings)
    {
        _settings = settings;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"XKey-Windows/{CurrentVersion}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _timer = new System.Threading.Timer(_ => AutoCheckIfDue(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void StartPeriodicChecks()
    {
        if (!_settings.AutoCheckUpdate)
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }
        _timer.Change(TimeSpan.FromSeconds(5), PollInterval);
    }

    public void AutoCheckIfDue()
    {
        if (!_settings.AutoCheckUpdate) return;
        if (State.Kind is UpdateStateKind.Checking or UpdateStateKind.Downloading or UpdateStateKind.Installing) return;
        if (_settings.LastUpdateCheckUtc.HasValue &&
            DateTime.UtcNow - _settings.LastUpdateCheckUtc.Value < MinInterval)
        {
            return;
        }
        _ = CheckAsync(manual: false);
    }

    public async Task CheckAsync(bool manual)
    {
        if (State.Kind is UpdateStateKind.Checking or UpdateStateKind.Downloading or UpdateStateKind.Installing) return;

        if (manual)
        {
            _settings.SkippedUpdateVersion = null;
            _settings.Save();
        }

        SetState(new UpdateState(UpdateStateKind.Checking));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
            using var resp = await _http.SendAsync(req);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                _settings.Save();
                SetState(manual
                    ? new UpdateState(UpdateStateKind.Failed, Message: "Chưa có bản phát hành nào trên GitHub.")
                    : new UpdateState(UpdateStateKind.Idle));
                return;
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                SetState(manual
                    ? new UpdateState(UpdateStateKind.Failed, Message: "GitHub tạm giới hạn lượt kiểm tra. Hãy thử lại sau.")
                    : new UpdateState(UpdateStateKind.Idle));
                return;
            }

            resp.EnsureSuccessStatusCode();
            string jsonText = await resp.Content.ReadAsStringAsync();
            var info = ParseRelease(jsonText);

            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settings.Save();

            if (IsNewer(info.Version, CurrentVersion))
            {
                SetState(new UpdateState(UpdateStateKind.Available, info));
                if (!manual)
                {
                    if (_settings.AutoInstallUpdate && !string.IsNullOrEmpty(info.DownloadUrl))
                    {
                        _ = DownloadAndInstallAsync(info);
                    }
                    else if (_settings.SkippedUpdateVersion != info.Version)
                    {
                        UpdateDiscoveredInBackground?.Invoke(info);
                    }
                }
            }
            else
            {
                SetState(new UpdateState(UpdateStateKind.UpToDate));
            }
        }
        catch
        {
            SetState(manual
                ? new UpdateState(UpdateStateKind.Failed, Message: "Không kết nối được tới GitHub để kiểm tra cập nhật.")
                : new UpdateState(UpdateStateKind.Idle));
        }
    }

    public void SkipVersion(string version)
    {
        _settings.SkippedUpdateVersion = version;
        _settings.Save();
    }

    public void OpenReleasePage(ReleaseInfo info)
    {
        try
        {
            Process.Start(new ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    public void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    public async Task DownloadAndInstallAsync(ReleaseInfo info)
    {
        if (string.IsNullOrEmpty(info.DownloadUrl))
        {
            OpenReleasePage(info);
            return;
        }
        if (State.Kind is UpdateStateKind.Downloading or UpdateStateKind.Installing) return;

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        string stagingDir = Path.Combine(Path.GetTempPath(), $"XKeyUpdate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            SetState(new UpdateState(UpdateStateKind.Downloading, info, 0));

            string assetName = info.AssetName ?? "XKey-win-x64.zip";
            string archivePath = Path.Combine(stagingDir, assetName);

            using (var resp = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long totalBytes = resp.Content.Headers.ContentLength ?? -1;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = File.Create(archivePath);

                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    totalRead += read;
                    if (totalBytes > 0)
                    {
                        double progress = Math.Clamp((double)totalRead / totalBytes, 0, 1);
                        SetState(new UpdateState(UpdateStateKind.Downloading, info, progress));
                    }
                }
            }

            SetState(new UpdateState(UpdateStateKind.Installing, info, 1));

            if (!string.IsNullOrEmpty(info.ChecksumUrl))
            {
                await VerifySha256Async(archivePath, assetName, info.ChecksumUrl, ct);
            }

            string extractDir = Path.Combine(stagingDir, "extracted");
            ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true);

            // Locate folder containing XKey.exe
            string? stagedAppDir = FindDirectoryContainingExe(extractDir, "XKey.exe");
            if (stagedAppDir == null)
            {
                throw new InvalidOperationException("Không tìm thấy XKey.exe trong gói cập nhật.");
            }

            string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string exePath = Path.Combine(installDir, "XKey.exe");
            int pid = Environment.ProcessId;

            string batPath = Path.Combine(stagingDir, "apply_update.bat");
            string bat = $@"@echo off
setlocal
set ""OLD_PID={pid}""
set ""SRC={stagedAppDir}""
set ""DST={installDir}""
set ""STAGE={stagingDir}""

:waitloop
tasklist /FI ""PID eq %OLD_PID%"" 2>NUL | find /I ""%OLD_PID%"" >NUL
if ""%ERRORLEVEL%""==""0"" (
    timeout /t 1 /nobreak >NUL
    goto waitloop
)

robocopy ""%SRC%"" ""%DST%"" /E /IS /IT /R:5 /W:1 >NUL
start """" ""{exePath}""
timeout /t 2 /nobreak >NUL
rmdir /S /Q ""%STAGE%"" >NUL 2>&1
";
            await File.WriteAllTextAsync(batPath, bat, Encoding.UTF8, ct);

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C \"\"{batPath}\"\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);

            RequestAppShutdownForInstall?.Invoke();
        }
        catch (OperationCanceledException)
        {
            CleanupDir(stagingDir);
            SetState(new UpdateState(UpdateStateKind.Available, info));
        }
        catch (Exception ex)
        {
            CleanupDir(stagingDir);
            SetState(new UpdateState(UpdateStateKind.Failed, Message: $"Lỗi cập nhật: {ex.Message}"));
        }
    }

    private async Task VerifySha256Async(string filePath, string assetName, string checksumUrl, CancellationToken ct)
    {
        string content = await _http.GetStringAsync(checksumUrl, ct);
        string? expected = ParseExpectedHash(content, assetName);
        if (string.IsNullOrEmpty(expected))
        {
            throw new InvalidOperationException("Không tìm thấy mã SHA-256 tương ứng trong checksums.txt.");
        }

        await using var fs = File.OpenRead(filePath);
        byte[] hashBytes = await SHA256.HashDataAsync(fs, ct);
        string actual = Convert.ToHexString(hashBytes);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Tệp cập nhật không khớp mã kiểm tra SHA-256.");
        }
    }

    private static string? ParseExpectedHash(string content, string assetName)
    {
        var lines = content
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith('#'))
            .ToList();

        foreach (string line in lines)
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0].Length != 64) continue;
            if (parts.Length == 1 && lines.Count == 1) return parts[0];
            if (parts.Length >= 2)
            {
                string listed = Path.GetFileName(parts[1].TrimStart('*'));
                if (string.Equals(listed, assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0];
                }
            }
        }
        return null;
    }

    private static ReleaseInfo ParseRelease(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;

        string tag = root.GetProperty("tag_name").GetString() ?? "0.0.0";
        string version = tag.Trim().TrimStart('v', 'V');
        string notes = root.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "";
        string pageUrl = root.TryGetProperty("html_url", out var h)
            ? (h.GetString() ?? $"https://github.com/{RepoSlug}/releases/latest")
            : $"https://github.com/{RepoSlug}/releases/latest";

        string? bestUrl = null;
        string? bestName = null;
        int bestScore = -1;
        string? checksumUrl = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                string dl = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dl)) continue;

                string lower = name.ToLowerInvariant();
                if (lower.EndsWith(".zip") && (lower.Contains("win") || lower.Contains("windows")))
                {
                    int score = 100;
                    if (lower.Contains("x64")) score += 20;
                    if (lower.Contains("xkey")) score += 10;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestUrl = dl;
                        bestName = name;
                    }
                }
            }

            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                string dl = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                string lower = name.ToLowerInvariant();
                if (bestName != null && (lower == $"{bestName.ToLowerInvariant()}.sha256" || lower == "checksums.txt" || lower == "sha256sums.txt"))
                {
                    checksumUrl = dl;
                    break;
                }
            }
        }

        return new ReleaseInfo(version, notes, pageUrl, bestUrl, bestName, checksumUrl);
    }

    private static bool IsNewer(string remote, string local)
    {
        var r = ParseParts(remote);
        var l = ParseParts(local);
        if (r.Count == 0 || l.Count == 0) return false;
        int len = Math.Max(r.Count, l.Count);
        for (int i = 0; i < len; i++)
        {
            int rv = i < r.Count ? r[i] : 0;
            int lv = i < l.Count ? l[i] : 0;
            if (rv != lv) return rv > lv;
        }
        return false;
    }

    private static List<int> ParseParts(string v)
    {
        string clean = v.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        return clean.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out int n) ? n : 0)
            .ToList();
    }

    private static string? FindDirectoryContainingExe(string rootDir, string exeName)
    {
        if (File.Exists(Path.Combine(rootDir, exeName))) return rootDir;
        foreach (string dir in Directory.GetDirectories(rootDir))
        {
            if (File.Exists(Path.Combine(dir, exeName))) return dir;
        }
        return null;
    }

    private static void CleanupDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private void SetState(UpdateState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        _timer.Dispose();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _http.Dispose();
    }
}
