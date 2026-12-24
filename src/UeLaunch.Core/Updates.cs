using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeLaunch.Core;

public sealed record UpdateInfo(Version Version, string PageUrl, string DownloadUrl, long Bytes, string Sha256);

/// <param name="Update">Null when there is nothing newer.</param>
public sealed record UpdateCheck(bool HasReleases, UpdateInfo? Update);

/// <summary>Finds and downloads new versions from the project's public GitHub releases.</summary>
public sealed class UpdateClient(HttpClient http)
{
    public const string Repository = "https://github.com/PandaDex/UE-Launcher";
    private const string LatestRelease = "https://api.github.com/repos/PandaDex/UE-Launcher/releases/latest";
    private const long LargestDownload = 500L << 20;

    public static string AssetName { get; } =
        $"UE-Launcher-{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux")}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}.zip";

    public async Task<UpdateCheck> CheckAsync(Version current, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("UE-Launcher"); // GitHub refuses requests without one
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(false, null); // no release yet, or a private repository
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var release = json.RootElement;
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version) || version <= current) return new(true, null);

        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            var bytes = asset.GetProperty("size").GetInt64();
            if (!url.StartsWith(Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase)
                || !digest.StartsWith("sha256:", StringComparison.Ordinal) || bytes is <= 0 or > LargestDownload) break;
            var page = release.GetProperty("html_url").GetString() ?? "";
            return new(true, new UpdateInfo(version, page.StartsWith(Repository, StringComparison.OrdinalIgnoreCase) ? page : Repository, url, bytes, digest["sha256:".Length..]));
        }
        return new(true, null); // released, but not for this platform
    }

    /// <summary>Downloads and unpacks into <paramref name="folder"/>. Nothing is unpacked unless size and checksum match.</summary>
    public async Task DownloadAsync(UpdateInfo update, string folder, IProgress<CopyProgress>? progress = null, CancellationToken ct = default)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        var zip = folder + ".zip";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(zip, FileMode.Create))
            {
                using var response = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = new byte[128 * 1024];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > update.Bytes) break;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report(new(done, update.Bytes));
                }
                if (done != update.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download is damaged or was changed. Nothing was installed.");
            }
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, folder), ct).ConfigureAwait(false); // refuses paths outside the folder
        }
        catch
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            throw;
        }
        finally { File.Delete(zip); }
    }
}

/// <summary>Swaps the app's files while it runs. Windows does not allow deleting a running program, but it does allow renaming it.</summary>
public static class UpdateInstaller
{
    public const string AppFile = "UE Launcher.exe";
    private const string OldSuffix = ".ue-launcher-old";

    public static string StagingFolder(string appFolder) => Path.Combine(appFolder, ".ue-launcher-update");

    /// <summary>False for development builds, which must not overwrite themselves.</summary>
    public static bool CanInstall(string appFolder) => OperatingSystem.IsWindows() && File.Exists(Path.Combine(appFolder, AppFile));

    /// <summary>Puts every file back if any step fails. Files that are not part of the update are not touched.</summary>
    public static void Install(string staging, string appFolder)
    {
        if (!File.Exists(Path.Combine(staging, AppFile))) throw new InvalidDataException("The update does not contain the app.");
        var replaced = new Stack<(string Target, bool HadOld)>();
        try
        {
            foreach (var source in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(appFolder, Path.GetRelativePath(staging, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var hadOld = File.Exists(target);
                if (hadOld) File.Move(target, target + OldSuffix, overwrite: true);
                replaced.Push((target, hadOld));
                File.Move(source, target);
            }
        }
        catch
        {
            while (replaced.TryPop(out var item))
            {
                if (File.Exists(item.Target)) File.Delete(item.Target);
                if (item.HadOld) File.Move(item.Target + OldSuffix, item.Target);
            }
            throw;
        }
    }

    /// <summary>Removes what the last update left behind. Safe to call on every start.</summary>
    public static void CleanUp(string appFolder)
    {
        try
        {
            var staging = StagingFolder(appFolder);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            foreach (var old in Directory.GetFiles(appFolder, "*" + OldSuffix)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // tried again on the next start
    }

    /// <summary>After an update, shows the new version in Windows' list of installed apps. Does nothing for the portable version.</summary>
    public static void StoreInstallation(string appFolder, string version)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\PandaDex.UELauncher_is1", writable: true);
            if (key?.GetValue("InstallLocation") is string folder && key.GetValue("DisplayVersion") as string != version
                && Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(appFolder), StringComparison.OrdinalIgnoreCase))
                key.SetValue("DisplayVersion", version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { } // only a label
    }
}
