using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace WisprLocal.Desktop.Services;

public sealed record AppUpdateInfo(Version Version, string TagName, string DownloadUrl, string FileName, string ReleasePageUrl);

public sealed class AppUpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/Mm-Meetd/WisprLocal/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 1, 0);

    public static string CurrentVersionDisplay =>
        $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}";

    public async Task<AppUpdateInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseApiUrl, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
        if (string.IsNullOrWhiteSpace(tagName) || !TryParseTagVersion(tagName, out var latestVersion))
        {
            return null;
        }

        if (!IsNewerVersion(latestVersion, CurrentVersion))
        {
            return null;
        }

        var releasePageUrl = root.TryGetProperty("html_url", out var urlProp)
            ? urlProp.GetString() ?? "https://github.com/Mm-Meetd/WisprLocal/releases/latest"
            : "https://github.com/Mm-Meetd/WisprLocal/releases/latest";

        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assetsProp.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var downloadUrl = asset.TryGetProperty("browser_download_url", out var dlProp) ? dlProp.GetString() : null;

            if (!string.IsNullOrWhiteSpace(name) &&
                !string.IsNullOrWhiteSpace(downloadUrl) &&
                name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase))
            {
                return new AppUpdateInfo(latestVersion, tagName, downloadUrl, name, releasePageUrl);
            }
        }

        return null;
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var tempDir = Path.Combine(Path.GetTempPath(), "WisprLocalUpdate");
        Directory.CreateDirectory(tempDir);

        var installerPath = Path.Combine(tempDir, update.FileName);
        var partPath = installerPath + ".part";

        using var response = await Http
            .GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;

        try
        {
            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var local = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    totalRead += bytesRead;

                    if (totalBytes is > 0)
                    {
                        progress?.Report((double)totalRead / totalBytes.Value * 100.0);
                    }
                }
            }

            File.Move(partPath, installerPath, overwrite: true);
            progress?.Report(100.0);
            return installerPath;
        }
        catch
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch { /* best-effort */ }
            }

            throw;
        }
    }

    public static void LaunchInstallerAndExit(string installerPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            // /SILENT shows a small progress bar; /CLOSEAPPLICATIONS & /RESTARTAPPLICATIONS handle in-place upgrade cleanly.
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
            UseShellExecute = true
        };

        Process.Start(startInfo);
    }

    internal static bool TryParseTagVersion(string tagName, out Version version)
    {
        var clean = tagName.Trim().TrimStart('v', 'V');
        var dashIdx = clean.IndexOf('-');
        if (dashIdx >= 0)
        {
            clean = clean[..dashIdx];
        }

        if (Version.TryParse(clean, out var parsed) && parsed is not null)
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    internal static bool IsNewerVersion(Version candidate, Version current)
    {
        var c = new Version(candidate.Major, candidate.Minor, Math.Max(0, candidate.Build));
        var cur = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        return c > cur;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WisprLocal-Desktop-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
