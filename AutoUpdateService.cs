using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NcsPlayer;

internal sealed record UpdatePackage(Version Version, string Tag, Uri DownloadUri, Uri ChecksumUri);

internal static class AutoUpdateService
{
    private const string PackageName = "NCSPlayer-win-x64.zip";
    private const string ChecksumName = PackageName + ".sha256";
    private static readonly HttpClient Client = CreateClient();
    private static readonly string UpdateRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NCS", "Player", "Updates");
    private static readonly string CheckMarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NCS", "Player", "last-update-check.txt");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NCSPlayer-Updater/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public static bool WasCheckedRecently(bool force)
    {
        if (force) return false;
        try
        {
            return File.Exists(CheckMarkerPath) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(CheckMarkerPath) < TimeSpan.FromHours(1);
        }
        catch { return false; }
    }

    public static void MarkCheckAttempted()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CheckMarkerPath)!);
            File.WriteAllText(CheckMarkerPath, DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }

    public static (Version Version, string Path)? FindDownloadedPackage(Version currentVersion)
    {
        try
        {
            if (!Directory.Exists(UpdateRoot)) return null;
            (Version Version, string Path)? latest = null;
            foreach (var folder in Directory.EnumerateDirectories(UpdateRoot))
            {
                if (!Version.TryParse(Path.GetFileName(folder), out var version) || version <= currentVersion) continue;
                var packagePath = Path.Combine(folder, PackageName);
                if (File.Exists(packagePath) && (latest is null || version > latest.Value.Version)) latest = (version, packagePath);
            }
            return latest;
        }
        catch { return null; }
    }

    public static async Task<UpdatePackage?> FindUpdateAsync(Version currentVersion, CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(
            "https://api.github.com/repos/nasiropintu/NCS-Player/releases/latest",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var jsonStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(jsonStream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (String.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.TrimStart('v', 'V'), out var releaseVersion) || releaseVersion <= currentVersion)
            return null;

        Uri? packageUri = null;
        Uri? checksumUri = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            var urlText = asset.GetProperty("browser_download_url").GetString();
            if (String.IsNullOrWhiteSpace(urlText) || !Uri.TryCreate(urlText, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                continue;
            if (String.Equals(name, PackageName, StringComparison.OrdinalIgnoreCase)) packageUri = uri;
            else if (String.Equals(name, ChecksumName, StringComparison.OrdinalIgnoreCase)) checksumUri = uri;
        }

        if (packageUri is null || checksumUri is null)
            throw new InvalidDataException("The latest GitHub Release is missing the Windows app package or its checksum.");

        return new UpdatePackage(releaseVersion, tag, packageUri, checksumUri);
    }

    public static async Task<string> DownloadAndVerifyAsync(UpdatePackage update, CancellationToken cancellationToken)
    {
        var versionDirectory = Path.Combine(UpdateRoot, update.Version.ToString());
        Directory.CreateDirectory(versionDirectory);
        var packagePath = Path.Combine(versionDirectory, PackageName);
        var partialPath = packagePath + ".partial";

        var checksumText = await Client.GetStringAsync(update.ChecksumUri, cancellationToken);
        var expectedHash = Regex.Match(checksumText, @"\b[0-9a-fA-F]{64}\b").Value;
        if (expectedHash.Length != 64) throw new InvalidDataException("The update checksum is missing or invalid.");

        if (File.Exists(packagePath) && String.Equals(await ComputeSha256Async(packagePath, cancellationToken), expectedHash, StringComparison.OrdinalIgnoreCase))
            return packagePath;

        if (File.Exists(partialPath)) File.Delete(partialPath);
        using (var response = await Client.GetAsync(update.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await source.CopyToAsync(destination, cancellationToken);
        }

        var actualHash = await ComputeSha256Async(partialPath, cancellationToken);
        if (!String.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partialPath);
            throw new InvalidDataException("The downloaded update failed its SHA-256 check.");
        }

        File.Move(partialPath, packagePath, overwrite: true);
        return packagePath;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}
