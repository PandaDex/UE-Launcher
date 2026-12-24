using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using UeLaunch.Core;

namespace UeLaunch.Tests;

public class UpdateTests
{
    private sealed class FakeGitHub(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request.RequestUri!.ToString()));
    }

    private const string Download = UpdateClient.Repository + "/releases/download/v0.2.0/app.zip";

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            foreach (var (name, text) in files)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(text);
        return stream.ToArray();
    }

    private static UpdateClient Client(byte[] zip, string tag = "v0.2.0", string url = Download, string? sha = null, string? asset = null) => new(new HttpClient(new FakeGitHub(request =>
        request.StartsWith("https://api.github.com/", StringComparison.Ordinal)
            ? new HttpResponseMessage { Content = new StringContent($$"""
                {"tag_name":"{{tag}}","html_url":"{{UpdateClient.Repository}}/releases/tag/{{tag}}","assets":[
                  {"name":"other.zip","size":1,"browser_download_url":"x"},
                  {"name":"{{asset ?? UpdateClient.AssetName}}","size":{{zip.Length}},"digest":"sha256:{{sha ?? Convert.ToHexStringLower(SHA256.HashData(zip))}}","browser_download_url":"{{url}}"}]}
                """) }
            : new HttpResponseMessage { Content = new ByteArrayContent(zip) })));

    private static readonly Version Current = new(0, 1, 0);

    [Fact]
    public async Task Private_or_empty_repository_means_no_releases()
    {
        var client = new UpdateClient(new HttpClient(new FakeGitHub(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
        Assert.Equal(new UpdateCheck(false, null), await client.CheckAsync(Current));
    }

    [Fact]
    public async Task Offers_only_newer_versions_for_this_platform_from_this_repository()
    {
        Assert.Equal(new Version(0, 2, 0), (await Client([1]).CheckAsync(Current)).Update!.Version);
        Assert.Null((await Client([1], tag: "v0.1.0").CheckAsync(Current)).Update);
        Assert.Null((await Client([1], tag: "v0.0.9").CheckAsync(Current)).Update);
        Assert.Null((await Client([1], tag: "nightly").CheckAsync(Current)).Update);
        Assert.Null((await Client([1], asset: "UE-Launcher-other.zip").CheckAsync(Current)).Update);
        Assert.Null((await Client([1], url: "https://example.com/app.zip").CheckAsync(Current)).Update);
    }

    [Fact]
    public async Task Damaged_download_is_refused_and_removed()
    {
        using var temp = new TempFolder();
        var client = Client(Zip((UpdateInstaller.AppFile, "new")), sha: new string('0', 64));
        var update = (await client.CheckAsync(Current)).Update!;
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(update, temp.At("staging")));
        Assert.Empty(Directory.GetFileSystemEntries(temp.Root));
    }

    [Fact]
    public async Task Zip_cannot_write_outside_its_folder()
    {
        using var temp = new TempFolder();
        var client = Client(Zip(("../evil.txt", "x")));
        await Assert.ThrowsAsync<IOException>(async () => await client.DownloadAsync((await client.CheckAsync(Current)).Update!, temp.At("staging")));
        Assert.Empty(Directory.GetFileSystemEntries(temp.Root));
    }

    [Fact]
    public async Task Replaces_a_running_app_and_cleans_up_afterwards()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempFolder();
        var app = temp.At("app");
        temp.File("app/lib.dll", "old");
        temp.File("app/notes.txt", "mine");
        File.Copy(Environment.GetEnvironmentVariable("ComSpec")!, temp.At("app/" + UpdateInstaller.AppFile));
        using var running = Process.Start(new ProcessStartInfo(temp.At("app/" + UpdateInstaller.AppFile), "/c \"for /l %i in (1,1,50000000) do @rem\"") { CreateNoWindow = true })!;
        try
        {
            var client = Client(Zip((UpdateInstaller.AppFile, "new app"), ("lib.dll", "new lib"), ("LICENSE.txt", "text")));
            var staging = UpdateInstaller.StagingFolder(app);
            await client.DownloadAsync((await client.CheckAsync(Current)).Update!, staging);
            UpdateInstaller.Install(staging, app);
            Assert.False(running.HasExited);
        }
        finally
        {
            running.Kill();
            running.WaitForExit();
        }
        await Task.Delay(300); // Windows unlocks the .exe shortly after
        UpdateInstaller.CleanUp(app);
        Assert.Equal("new app", File.ReadAllText(temp.At("app/" + UpdateInstaller.AppFile)));
        Assert.Equal("new lib", File.ReadAllText(temp.At("app/lib.dll")));
        Assert.Equal("mine", File.ReadAllText(temp.At("app/notes.txt")));
        Assert.Equal(4, Directory.GetFileSystemEntries(app).Length);
    }

    [Fact]
    public void Failed_install_puts_the_old_files_back()
    {
        using var temp = new TempFolder();
        temp.File("app/" + UpdateInstaller.AppFile, "old");
        temp.File("app/a.dll", "old");
        temp.File("app/z.dll", "old");
        temp.File("staging/" + UpdateInstaller.AppFile, "new");
        temp.File("staging/a.dll", "new");
        temp.File("staging/z.dll", "new");
        using (File.Open(temp.At("app/z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // cannot be renamed
            Assert.ThrowsAny<IOException>(() => UpdateInstaller.Install(temp.At("staging"), temp.At("app")));
        Assert.All(Directory.GetFiles(temp.At("app")), f => Assert.Equal("old", File.ReadAllText(f)));
        Assert.Equal(3, Directory.GetFiles(temp.At("app")).Length);
    }
}
