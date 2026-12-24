using System.ComponentModel;
using System.Diagnostics;

namespace UeLaunch.Core;

public sealed record GitStatus(string Branch, string? Upstream, int Ahead, int Behind, int Changed, int Untracked, List<GitCommit> Commits);
public sealed record GitCommit(string Hash, string Author, string When, string Subject);

public static class Git
{
    /// <summary>Reads the branch straight from .git/HEAD, so listing many projects starts no processes.</summary>
    public static string? ReadBranch(string directory)
    {
        try
        {
            var git = Path.Combine(directory, ".git");
            if (File.Exists(git)) // worktree or submodule
            {
                var link = File.ReadAllText(git).Trim();
                if (!link.StartsWith("gitdir: ", StringComparison.Ordinal)) return null;
                git = Path.Combine(directory, link["gitdir: ".Length..]);
            }
            var head = Path.Combine(git, "HEAD");
            if (!File.Exists(head)) return null;
            var text = File.ReadAllText(head).Trim();
            const string prefix = "ref: refs/heads/";
            return text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text[..Math.Min(7, text.Length)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<GitStatus> StatusAsync(string directory, CancellationToken ct = default)
    {
        string branch = "", upstream = "";
        int ahead = 0, behind = 0, changed = 0, untracked = 0;
        await RunAsync(directory, ["status", "--porcelain=v2", "--branch"], line =>
        {
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = line[14..];
            else if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = line[18..];
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var parts = line[12..].Split(' ');
                ahead = int.Parse(parts[0].TrimStart('+'));
                behind = int.Parse(parts[1].TrimStart('-'));
            }
            else if (line.StartsWith('?')) untracked++;
            else if (line.Length > 0 && line[0] is '1' or '2' or 'u') changed++;
        }, ct).ConfigureAwait(false);

        var commits = new List<GitCommit>();
        try
        {
            await RunAsync(directory, ["log", "-n", "30", "--format=%h%x1f%an%x1f%cr%x1f%s"], line =>
            {
                var parts = line.Split('\x1f', 4);
                if (parts.Length == 4) commits.Add(new(parts[0], parts[1], parts[2], parts[3]));
            }, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException) { } // a repository without commits
        return new(branch, upstream.Length > 0 ? upstream : null, ahead, behind, changed, untracked, commits);
    }

    /// <summary>Creates a repository that ignores generated files and keeps binary assets in Git LFS. Existing files are kept.</summary>
    public static async Task InitAsync(string directory, CancellationToken ct = default)
    {
        await RunAsync(directory, ["init"], _ => { }, ct).ConfigureAwait(false);
        WriteIfMissing(".gitignore", """
            Binaries/
            Build/*/
            DerivedDataCache/
            Intermediate/
            Saved/
            Plugins/**/Binaries/
            Plugins/**/Intermediate/
            .vs/
            .idea/
            *.sln
            *.slnx
            *.suo
            *.VC.db
            """);
        WriteIfMissing(".gitattributes", """
            *.uasset filter=lfs diff=lfs merge=lfs -text
            *.umap filter=lfs diff=lfs merge=lfs -text
            *.png filter=lfs diff=lfs merge=lfs -text
            *.tga filter=lfs diff=lfs merge=lfs -text
            *.fbx filter=lfs diff=lfs merge=lfs -text
            *.wav filter=lfs diff=lfs merge=lfs -text
            *.mp4 filter=lfs diff=lfs merge=lfs -text
            """);

        void WriteIfMissing(string name, string text)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path)) File.WriteAllText(path, text + Environment.NewLine);
        }
    }

    private static async Task RunAsync(string directory, string[] arguments, Action<string> onLine, CancellationToken ct)
    {
        var info = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0"; // never get in the way of another Git client
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        Process process;
        try { process = Process.Start(info)!; }
        catch (Win32Exception) { throw new InvalidOperationException("Git was not found. Install it and make sure it is on PATH."); }
        using (process)
        {
            try
            {
                var errors = process.StandardError.ReadToEndAsync(ct);
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line) onLine(line);
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                if (process.ExitCode != 0) throw new InvalidOperationException((await errors.ConfigureAwait(false)).Trim());
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
        }
    }
}
