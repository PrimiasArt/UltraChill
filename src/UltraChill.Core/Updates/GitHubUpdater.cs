using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace UltraChill.Core.Updates;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    Version CurrentVersion,
    Version? LatestVersion,
    string? ReleaseTag,
    string? ReleaseNotes,
    string? AssetName,
    string? DownloadUrl,
    string? HtmlUrl);

/// <summary>
/// Checks GitHub Releases (PrimiasArt/UltraChill) for newer versions and applies self-updates.
/// </summary>
public static class GitHubUpdater
{
    public const string RepoOwner = "PrimiasArt";
    public const string RepoName = "UltraChill";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    public static Version GetCurrentVersion()
    {
        var ver = Assembly.GetEntryAssembly()?.GetName().Version
            ?? typeof(GitHubUpdater).Assembly.GetName().Version
            ?? new Version(1, 0, 0);
        return new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
    }

    public static Version? ParseTagVersion(string? tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName))
            return null;

        string clean = tagName.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
            clean = clean[..dashIdx];

        return Version.TryParse(clean, out var v)
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
            : null;
    }

    public static bool IsNewerVersion(Version current, Version? latest) =>
        latest is not null && latest > current;

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        Version current = GetCurrentVersion();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UltraChill", current.ToString(3)));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using HttpResponseMessage resp = await http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(false, current, null, null, null, null, null, $"https://github.com/{RepoOwner}/{RepoName}/releases");
        }

        resp.EnsureSuccessStatusCode();
        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string? tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        string? body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
        string? htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : null;

        Version? latest = ParseTagVersion(tagName);
        bool available = IsNewerVersion(current, latest);

        string? assetName = null;
        string? downloadUrl = null;

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url))
                    continue;

                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    downloadUrl = url;
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
        }

        return new UpdateCheckResult(available, current, latest, tagName, body, assetName, downloadUrl, htmlUrl);
    }

    public static async Task DownloadAndApplyUpdateAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(update.DownloadUrl) || string.IsNullOrEmpty(update.AssetName))
            throw new InvalidOperationException("No downloadable release asset found.");

        string tempRoot = Path.Combine(Path.GetTempPath(), $"UltraChillUpdate_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string downloadedFile = Path.Combine(tempRoot, update.AssetName);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UltraChill", update.CurrentVersion.ToString(3)));

        using (HttpResponseMessage resp = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using FileStream dst = File.Create(downloadedFile);

            byte[] buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total is > 0)
                    progress?.Report((double)readTotal / total.Value);
            }
        }

        string stagingDir = Path.Combine(tempRoot, "staging");
        Directory.CreateDirectory(stagingDir);

        if (downloadedFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(downloadedFile, stagingDir, overwriteFiles: true);
        }
        else
        {
            File.Copy(downloadedFile, Path.Combine(stagingDir, "UltraChill.App.exe"), overwrite: true);
        }

        string targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string appExe = Path.Combine(targetDir, "UltraChill.App.exe");
        int currentPid = Environment.ProcessId;

        string batPath = Path.Combine(tempRoot, "apply_update.bat");
        string batContent = $"""
            @echo off
            timeout /t 2 /nobreak >nul
            net stop UltraChillService >nul 2>&1
            taskkill /F /IM UltraChill.Service.exe >nul 2>&1
            taskkill /F /IM UltraChill.App.exe >nul 2>&1
            taskkill /F /PID {currentPid} >nul 2>&1
            timeout /t 1 /nobreak >nul
            xcopy /E /Y /I "{stagingDir}\*" "{targetDir}\" >nul
            sc query UltraChillService >nul 2>&1 && net start UltraChillService >nul 2>&1
            start "" "{appExe}"
            del "%~f0"
            """;
        File.WriteAllText(batPath, batContent);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{batPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }
}
