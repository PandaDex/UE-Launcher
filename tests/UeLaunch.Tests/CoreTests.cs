using System.Text.Json;
using UeLaunch.Core;

namespace UeLaunch.Tests;

public class CoreTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.50 KB")]
    [InlineData(137438953472, "128 GB")]
    public void Formats_sizes(long bytes, string expected) => Assert.Equal(expected, ByteSize.Format(bytes));

    [Fact]
    public void Splits_launch_arguments() =>
        Assert.Equal(["-game", "-map=/Game/My Map", "", "-log"], Launcher.SplitArguments("  -game \"-map=/Game/My Map\" \"\"  -log "));

    [Theory]
    [InlineData("""  "C:\UE\UnrealEditor.exe" "C:\My Games\A B\A.uproject" -game  """, @"C:\My Games\A B\A.uproject")]
    [InlineData("""  C:\UE\UnrealEditor.exe C:\Games\A.uproject  """, @"C:\Games\A.uproject")]
    [InlineData("""  Build.exe "-Project=C:\My Games\A.uproject" -x  """, @"C:\My Games\A.uproject")]
    [InlineData("UnrealEditor.exe", null)]
    public void Finds_project_in_command_line(string commandLine, string? expected) =>
        Assert.Equal(expected, UnrealProcesses.FindProject(commandLine.Trim()));

    [Fact]
    public void Reads_both_editor_history_formats_as_utc()
    {
        using var temp = new TempFolder();
        temp.File("4.27/Saved/Config/Windows/EditorSettings.ini", "CreatedProjectPaths=C:\\UE\nRecentlyOpenedProjectFiles=C:/UE/A/A.uproject\n");
        temp.File("5.8/Saved/Config/WindowsEditor/EditorSettings.ini",
            "RecentlyOpenedProjectFiles=(ProjectName=\"C:/UE/A/A.uproject\",LastOpenTime=2026.12.23-14.07.09)\n");
        var history = ProjectDiscovery.ReadEditorHistory(temp.Root);
        Assert.Equal(new DateTime(2026, 12, 23, 14, 7, 9, DateTimeKind.Utc), history.RecentProjects[@"C:\UE\A\A.uproject"]);
        Assert.Contains(@"C:\UE", history.ProjectFolders);
    }

    private static string Engine(TempFolder temp, string folder, bool installed, bool compiled = true)
    {
        temp.File(folder + "/Engine/Build/Build.version", """{"MajorVersion":5,"MinorVersion":8,"PatchVersion":4}""");
        if (installed) temp.File(folder + "/Engine/Build/InstalledBuild.txt", "");
        if (compiled) temp.File(folder + "/Engine/Binaries/Win64/UnrealEditor.exe", "");
        return temp.At(folder);
    }

    [Fact]
    public void Resolves_engines_like_the_editor_does()
    {
        using var temp = new TempFolder();
        var installed = EngineDiscovery.Read(Engine(temp, "UE_5.8", installed: true))!;
        installed.Associations.Add("5.8");
        var source = EngineDiscovery.Read(Engine(temp, "Source", installed: false, compiled: false))!;
        source.Associations.Add("UE5.8-Console");
        EngineInstall[] engines = [source, installed];

        Assert.Null(source.EditorPath);
        Assert.Same(installed, EngineDiscovery.Resolve("5.8", @"C:\x", engines));
        Assert.Same(source, EngineDiscovery.Resolve("ue5.8-console", @"C:\x", engines));
        Assert.Same(source, EngineDiscovery.Resolve("", temp.At("Source/MyGame"), engines));
        Assert.Null(EngineDiscovery.Resolve("5.5", @"C:\x", engines));
        Assert.Null(EngineDiscovery.Read(Engine(temp, "Uninstalled", installed: true, compiled: false)));
    }

    [Fact]
    public void Launcher_file_ignores_plugins_installed_into_an_engine()
    {
        using var temp = new TempFolder();
        var file = temp.File("LauncherInstalled.dat", """
            {"InstallationList":[{"InstallLocation":"E:\\UE_5.8","AppName":"FabPlugin_5.8"},{"InstallLocation":"E:\\UE_5.8","AppName":"UE_5.8"}]}
            """);
        Assert.Equal([(@"E:\UE_5.8", "5.8")], EngineDiscovery.FromLauncherFile(file));
    }

    [Fact]
    public void Editing_a_uproject_keeps_other_fields()
    {
        using var temp = new TempFolder();
        var path = temp.File("A.uproject", """{"FileVersion":3,"EngineAssociation":"5.6","Custom":{"x":"a+b"},"Plugins":[{"Name":"Foo","Enabled":true,"Extra":1}]}""");
        UprojectFile.SetEngine(path, "5.8");
        UprojectFile.SetPlugin(path, "foo", false);
        UprojectFile.SetPlugin(path, "Bar", true);
        var text = File.ReadAllText(path);
        Assert.Contains("\"a+b\"", text);
        Assert.Contains("\t\"EngineAssociation\": \"5.8\"", text);
        using var json = JsonDocument.Parse(text);
        var plugins = json.RootElement.GetProperty("Plugins");
        Assert.False(plugins[0].GetProperty("Enabled").GetBoolean());
        Assert.Equal(1, plugins[0].GetProperty("Extra").GetInt32());
        Assert.Equal("Bar", plugins[1].GetProperty("Name").GetString());
    }

    [Fact]
    public void State_survives_a_restart_and_a_corrupt_file()
    {
        using var temp = new TempFolder();
        var store = new StateStore(temp.Root);
        store.Project(@"C:\A.uproject").Favorite = true;
        store.SaveNow();
        Assert.True(new StateStore(temp.Root).Project(@"c:\a.uproject").Favorite);
        File.WriteAllText(store.FilePath, "{ broken");
        Assert.Empty(new StateStore(temp.Root).State.Projects);
        Assert.True(File.Exists(store.FilePath + ".corrupt"));
    }

    [Fact]
    public void Data_saved_under_the_first_app_name_is_kept()
    {
        using var temp = new TempFolder();
        temp.File("UeLaunch/state.json", "{}");
        Assert.Equal(temp.At("UE Launcher"), StateStore.FindDirectory(temp.Root));
        Assert.True(File.Exists(temp.At("UE Launcher/state.json")));
        Assert.Equal(temp.At("UE Launcher"), StateStore.FindDirectory(temp.Root));
    }

    private static ProjectInfo Project(TempFolder temp)
    {
        var path = temp.File("Game/Game.uproject", """{"EngineAssociation":"5.8"}""");
        temp.File("Game/Source/a.cpp", 10);
        temp.File("Game/Content/a.uasset", 50_000);
        temp.File("Game/Content/copy/a.uasset", 50_000);
        temp.File("Game/Content/b.uasset", new string('y', 50_000));
        temp.File("Game/Intermediate/deep/x", 500);
        return ProjectDiscovery.Read(path)!;
    }

    [Fact]
    public async Task Cleaning_removes_only_the_chosen_folder_and_never_follows_links()
    {
        using var temp = new TempFolder();
        using var outside = new TempFolder();
        var precious = outside.File("precious.txt", 5);
        var project = Project(temp);
        File.SetAttributes(temp.At("Game/Intermediate/deep/x"), FileAttributes.ReadOnly);
        var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{temp.At("Game/Intermediate/link")}\" \"{outside.Root}\"") { CreateNoWindow = true })!;
        link.WaitForExit();
        Assert.True(Directory.Exists(temp.At("Game/Intermediate/link")));

        var targets = await ProjectCleaner.FindAsync(project);
        var target = Assert.Single(targets);
        var result = await ProjectCleaner.CleanAsync(project, targets);

        Assert.Equal("Intermediate", target.Folder);
        Assert.Equal(500, result.FreedBytes);
        Assert.Empty(result.Failures);
        Assert.False(Directory.Exists(temp.At("Game/Intermediate")));
        Assert.True(File.Exists(temp.At("Game/Content/a.uasset")));
        Assert.True(File.Exists(precious));
    }

    /// <summary>A copy of cmd.exe plays the editor: it ignores the project argument and runs what follows /c.</summary>
    [Fact]
    public async Task Launched_project_is_detected_protected_from_cleaning_and_can_be_ended()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempFolder();
        var root = Engine(temp, "My Engine", installed: true);
        File.Copy(Environment.GetEnvironmentVariable("ComSpec")!, Path.Combine(root, "Engine", "Binaries", "Win64", "UnrealEditor.exe"), overwrite: true);
        var project = Project(temp);
        var targets = await ProjectCleaner.FindAsync(project);

        Launcher.Open(EngineDiscovery.Read(root)!, project.Path, "/c \"for /l %i in (1,1,50000000) do @rem\"");
        UnrealProcess? editor = null;
        for (var i = 0; i < 50 && editor is null; i++)
        {
            await Task.Delay(100);
            editor = UnrealProcesses.List().Find(p => p.Project is not null && PathUtil.Same(p.Project, project.Path));
        }
        Assert.NotNull(editor);
        Assert.Equal("Editor", editor.Kind);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectCleaner.CleanAsync(project, targets));
        Assert.True(Directory.Exists(temp.At("Game/Intermediate")));

        UnrealProcesses.Kill(editor with { StartedAt = DateTime.Now.AddDays(-1) }); // same id, different process
        Assert.True(UnrealProcesses.IsEditing(project.Path));
        UnrealProcesses.Kill(editor);
        for (var i = 0; i < 50 && UnrealProcesses.IsEditing(project.Path); i++) await Task.Delay(100);
        Assert.False(UnrealProcesses.IsEditing(project.Path));
        await Task.Delay(300); // Windows unlocks the .exe shortly after
    }

    [Fact]
    public async Task Asset_report_finds_real_duplicates_only()
    {
        using var temp = new TempFolder();
        var report = await AssetAnalyzer.AnalyzeAsync(Project(temp).Directory);
        Assert.Equal(3, report.Count);
        var set = Assert.Single(report.Duplicates);
        Assert.Equal(2, set.Paths.Count);
        Assert.DoesNotContain("b.uasset", set.Paths);
    }

    [Fact]
    public async Task Snapshot_round_trip_leaves_out_generated_files()
    {
        using var temp = new TempFolder();
        var project = Project(temp);
        var zip = await Snapshots.CreateAsync(project, temp.At("snaps"));
        Assert.Single(Snapshots.List(temp.At("snaps")));
        await Snapshots.RestoreAsync(zip, temp.At("Restored"));
        Assert.Equal(50_000, new FileInfo(temp.At("Restored/Content/copy/a.uasset")).Length);
        Assert.True(File.Exists(temp.At("Restored/Game.uproject")));
        Assert.False(Directory.Exists(temp.At("Restored/Intermediate")));
        await Assert.ThrowsAsync<IOException>(() => Snapshots.RestoreAsync(zip, temp.At("Game")));
        Assert.True(File.Exists(project.Path));
    }

    [Fact]
    public void Vault_fields_are_read_from_the_end_of_the_manifest()
    {
        using var temp = new TempFolder();
        var file = temp.File("manifest", "{\"FileManifestList\":\"" + new string('x', 200_000)
            + "\",\"CustomFields\":{\"Vault.TitleText\":\"Tools {A}\",\"CompatibleApps\":\"UE_4.18,UE_5.8,UE_4.9\"}}");
        var fields = FabVault.ReadCustomFields(file);
        Assert.Equal("Tools {A}", fields["Vault.TitleText"]);
        Assert.Equal("UE 4.9 to 5.8", FabVault.EngineRange(fields["CompatibleApps"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Vault_fields_are_read_from_binary_manifests(bool compressed)
    {
        using var temp = new TempFolder();
        var body = new MemoryStream();
        var writer = new BinaryWriter(body);
        void Text(string text)
        {
            writer.Write(text.Length + 1);
            writer.Write(System.Text.Encoding.ASCII.GetBytes(text + "\0"));
        }
        foreach (var size in new[] { 20, 9000, 50 })
        {
            writer.Write(size);
            writer.Write(new byte[size - 4]);
        }
        writer.Write(0);
        writer.Write((byte)0);
        writer.Write(1);
        Text("Vault.TitleText");
        Text("Icons");

        using (var file = File.Create(temp.At("manifest")))
        {
            var header = new BinaryWriter(file);
            header.Write(0x44BEC00C);
            header.Write(41);
            header.Write(new byte[28]);
            header.Write((byte)(compressed ? 1 : 0));
            header.Write(21);
            if (compressed)
                using (var zlib = new System.IO.Compression.ZLibStream(file, System.IO.Compression.CompressionLevel.Fastest)) zlib.Write(body.ToArray());
            else header.Write(body.ToArray());
        }
        Assert.Equal("Icons", FabVault.ReadCustomFields(temp.At("manifest"))["Vault.TitleText"]);
    }

    [Fact]
    public async Task Git_init_status_and_branch()
    {
        using var temp = new TempFolder();
        try { await Git.InitAsync(temp.Root); }
        catch (InvalidOperationException) { return; } // git not installed
        var status = await Git.StatusAsync(temp.Root);
        Assert.Equal(Git.ReadBranch(temp.Root), status.Branch);
        Assert.Equal(2, status.Untracked);
        Assert.Empty(status.Commits);
    }
}
