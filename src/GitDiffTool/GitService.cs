using System.Diagnostics;
using System.Text;

namespace GitDiffTool;

internal sealed record GitFileEntry(string Path, string Code, string? OrigPath);

internal sealed class GitStatusResult
{
    public string Branch { get; set; } = "";
    public bool HasHead { get; set; }
    public List<GitFileEntry> Staged { get; } = [];
    public List<GitFileEntry> Unstaged { get; } = [];
}

internal sealed record GitRunResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;

    public string CombinedOutput
    {
        get
        {
            var err = StdErr.Trim();
            var output = StdOut.Trim();
            if (err.Length == 0) return output;
            if (output.Length == 0) return err;
            return output + Environment.NewLine + err;
        }
    }
}

internal static class GitService
{
    public static async Task<(bool Ok, string Root)> GetRepoRootAsync(string folder)
    {
        if (!Directory.Exists(folder)) return (false, "");
        var run = await RunAsync(folder, "rev-parse", "--show-toplevel");
        if (!run.Success) return (false, "");
        var root = run.StdOut.Trim();
        if (root.Length == 0 || !Directory.Exists(root)) return (false, "");
        return (true, root);
    }

    public static async Task<GitStatusResult> GetStatusAsync(string repoRoot)
    {
        var result = new GitStatusResult
        {
            Branch = await GetBranchAsync(repoRoot),
            HasHead = await HasHeadAsync(repoRoot),
        };
        var run = await RunBytesAsync(repoRoot, "status", "--porcelain=v1", "-z", "--untracked-files=all");
        if (run.ExitCode != 0) throw new InvalidOperationException(run.StdErr.Trim());
        var parts = Encoding.UTF8.GetString(run.StdOut).Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var item = parts[i];
            if (item.Length < 4) continue;
            var x = item[0];
            var y = item[1];
            var path = item[3..];
            string? origPath = null;
            if (x == 'R' || x == 'C' || y == 'R' || y == 'C')
            {
                if (i + 1 < parts.Length && parts[i + 1].Length > 0) origPath = parts[++i];
            }
            if (x == '?' && y == '?')
            {
                result.Unstaged.Add(new GitFileEntry(path, "U", null));
                continue;
            }
            if (x != ' ' && x != '!') result.Staged.Add(new GitFileEntry(path, x.ToString(), origPath));
            if (y != ' ' && y != '!') result.Unstaged.Add(new GitFileEntry(path, y.ToString(), null));
        }
        return result;
    }

    public static async Task<string> GetBranchAsync(string repoRoot)
    {
        var run = await RunAsync(repoRoot, "symbolic-ref", "--short", "HEAD");
        if (run.Success) return run.StdOut.Trim();
        run = await RunAsync(repoRoot, "rev-parse", "--abbrev-ref", "HEAD");
        return run.Success ? run.StdOut.Trim() : "";
    }

    public static async Task<bool> HasHeadAsync(string repoRoot)
    {
        var run = await RunAsync(repoRoot, "rev-parse", "--verify", "--quiet", "HEAD");
        return run.Success;
    }

    public static async Task<byte[]?> ShowBlobAsync(string repoRoot, string spec)
    {
        var run = await RunBytesAsync(repoRoot, "cat-file", "-p", spec);
        return run.ExitCode == 0 ? run.StdOut : null;
    }

    public static Task<GitRunResult> AddAsync(string repoRoot, string path) => RunAsync(repoRoot, "add", "--", path);

    public static Task<GitRunResult> UnstageAsync(string repoRoot, string path, bool hasHead) => hasHead
        ? RunAsync(repoRoot, "restore", "--staged", "--", path)
        : RunAsync(repoRoot, "rm", "--cached", "-q", "--", path);

    public static async Task<GitRunResult> CommitAsync(string repoRoot, string message)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"gitdiff-msg-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(tmp, message, new UTF8Encoding(false));
            return await RunAsync(repoRoot, "commit", "-F", tmp);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    public static async Task<string> GetUserNameAsync(string repoRoot)
    {
        var run = await RunAsync(repoRoot, "config", "user.name");
        return run.Success ? run.StdOut.Trim() : "";
    }

    public static async Task<string> GetRecentSubjectsAsync(string repoRoot, string? author)
    {
        if (!string.IsNullOrWhiteSpace(author))
        {
            var byAuthor = await RunAsync(repoRoot, "log", "-n", "10", "--pretty=format:%s", "--author=" + author);
            if (byAuthor.Success && byAuthor.StdOut.Trim().Length > 0) return byAuthor.StdOut.Trim();
        }
        var all = await RunAsync(repoRoot, "log", "-n", "10", "--pretty=format:%s");
        return all.Success ? all.StdOut.Trim() : "";
    }

    public static Task<GitRunResult> GetStagedStatAsync(string repoRoot)
        => RunAsync(repoRoot, "diff", "--cached", "--stat", "--no-color");

    public static Task<GitRunResult> GetStagedDiffAsync(string repoRoot)
        => RunAsync(repoRoot, "diff", "--cached", "--no-color", "--no-ext-diff", "-U3");

    private static async Task<GitRunResult> RunAsync(string workDir, params string[] args)
    {
        var run = await RunBytesAsync(workDir, args);
        return new GitRunResult(run.ExitCode, Encoding.UTF8.GetString(run.StdOut), run.StdErr);
    }

    private static async Task<(int ExitCode, byte[] StdOut, string StdErr)> RunBytesAsync(string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 git");
        using var stdout = new MemoryStream();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.BaseStream.CopyToAsync(stdout);
        var stderr = await stderrTask;
        await process.WaitForExitAsync();
        return (process.ExitCode, stdout.ToArray(), stderr);
    }
}
