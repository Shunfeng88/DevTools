using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GitCommitAi.Vsix;

internal sealed class GitFileEntry
{
    public string Path;
    public string Code;
    public string OrigPath;
}

internal sealed class GitStatusResult
{
    public string Branch = "";
    public bool HasHead;
    public readonly List<GitFileEntry> Staged = new List<GitFileEntry>();
    public readonly List<GitFileEntry> Unstaged = new List<GitFileEntry>();
}

internal sealed class GitRunResult
{
    public int ExitCode;
    public string StdOut = "";
    public string StdErr = "";

    public bool Success { get { return ExitCode == 0; } }

    public string CombinedOutput
    {
        get
        {
            var err = (StdErr ?? "").Trim();
            var output = (StdOut ?? "").Trim();
            if (err.Length == 0) return output;
            if (output.Length == 0) return err;
            return output + Environment.NewLine + err;
        }
    }
}

internal static class GitService
{
    public static async Task<KeyValuePair<bool, string>> GetRepoRootAsync(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return new KeyValuePair<bool, string>(false, "");
        var run = await RunAsync(folder, "rev-parse", "--show-toplevel");
        if (!run.Success) return new KeyValuePair<bool, string>(false, "");
        var root = run.StdOut.Trim();
        if (root.Length == 0 || !Directory.Exists(root)) return new KeyValuePair<bool, string>(false, "");
        return new KeyValuePair<bool, string>(true, root);
    }

    public static async Task<GitStatusResult> GetStatusAsync(string repoRoot)
    {
        var result = new GitStatusResult();
        result.Branch = await GetBranchAsync(repoRoot);
        result.HasHead = await HasHeadAsync(repoRoot);
        var run = await RunBytesAsync(repoRoot, "status", "--porcelain=v1", "-z", "--untracked-files=all");
        if (run.Item1 != 0) throw new InvalidOperationException(run.Item3.Trim());
        var parts = Encoding.UTF8.GetString(run.Item2).Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var item = parts[i];
            if (item.Length < 4) continue;
            var x = item[0];
            var y = item[1];
            var path = item.Substring(3);
            string origPath = null;
            if (x == 'R' || x == 'C' || y == 'R' || y == 'C')
            {
                if (i + 1 < parts.Length && parts[i + 1].Length > 0) origPath = parts[++i];
            }
            if (x == '?' && y == '?')
            {
                result.Unstaged.Add(new GitFileEntry { Path = path, Code = "U", OrigPath = null });
                continue;
            }
            if (x != ' ' && x != '!') result.Staged.Add(new GitFileEntry { Path = path, Code = x.ToString(), OrigPath = origPath });
            if (y != ' ' && y != '!') result.Unstaged.Add(new GitFileEntry { Path = path, Code = y.ToString(), OrigPath = null });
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

    public static async Task<byte[]> ShowBlobAsync(string repoRoot, string spec)
    {
        var run = await RunBytesAsync(repoRoot, "cat-file", "-p", spec);
        return run.Item1 == 0 ? run.Item2 : null;
    }

    public static Task<GitRunResult> AddAsync(string repoRoot, string path)
    {
        return RunAsync(repoRoot, "add", "--", path);
    }

    public static Task<GitRunResult> UnstageAsync(string repoRoot, string path, bool hasHead)
    {
        return hasHead
            ? RunAsync(repoRoot, "restore", "--staged", "--", path)
            : RunAsync(repoRoot, "rm", "--cached", "-q", "--", path);
    }

    public static Task<GitRunResult> RestoreWorktreeAsync(string repoRoot, string path)
    {
        return RunAsync(repoRoot, "restore", "--worktree", "--", path);
    }

    public static Task<GitRunResult> AddPathsAsync(string repoRoot, IEnumerable<string> paths)
    {
        var list = new List<string> { "add", "--" };
        list.AddRange(paths);
        return RunAsync(repoRoot, list.ToArray());
    }

    public static Task<GitRunResult> UnstagePathsAsync(string repoRoot, IEnumerable<string> paths, bool hasHead)
    {
        var list = new List<string>();
        if (hasHead) { list.Add("restore"); list.Add("--staged"); list.Add("--"); }
        else { list.Add("rm"); list.Add("--cached"); list.Add("-q"); list.Add("--"); }
        list.AddRange(paths);
        return RunAsync(repoRoot, list.ToArray());
    }

    public static Task<GitRunResult> PullAsync(string repoRoot)
    {
        return RunAsync(repoRoot, "pull", "--no-edit");
    }

    public static Task<GitRunResult> PushAsync(string repoRoot)
    {
        return RunAsync(repoRoot, "push");
    }

    public static async Task<GitRunResult> CommitAsync(string repoRoot, string message)
    {
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gitdiff-msg-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(tmp, message, new UTF8Encoding(false));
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

    public static async Task<string> GetRecentSubjectsAsync(string repoRoot, string author)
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
    {
        return RunAsync(repoRoot, "diff", "--cached", "--stat", "--no-color");
    }

    public static Task<GitRunResult> GetStagedDiffAsync(string repoRoot)
    {
        return RunAsync(repoRoot, "diff", "--cached", "--no-color", "--no-ext-diff", "-U3");
    }

    public static Task<GitRunResult> GetFileDiffAsync(string repoRoot, bool staged, string path)
    {
        return staged
            ? RunAsync(repoRoot, "diff", "--cached", "--no-color", "--no-ext-diff", "--ignore-space-at-eol", "-U0", "--", path)
            : RunAsync(repoRoot, "diff", "--no-color", "--no-ext-diff", "--ignore-space-at-eol", "-U0", "--", path);
    }

    public static Task<GitRunResult> ApplyCachedPatchAsync(string repoRoot, string patch, bool reverse)
    {
        return reverse
            ? RunAsyncWithInput(repoRoot, patch, "apply", "--cached", "--reverse", "--unidiff-zero", "--recount", "--whitespace=nowarn")
            : RunAsyncWithInput(repoRoot, patch, "apply", "--cached", "--unidiff-zero", "--recount", "--whitespace=nowarn");
    }

    private static async Task<GitRunResult> RunAsync(string workDir, params string[] args)
    {
        var run = await RunBytesAsync(workDir, args);
        return new GitRunResult
        {
            ExitCode = run.Item1,
            StdOut = Encoding.UTF8.GetString(run.Item2),
            StdErr = run.Item3,
        };
    }

    private static async Task<GitRunResult> RunAsyncWithInput(string workDir, string input, params string[] args)
    {
        var list = new List<string>(args);
        var run = await Task.Run(() => RunBytes(workDir, list, input));
        return new GitRunResult
        {
            ExitCode = run.Item1,
            StdOut = Encoding.UTF8.GetString(run.Item2),
            StdErr = run.Item3,
        };
    }

    private static Task<Tuple<int, byte[], string>> RunBytesAsync(string workDir, params string[] args)
    {
        var list = new List<string>(args);
        return Task.Run(() => RunBytes(workDir, list, null));
    }

    private static Tuple<int, byte[], string> RunBytes(string workDir, List<string> args, string stdinText)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinText != null,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var sbArgs = new StringBuilder();
        sbArgs.Append("-c core.quotepath=false");
        foreach (var arg in args)
        {
            sbArgs.Append(' ');
            sbArgs.Append(QuoteArg(arg));
        }
        psi.Arguments = sbArgs.ToString();
        psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
        using (var process = Process.Start(psi))
        {
            if (process == null) throw new InvalidOperationException("无法启动 git");
            var stderr = new StringBuilder();
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
            process.BeginErrorReadLine();
            if (stdinText != null)
            {
                var bytes = new UTF8Encoding(false).GetBytes(stdinText);
                process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                process.StandardInput.BaseStream.Flush();
                process.StandardInput.Close();
            }
            using (var stdout = new MemoryStream())
            {
                process.StandardOutput.BaseStream.CopyTo(stdout);
                process.WaitForExit();
                return Tuple.Create(process.ExitCode, stdout.ToArray(), stderr.ToString());
            }
        }
    }

    private static string QuoteArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        if (arg.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); backslashes = 0; continue; }
            if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
            sb.Append(c);
        }
        if (backslashes > 0) sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
