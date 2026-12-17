using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace GitDiffTool.Vsix;

internal sealed class GitSession
{
    private const int MaxDiffBytes = 2 * 1024 * 1024;
    private readonly IVsUIShell _uiShell;
    private readonly AsyncPackage _package;
    private readonly EnvDTE.DTE _dte;
    private DiffHostControl _diffControl;
    private string _diffPath;
    private string _diffGroup;
    private readonly Dictionary<string, FileFormatInfo> _fileFormats = new Dictionary<string, FileFormatInfo>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirtyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _editTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TaskCompletionSource<bool>> _saveWaiters = new Dictionary<int, TaskCompletionSource<bool>>();
    private int _reqIdSeq;
    private DiffHostControl _changesControl;
    private string _repoRoot;
    private GitStatusResult _status;
    private string _selectedGroup;
    private string _selectedPath;
    private bool _aiBusy;
    private FileSystemWatcher _watcher;
    private Timer _debounceTimer;
    private readonly object _debounceLock = new object();
    private DateTime _lastOwnOpUtc = DateTime.MinValue;

    private sealed class FileFormatInfo
    {
        public Encoding Encoding = new UTF8Encoding(false);
        public bool HasBom;
        public bool Crlf;
    }

    private sealed class DiffHunkInfo
    {
        public int OldStart, OldEnd, NewStart, NewEnd;
    }

    private sealed class ParsedHunkRaw
    {
        public int OldStart, OldCount, NewStart, NewCount;
        public int ChangedOldStart, ChangedOldCount, ChangedNewStart, ChangedNewCount;
        public string PatchBlock;
    }

    private sealed class ParsedUnifiedDiff
    {
        public string Header = "";
        public readonly List<ParsedHunkRaw> Hunks = new List<ParsedHunkRaw>();
    }

    public GitSession(IVsUIShell uiShell, AsyncPackage package, EnvDTE.DTE dte)
    {
        _uiShell = uiShell;
        _package = package;
        _dte = dte;
    }

    // ---------- 消息入口 ----------

    public void OnMessage(DiffHostControl source, string json)
    {
        try
        {
            var msg = ParseJson(json);
            if (msg == null) return;
            var type = Str(msg, "type");
            if (type == null) return;
            if (source.View == "changes")
            {
                _changesControl = source;
                HandleChangesMessage(type, msg);
            }
            else if (source.View == "diff")
            {
                HandleDiffMessage(source, type, msg);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OnMessage failed: " + ex);
        }
    }

    private void HandleChangesMessage(string type, Dictionary<string, object> msg)
    {
        switch (type)
        {
            case "ready":
                RunOnMain(async () => { await EnsureRepoAsync(); await RefreshAsync(null); });
                break;
            case "pickRepo":
                RunOnMain(PickRepoAsync);
                break;
            case "refresh":
                RunOnMain(() => RefreshAsync(null, true));
                break;
            case "select":
                var selGroup = Str(msg, "group") ?? "unstaged";
                var selPath = Str(msg, "path");
                RunOnMain(async () =>
                {
                    if (_status == null || !FindEntry(selGroup, selPath, out _)) return;
                    _selectedGroup = selGroup;
                    _selectedPath = selPath;
                    await OpenDocumentAsync(selGroup, selPath);
                    SendStatus();
                });
                break;
            case "stage":
                var stagePath = Str(msg, "path");
                RunOnMain(() => OnStageAsync(stagePath));
                break;
            case "discardFile":
                var discardPath = Str(msg, "path");
                RunOnMain(() => OnDiscardFileAsync(discardPath));
                break;
            case "unstage":
                var unstagePath = Str(msg, "path");
                RunOnMain(() => OnUnstageAsync(unstagePath));
                break;
            case "commit":
                var message = Str(msg, "message") ?? "";
                RunOnMain(() => OnCommitAsync(message));
                break;
            case "ai":
                RunOnMain(OnGenerateMessageAsync);
                break;
            case "pull":
            case "push":
            case "sync":
                RunOnMain(() => OnRemoteOpAsync(type));
                break;
        }
    }

    private void HandleDiffMessage(DiffHostControl source, string type, Dictionary<string, object> msg)
    {
        var path = source.DocKey;
        switch (type)
        {
            case "ready":
                RunOnMain(() => SendDiffForPathAsync(path));
                break;
            case "stage":
                RunOnMain(() => OnStageAsync(Str(msg, "path") ?? path));
                break;
            case "unstage":
                RunOnMain(() => OnUnstageAsync(Str(msg, "path") ?? path));
                break;
            case "edit":
                {
                    var text = Str(msg, "text");
                    if (text != null && path != null)
                    {
                        _editTexts[path] = text;
                        _lastOwnOpUtc = DateTime.UtcNow;
                    }
                }
                break;
            case "dirty":
                if (path != null)
                {
                    var dirty = Bool(msg, "dirty", true);
                    if (dirty) _dirtyPaths.Add(path); else _dirtyPaths.Remove(path);
                    UpdateDocCaption(path, dirty);
                }
                break;
            case "save":
                {
                    var text = Str(msg, "text");
                    var reqId = IntOr(msg, "reqId", -1);
                    RunOnMain(() => HandleSaveAsync(source, path, text ?? "", reqId));
                }
                break;
            case "saveNoop":
                ResolveWaiter(IntOr(msg, "reqId", -1), false);
                break;
            case "stageHunk":
            case "unstageHunk":
            case "discardHunk":
                {
                    var hp = Str(msg, "path") ?? path;
                    var idx = IntOr(msg, "hunkIndex", -1);
                    RunOnMain(() => OnHunkOpAsync(type, hp, idx));
                }
                break;
            case "discardFile":
                {
                    var dp = Str(msg, "path") ?? path;
                    RunOnMain(() => OnDiscardFileAsync(dp));
                }
                break;
            case "gotoFile":
                {
                    var gp = Str(msg, "path") ?? path;
                    var line = IntOr(msg, "line", 1);
                    RunOnMain(() => { GotoFile(gp, line); return Task.CompletedTask; });
                }
                break;
        }
    }

    private void RunOnMain(Func<Task> action)
    {
        _ = _package.JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
                await action();
            }
            catch (Exception ex)
            {
                GitDiffToolPackage.Log("op failed: " + ex);
                SendToast("操作失败：" + ex.Message, true);
            }
        });
    }

    // ---------- 保存 / 脏状态 ----------

    private async Task HandleSaveAsync(DiffHostControl source, string path, string text, int reqId)
    {
        if (string.IsNullOrEmpty(path) || _repoRoot == null)
        {
            SendSaved(source, false, "未打开仓库", reqId >= 0);
            ResolveWaiter(reqId, false);
            return;
        }
        var err = WriteWorktreeFile(path, text);
        if (err != null)
        {
            SendSaved(source, false, err, reqId >= 0);
            ResolveWaiter(reqId, false);
            return;
        }
        _editTexts.Remove(path);
        SendSaved(source, true, null, reqId >= 0);
        ResolveWaiter(reqId, true);
        await RefreshAsync(null, false, false, path);
    }

    private void SendSaved(DiffHostControl source, bool ok, string error, bool auto)
    {
        if (source == null) return;
        var json = "{\"type\":\"saved\",\"ok\":" + (ok ? "true" : "false") + ",\"auto\":" + (auto ? "true" : "false");
        if (error != null) json += ",\"error\":\"" + J(error) + "\"";
        json += "}";
        source.PostJson(json);
    }

    private string WriteWorktreeFile(string path, string text)
    {
        try
        {
            var full = Path.Combine(_repoRoot, path.Replace('/', Path.DirectorySeparatorChar));
            var norm = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            FileFormatInfo fmt;
            if (!_fileFormats.TryGetValue(path, out fmt)) fmt = new FileFormatInfo();
            File.WriteAllBytes(full, EncodeWorktree(norm, fmt));
            _dirtyPaths.Remove(path);
            UpdateDocCaption(path, false);
            _lastOwnOpUtc = DateTime.UtcNow;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void UpdateDocCaption(string path, bool dirty)
    {
        try
        {
            var moniker = EnsureMonikerFile(path);
            SetDocumentCaption(moniker, "GitDiff 差异 - " + Path.GetFileName(path) + (dirty ? " *" : ""));
        }
        catch
        {
            // 忽略
        }
    }

    private async Task FlushDirtyDocsAsync()
    {
        if (_dirtyPaths.Count == 0) return;
        foreach (var path in new List<string>(_dirtyPaths))
        {
            if (_diffControl == null || path != _diffPath)
            {
                _dirtyPaths.Remove(path);
                continue;
            }
            var reqId = ++_reqIdSeq;
            var tcs = new TaskCompletionSource<bool>();
            _saveWaiters[reqId] = tcs;
            _diffControl.PostJson("{\"type\":\"requestSave\",\"reqId\":" + reqId + "}");
            var done = await Task.WhenAny(tcs.Task, Task.Delay(3000));
            _saveWaiters.Remove(reqId);
            if (done != tcs.Task) GitDiffToolPackage.Log("flush save timeout " + path);
        }
    }

    private void ResolveWaiter(int reqId, bool ok)
    {
        if (reqId < 0) return;
        TaskCompletionSource<bool> tcs;
        if (_saveWaiters.TryGetValue(reqId, out tcs)) tcs.TrySetResult(ok);
    }

    // ---------- 仓库 ----------

    private async Task EnsureRepoAsync()
    {
        if (_repoRoot != null && Directory.Exists(_repoRoot)) return;
        try
        {
            var sol = _dte != null ? _dte.Solution : null;
            if (sol != null && !string.IsNullOrEmpty(sol.FullName))
            {
                var dir = Path.GetDirectoryName(sol.FullName);
                if (!string.IsNullOrEmpty(dir))
                {
                    var r = await GitService.GetRepoRootAsync(dir);
                    if (r.Key)
                    {
                        _repoRoot = r.Value;
                        SaveLastRepo(_repoRoot);
                        AttachWatcher(_repoRoot);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("EnsureRepo solution failed: " + ex.Message);
        }
        var last = LoadLastRepo();
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last))
        {
            var r = await GitService.GetRepoRootAsync(last);
            if (r.Key)
            {
                _repoRoot = r.Value;
                AttachWatcher(_repoRoot);
            }
        }
    }

    private async Task PickRepoAsync()
    {
        try
        {
            await FlushDirtyDocsAsync();
            IntPtr owner = IntPtr.Zero;
            try { _uiShell.GetDialogOwnerHwnd(out owner); } catch { }
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择 Git 仓库目录",
                ShowNewFolderButton = false,
                SelectedPath = _repoRoot ?? "",
            })
            {
                var result = owner != IntPtr.Zero
                    ? dialog.ShowDialog(new OwnerWindow(owner))
                    : dialog.ShowDialog();
                if (result != System.Windows.Forms.DialogResult.OK) return;
                await OpenRepoAsync(dialog.SelectedPath);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("PickRepo failed: " + ex);
            SendToast("选择仓库失败：" + ex.Message, true);
        }
    }

    private sealed class OwnerWindow : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; private set; }
        public OwnerWindow(IntPtr handle) { Handle = handle; }
    }

    private async Task OpenRepoAsync(string folder)
    {
        var r = await GitService.GetRepoRootAsync(folder);
        if (!r.Key)
        {
            SendToast("所选目录不是 Git 仓库", true);
            if (_repoRoot == null) SendStatus();
            return;
        }
        _repoRoot = r.Value;
        _status = null;
        _selectedGroup = null;
        _selectedPath = null;
        SaveLastRepo(_repoRoot);
        AttachWatcher(_repoRoot);
        await RefreshAsync(null);
    }

    // ---------- 自动刷新 ----------

    private void AttachWatcher(string root)
    {
        DetachWatcher();
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName,
            };
            watcher.Changed += OnFsEvent;
            watcher.Created += OnFsEvent;
            watcher.Deleted += OnFsEvent;
            watcher.Renamed += OnFsEvent;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            lock (_debounceLock)
            {
                if (_debounceTimer == null) _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("watcher attach failed: " + ex.Message);
        }
    }

    private void DetachWatcher()
    {
        try
        {
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }
        }
        catch
        {
            // 忽略
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        try
        {
            var p = e.FullPath ?? "";
            if (!IsRelevantPath(p)) return;
            ScheduleExternalRefresh();
        }
        catch
        {
            // 忽略
        }
    }

    private static bool IsRelevantPath(string full)
    {
        var norm = full.Replace('/', '\\');
        var idx = norm.IndexOf("\\.git\\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var rel = norm.Substring(idx + 6);
            if (rel.StartsWith("objects\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (rel.StartsWith("logs\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (rel.StartsWith("hooks\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (rel.StartsWith("worktrees\\", StringComparison.OrdinalIgnoreCase)) return false;
            return rel.Equals("index", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("HEAD", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("packed-refs", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("refs\\", StringComparison.OrdinalIgnoreCase);
        }
        var name = Path.GetFileName(norm);
        if (name.Length == 0) return false;
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.StartsWith("~", StringComparison.Ordinal)) return false;
        return true;
    }

    private void ScheduleExternalRefresh()
    {
        lock (_debounceLock)
        {
            if (_debounceTimer == null) return;
            _debounceTimer.Change(600, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed(object state)
    {
        if ((DateTime.UtcNow - _lastOwnOpUtc).TotalMilliseconds < 1500) return;
        RunOnMain(async () =>
        {
            if (_repoRoot == null) return;
            if ((DateTime.UtcNow - _lastOwnOpUtc).TotalMilliseconds < 1500) return;
            await RefreshAsync(null, false, true);
        });
    }

    // ---------- 状态刷新 ----------

    private async Task RefreshAsync(string toastText, bool flushDirty = false, bool skipDirtyDocsDiff = false, string skipDiffPath = null)
    {
        if (flushDirty) await FlushDirtyDocsAsync();
        if (_repoRoot == null)
        {
            SendStatus();
            return;
        }
        try
        {
            _lastOwnOpUtc = DateTime.UtcNow;
            _status = await GitService.GetStatusAsync(_repoRoot);
            _lastOwnOpUtc = DateTime.UtcNow;
            if (_selectedPath != null)
            {
                if (!FindEntry(_selectedGroup, _selectedPath, out _))
                {
                    var other = _selectedGroup == "staged" ? "unstaged" : "staged";
                    if (FindEntry(other, _selectedPath, out _)) _selectedGroup = other;
                    else { _selectedGroup = null; _selectedPath = null; }
                }
            }
            SendStatus();
            if (_diffControl != null && _diffPath != null)
            {
                var path = _diffPath;
                if (path != skipDiffPath && !(skipDirtyDocsDiff && _dirtyPaths.Contains(path)))
                {
                    await SendDiffForPathAsync(path);
                }
            }
            if (toastText != null) SendToast(toastText, false);
        }
        catch (Exception ex)
        {
            SendToast("刷新失败：" + ex.Message, true);
        }
    }

    private void SetDiffGroup(string path, string group)
    {
        if (_diffPath == path) _diffGroup = group;
    }

    private bool FindEntry(string group, string path, out GitFileEntry entry)
    {
        entry = null;
        var status = _status;
        if (status == null || group == null || path == null) return false;
        var list = group == "staged" ? status.Staged : status.Unstaged;
        entry = list.FirstOrDefault(f => f.Path == path);
        return entry != null;
    }

    // ---------- 文档管理 ----------

    public void RegisterDocumentControl(string path, DiffHostControl control)
    {
        _diffControl = control;
        if (string.IsNullOrEmpty(_diffPath) && !string.IsNullOrEmpty(path)) _diffPath = path;
    }

    public void OnDocumentClosed(string path)
    {
        try
        {
            if (_dirtyPaths.Contains(path) && _repoRoot != null)
            {
                string text;
                if (_editTexts.TryGetValue(path, out text))
                {
                    WriteWorktreeFile(path, text);
                    GitDiffToolPackage.Log("doc closed with unsaved edits, auto saved " + path);
                }
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OnDocumentClosed save failed: " + ex);
        }
        _dirtyPaths.Remove(path);
        _editTexts.Remove(path);
        if (path == _diffPath || string.IsNullOrEmpty(path))
        {
            _diffControl = null;
            _diffPath = null;
            _diffGroup = null;
        }
        GitDiffToolPackage.Log("doc closed " + path);
    }

    private async Task OpenDocumentAsync(string group, string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (_dirtyPaths.Count > 0) await FlushDirtyDocsAsync();
            _diffPath = path;
            _diffGroup = group ?? "unstaged";
            var moniker = EnsureMonikerFile(path);
            GitDiffToolPackage.Log("DTE OpenFile " + path);
            var win = _dte.ItemOperations.OpenFile(moniker, EnvDTE.Constants.vsViewKindPrimary);
            if (win != null) UpdateDocCaption(path, _dirtyPaths.Contains(path));
            if (_diffControl != null)
            {
                _diffControl.DocKey = path;
                await SendDiffForPathAsync(path);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OpenFile failed: " + ex);
            SendToast("打开差异失败：" + ex.Message, true);
        }
    }

    private string EnsureMonikerFile(string path)
    {
        var docDir = Path.Combine(Path.GetTempPath(), "GitDiffTool", "docs");
        Directory.CreateDirectory(docDir);
        var moniker = Path.Combine(docDir, "diff" + DiffEditorFactory.Extension);
        try
        {
            if (!File.Exists(moniker) || File.ReadAllText(moniker) != (path ?? "")) File.WriteAllText(moniker, path ?? "");
        }
        catch
        {
            // 忽略
        }
        return moniker;
    }

    private void SetDocumentCaption(string moniker, string caption)
    {
        try
        {
            IEnumWindowFrames frames;
            _uiShell.GetDocumentWindowEnum(out frames);
            if (frames == null) return;
            var arr = new IVsWindowFrame[1];
            uint fetched;
            while (frames.Next(1, arr, out fetched) == 0 && fetched == 1)
            {
                var frame = arr[0];
                if (frame == null) continue;
                object docObj;
                frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out docObj);
                var docPath = docObj as string;
                if (!string.Equals(docPath, moniker, StringComparison.OrdinalIgnoreCase)) continue;
                frame.SetProperty((int)__VSFPROPID.VSFPROPID_OwnerCaption, caption);
                return;
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("SetDocumentCaption failed: " + ex.Message);
        }
    }

    public string GetKeyForMoniker(string moniker)
    {
        if (string.IsNullOrEmpty(moniker)) return null;
        try
        {
            if (File.Exists(moniker)) return File.ReadAllText(moniker).Trim();
        }
        catch
        {
            // 忽略
        }
        return null;
    }

    private void GotoFile(string path, int line)
    {
        if (_repoRoot == null || string.IsNullOrEmpty(path)) return;
        try
        {
            var full = Path.Combine(_repoRoot, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                SendToast("源文件不存在：" + path, true);
                return;
            }
            _dte.ItemOperations.OpenFile(full, EnvDTE.Constants.vsViewKindPrimary);
            var doc = _dte.ActiveDocument;
            if (doc != null)
            {
                var sel = doc.Selection as EnvDTE.TextSelection;
                if (sel != null) sel.GotoLine(Math.Max(1, line), true);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("GotoFile failed: " + ex);
            SendToast("打开源文件失败：" + ex.Message, true);
        }
    }

    // ---------- 差异装载 ----------

    private async Task SendDiffForPathAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (_diffControl == null || path != _diffPath) return;
        var control = _diffControl;
        var status = _status;
        var root = _repoRoot;
        if (status == null || root == null) return;
        var group = _diffGroup ?? "unstaged";
        GitFileEntry entry;
        if (!FindEntry(group, path, out entry))
        {
            var other = group == "staged" ? "unstaged" : "staged";
            if (FindEntry(other, path, out entry))
            {
                group = other;
                _diffGroup = group;
            }
            else
            {
                SendDiffMessage(control, group, new GitFileEntry { Path = path, Code = "M" }, null, null, "该文件当前没有可比较的差异");
                return;
            }
        }
        var staged = group == "staged";
        try
        {
            _lastOwnOpUtc = DateTime.UtcNow;
            byte[] oldBytes;
            byte[] newBytes;
            if (staged)
            {
                oldBytes = entry.Code != "A" && status.HasHead
                    ? await GitService.ShowBlobAsync(root, "HEAD:" + (entry.OrigPath ?? entry.Path)) ?? new byte[0]
                    : new byte[0];
                newBytes = entry.Code != "D"
                    ? await GitService.ShowBlobAsync(root, ":0:" + entry.Path) ?? new byte[0]
                    : new byte[0];
            }
            else
            {
                oldBytes = entry.Code != "U"
                    ? await GitService.ShowBlobAsync(root, ":0:" + entry.Path) ?? new byte[0]
                    : new byte[0];
                var fullPath = Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                newBytes = entry.Code != "D" && File.Exists(fullPath)
                    ? await Task.Run(() => File.ReadAllBytes(fullPath))
                    : new byte[0];
            }
            if (IsBinary(oldBytes) || IsBinary(newBytes))
            {
                SendDiffMessage(control, group, entry, null, null, "二进制文件，不支持差异比较");
                return;
            }
            if (oldBytes.Length > MaxDiffBytes || newBytes.Length > MaxDiffBytes)
            {
                SendDiffMessage(control, group, entry, null, null, "文件过大（超过 2 MB），暂不支持展示差异");
                return;
            }
            var oldText = DecodeRepoText(oldBytes);
            string newText;
            if (!staged)
            {
                FileFormatInfo fmt;
                newText = DecodeWorktree(newBytes, out fmt);
                if (fmt != null) _fileFormats[entry.Path] = fmt;
            }
            else
            {
                newText = DecodeRepoText(newBytes);
            }
            var editable = !staged && entry.Code != "D";
            var hunkActions = entry.Code == "M";
            var hunks = new List<DiffHunkInfo>();
            if (hunkActions)
            {
                var diffRun = await GitService.GetFileDiffAsync(root, staged, entry.Path);
                _lastOwnOpUtc = DateTime.UtcNow;
                var parsed = ParseUnifiedDiff(diffRun.StdOut ?? "");
                foreach (var h in parsed.Hunks)
                {
                    hunks.Add(new DiffHunkInfo
                    {
                        OldStart = h.ChangedOldStart,
                        OldEnd = h.ChangedOldStart + h.ChangedOldCount,
                        NewStart = h.ChangedNewStart,
                        NewEnd = h.ChangedNewStart + h.ChangedNewCount,
                    });
                }
            }
            else
            {
                List<string> oldLines, newLines;
                bool oldTrail, newTrail;
                SplitText(oldText, out oldLines, out oldTrail);
                SplitText(newText, out newLines, out newTrail);
                if (oldLines.Count > 0 || newLines.Count > 0)
                {
                    hunks.Add(new DiffHunkInfo { OldStart = 0, OldEnd = oldLines.Count, NewStart = 0, NewEnd = newLines.Count });
                }
            }
            SendDiffMessage(control, group, entry, oldText, newText, null, hunks, editable, hunkActions);
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("SendDiff failed: " + ex);
            SendToast("读取文件差异失败：" + ex.Message, true);
        }
    }

    private void SendDiffMessage(DiffHostControl target, string group, GitFileEntry entry, string leftText, string rightText, string message, List<DiffHunkInfo> hunks = null, bool editable = false, bool hunkActions = false)
    {
        var staged = group == "staged";
        var json = "{\"type\":\"diff\",\"group\":\"" + J(staged ? "staged" : "unstaged") + "\",\"path\":\"" + J(entry.Path) + "\"," +
                   "\"leftLabel\":\"" + (staged ? "HEAD" : "索引") + "\",\"rightLabel\":\"" + (staged ? "索引" : "工作树") + "\"";
        if (message != null)
        {
            json += ",\"message\":\"" + J(message) + "\"";
        }
        else
        {
            json += ",\"editable\":" + (editable ? "true" : "false") + ",\"hunkActions\":" + (hunkActions ? "true" : "false");
            json += ",\"hunks\":";
            if (hunks == null || hunks.Count == 0) json += "[]";
            else
            {
                var parts = new List<string>();
                foreach (var h in hunks)
                    parts.Add("{\"oldStart\":" + h.OldStart + ",\"oldEnd\":" + h.OldEnd + ",\"newStart\":" + h.NewStart + ",\"newEnd\":" + h.NewEnd + "}");
                json += "[" + string.Join(",", parts) + "]";
            }
        }
        json += ",\"leftText\":\"" + J(leftText ?? "") + "\",\"rightText\":\"" + J(rightText ?? "") + "\"}";
        var signature = message != null
            ? "M|" + group + "|" + message
            : "D|" + group + "|" + Sig(leftText) + "|" + Sig(rightText);
        target.PostDiffJson(json, signature);
    }

    private static string Sig(string text)
    {
        using (var sha = System.Security.Cryptography.SHA1.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
            return BitConverter.ToString(hash, 0, 8).Replace("-", "");
        }
    }

    // ---------- 逐块操作 ----------

    private async Task OnRemoteOpAsync(string op)
    {
        if (_repoRoot == null || _status == null) return;
        await FlushDirtyDocsAsync();
        _lastOwnOpUtc = DateTime.UtcNow;
        try
        {
            GitRunResult run;
            if (op == "pull" || op == "sync")
            {
                SendToast("正在拉取…", false);
                run = await GitService.PullAsync(_repoRoot);
                _lastOwnOpUtc = DateTime.UtcNow;
                if (!run.Success)
                {
                    SendToast("拉取失败：" + Shorten(run.CombinedOutput, 400), true);
                    await RefreshAsync(null);
                    return;
                }
            }
            if (op == "push" || op == "sync")
            {
                SendToast("正在推送…", false);
                run = await GitService.PushAsync(_repoRoot);
                _lastOwnOpUtc = DateTime.UtcNow;
                if (!run.Success)
                {
                    SendToast("推送失败：" + Shorten(run.CombinedOutput, 400), true);
                    await RefreshAsync(null);
                    return;
                }
            }
            await RefreshAsync(op == "pull" ? "拉取完成" : (op == "push" ? "推送完成" : "同步完成"));
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OnRemoteOp failed: " + ex);
            SendToast("操作失败：" + ex.Message, true);
        }
    }

    private async Task OnHunkOpAsync(string type, string path, int hunkIndex)
    {
        if (_repoRoot == null || string.IsNullOrEmpty(path)) return;
        await FlushDirtyDocsAsync();
        _lastOwnOpUtc = DateTime.UtcNow;
        try
        {
            if (type == "stageHunk" || type == "unstageHunk")
            {
                var stagedGroup = type == "unstageHunk";
                var diffRun = await GitService.GetFileDiffAsync(_repoRoot, stagedGroup, path);
                var parsed = ParseUnifiedDiff(diffRun.StdOut ?? "");
                if (hunkIndex < 0 || hunkIndex >= parsed.Hunks.Count)
                {
                    SendToast("块已过期，请重试", true);
                    await SendDiffForPathAsync(path);
                    return;
                }
                var patch = parsed.Header + parsed.Hunks[hunkIndex].PatchBlock;
                var apply = await GitService.ApplyCachedPatchAsync(_repoRoot, patch, stagedGroup);
                if (!apply.Success)
                {
                    SendToast((stagedGroup ? "取消暂存区块失败：" : "暂存区块失败：") + Shorten(apply.CombinedOutput, 400), true);
                    return;
                }
                if (!stagedGroup) SetDiffGroup(path, "staged"); else SetDiffGroup(path, "unstaged");
                await RefreshAsync(stagedGroup ? "已取消暂存区块" : "已暂存区块");
                return;
            }
            if (type == "discardHunk")
            {
                var diffRun = await GitService.GetFileDiffAsync(_repoRoot, false, path);
                var parsed = ParseUnifiedDiff(diffRun.StdOut ?? "");
                if (hunkIndex < 0 || hunkIndex >= parsed.Hunks.Count)
                {
                    SendToast("块已过期，请重试", true);
                    await SendDiffForPathAsync(path);
                    return;
                }
                var h = parsed.Hunks[hunkIndex];
                var oldBytes = await GitService.ShowBlobAsync(_repoRoot, ":0:" + path) ?? new byte[0];
                var full = Path.Combine(_repoRoot, path.Replace('/', Path.DirectorySeparatorChar));
                var newBytes = File.Exists(full) ? File.ReadAllBytes(full) : new byte[0];
                var oldText = DecodeRepoText(oldBytes);
                FileFormatInfo fmt;
                var newText = DecodeWorktree(newBytes, out fmt);
                List<string> oldLines, newLines;
                bool oldTrail, newTrail;
                SplitText(oldText, out oldLines, out oldTrail);
                SplitText(newText, out newLines, out newTrail);
                var os = h.ChangedOldStart;
                var oe = os + h.ChangedOldCount;
                var ns = h.ChangedNewStart;
                var ne = ns + h.ChangedNewCount;
                if (os < 0 || oe > oldLines.Count || ns < 0 || ne > newLines.Count)
                {
                    SendToast("块定位失败，请刷新后重试", true);
                    await SendDiffForPathAsync(path);
                    return;
                }
                var merged = new List<string>();
                for (var i = 0; i < ns; i++) merged.Add(newLines[i]);
                for (var i = os; i < oe; i++) merged.Add(oldLines[i]);
                for (var i = ne; i < newLines.Count; i++) merged.Add(newLines[i]);
                var newFullText = string.Join("\n", merged) + (newTrail && merged.Count > 0 ? "\n" : "");
                File.WriteAllBytes(full, EncodeWorktree(newFullText, fmt));
                _dirtyPaths.Remove(path);
                _editTexts.Remove(path);
                UpdateDocCaption(path, false);
                SendToast("已丢弃区块", false);
                await RefreshAsync(null);
                return;
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OnHunkOp failed: " + ex);
            SendToast("块操作失败：" + ex.Message, true);
        }
    }

    // ---------- 文件操作 ----------

    private async Task OnDiscardFileAsync(string path)
    {
        if (_repoRoot == null || _status == null || string.IsNullOrEmpty(path)) return;
        GitFileEntry entry;
        if (!FindEntry("unstaged", path, out entry))
        {
            SendToast("该文件没有未暂存的更改", true);
            return;
        }
        _lastOwnOpUtc = DateTime.UtcNow;
        try
        {
            if (entry.Code == "U")
            {
                var full = Path.Combine(_repoRoot, path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full)) File.Delete(full);
            }
            else
            {
                var run = await GitService.RestoreWorktreeAsync(_repoRoot, path);
                if (!run.Success)
                {
                    SendToast("撤消失败：" + Shorten(run.CombinedOutput, 400), true);
                    return;
                }
            }
            _dirtyPaths.Remove(path);
            _editTexts.Remove(path);
            SendToast("已撤消 " + Path.GetFileName(path) + " 的更改", false);
            await RefreshAsync(null);
            GitFileEntry dummy;
            if (!FindEntry("staged", path, out dummy) && !FindEntry("unstaged", path, out dummy))
            {
                if (_diffPath == path) CloseDocument(path);
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("OnDiscardFile failed: " + ex);
            SendToast("撤消失败：" + ex.Message, true);
        }
    }

    private void CloseDocument(string path)
    {
        try
        {
            var moniker = EnsureMonikerFile(path);
            IEnumWindowFrames frames;
            _uiShell.GetDocumentWindowEnum(out frames);
            if (frames == null) return;
            var arr = new IVsWindowFrame[1];
            uint fetched;
            while (frames.Next(1, arr, out fetched) == 0 && fetched == 1)
            {
                var frame = arr[0];
                if (frame == null) continue;
                object docObj;
                frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out docObj);
                if (string.Equals(docObj as string, moniker, StringComparison.OrdinalIgnoreCase))
                {
                    frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("CloseDocument failed: " + ex.Message);
        }
    }

    private async Task OnStageAsync(string path)
    {
        if (_repoRoot == null || _status == null || string.IsNullOrEmpty(path)) return;
        await FlushDirtyDocsAsync();
        _lastOwnOpUtc = DateTime.UtcNow;
        var run = await GitService.AddAsync(_repoRoot, path);
        if (!run.Success)
        {
            SendToast("暂存失败：" + Shorten(run.CombinedOutput, 400), true);
            return;
        }
        _selectedGroup = "staged";
        _selectedPath = path;
        SetDiffGroup(path, "staged");
        await RefreshAsync("已暂存 " + Path.GetFileName(path));
    }

    private async Task OnUnstageAsync(string path)
    {
        if (_repoRoot == null || _status == null || string.IsNullOrEmpty(path)) return;
        await FlushDirtyDocsAsync();
        _lastOwnOpUtc = DateTime.UtcNow;
        var run = await GitService.UnstageAsync(_repoRoot, path, _status.HasHead);
        if (!run.Success)
        {
            SendToast("取消暂存失败：" + Shorten(run.CombinedOutput, 400), true);
            return;
        }
        _selectedGroup = "unstaged";
        _selectedPath = path;
        SetDiffGroup(path, "unstaged");
        await RefreshAsync("已取消暂存 " + Path.GetFileName(path));
    }

    private async Task OnCommitAsync(string rawMessage)
    {
        if (_repoRoot == null || _status == null) return;
        await FlushDirtyDocsAsync();
        var message = (rawMessage ?? "").Replace("\r\n", "\n").Trim();
        if (message.Length == 0)
        {
            SendToast("请输入提交信息", true);
            return;
        }
        if (_status.Staged.Count == 0)
        {
            SendToast("暂存区没有可提交的更改", true);
            return;
        }
        try
        {
            _lastOwnOpUtc = DateTime.UtcNow;
            var run = await GitService.CommitAsync(_repoRoot, message + "\n");
            if (!run.Success)
            {
                SendCommitResult(false, run.CombinedOutput);
                SendToast("提交失败", true);
                return;
            }
            _selectedGroup = null;
            _selectedPath = null;
            SendCommitResult(true, "");
            await RefreshAsync(null);
            SendToast("提交成功", false);
        }
        catch (Exception ex)
        {
            SendToast("提交失败：" + ex.Message, true);
        }
    }

    private async Task OnGenerateMessageAsync()
    {
        if (_aiBusy || _repoRoot == null || _status == null) return;
        if (_status.Staged.Count == 0)
        {
            SendToast("暂存区没有改动，不生成提交日志", true);
            return;
        }
        _aiBusy = true;
        SendAiBusy(true);
        try
        {
            var cfg = AiClient.LoadConfig() ?? throw new InvalidOperationException("未找到模型配置（~/.qoder/settings.json 或 %APPDATA%\\GitDiffTool\\ai.json）");
            var stat = (await GitService.GetStagedStatAsync(_repoRoot)).StdOut;
            var diff = (await GitService.GetStagedDiffAsync(_repoRoot)).StdOut;
            var user = await GitService.GetUserNameAsync(_repoRoot);
            var history = await GitService.GetRecentSubjectsAsync(_repoRoot, user);
            var prompt = AiClient.BuildUserPrompt(history, stat, diff);
            var text = await AiClient.GenerateAsync(cfg, AiClient.SystemPrompt, prompt, CancellationToken.None);
            SendSetCommitMessage(text);
            SendToast("已生成提交日志（模型：" + cfg.Model + "）", false);
        }
        catch (Exception ex)
        {
            SendToast("生成失败：" + ex.Message, true);
        }
        finally
        {
            _aiBusy = false;
            SendAiBusy(false);
        }
    }

    // ---------- 统一 diff 解析 ----------

    private static ParsedUnifiedDiff ParseUnifiedDiff(string text)
    {
        var result = new ParsedUnifiedDiff();
        if (string.IsNullOrEmpty(text)) return result;
        var lines = text.Split('\n');
        var firstHunk = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("@@ ", StringComparison.Ordinal)) { firstHunk = i; break; }
        }
        if (firstHunk < 0) return result;
        var headerLines = new List<string>();
        for (var i = 0; i < firstHunk; i++) headerLines.Add(lines[i]);
        result.Header = string.Join("\n", headerLines) + "\n";
        var hunkRegex = new Regex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
        var idx = firstHunk;
        while (idx < lines.Length)
        {
            if (!lines[idx].StartsWith("@@ ", StringComparison.Ordinal)) { idx++; continue; }
            var m = hunkRegex.Match(lines[idx]);
            if (!m.Success) { idx++; continue; }
            var oldStart = int.Parse(m.Groups[1].Value);
            var oldCount = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;
            var newStart = int.Parse(m.Groups[3].Value);
            var newCount = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 1;
            var bodyStart = idx;
            var end = idx + 1;
            while (end < lines.Length && !lines[end].StartsWith("@@ ", StringComparison.Ordinal)) end++;
            var leading = 0;
            var seenChange = false;
            var removed = 0;
            var added = 0;
            for (var j = bodyStart + 1; j < end; j++)
            {
                var ln = lines[j];
                if (ln.Length == 0) continue;
                if (ln[0] == '\\') continue;
                var c = ln[0];
                if (c == ' ' && !seenChange) leading++;
                else if (c == '-') { seenChange = true; removed++; }
                else if (c == '+') { seenChange = true; added++; }
                else if (c == ' ') { seenChange = true; }
            }
            var blockEnd = end;
            while (blockEnd > bodyStart + 1 && lines[blockEnd - 1].Length == 0) blockEnd--;
            var blockLines = new List<string>();
            for (var j = bodyStart; j < blockEnd; j++) blockLines.Add(lines[j]);
            var block = string.Join("\n", blockLines);
            if (!block.EndsWith("\n", StringComparison.Ordinal)) block += "\n";
            result.Hunks.Add(new ParsedHunkRaw
            {
                OldStart = oldStart,
                OldCount = oldCount,
                NewStart = newStart,
                NewCount = newCount,
                ChangedOldStart = oldCount == 0 ? oldStart : oldStart - 1 + leading,
                ChangedOldCount = removed,
                ChangedNewStart = newCount == 0 ? newStart : newStart - 1 + leading,
                ChangedNewCount = added,
                PatchBlock = block,
            });
            idx = end;
        }
        return result;
    }

    // ---------- 编码 / 文本 ----------

    private static bool TryDecodeStrictUtf8(byte[] bytes, out string text)
    {
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch
        {
            text = null;
            return false;
        }
    }

    private static FileFormatInfo DetectFormat(byte[] bytes)
    {
        var info = new FileFormatInfo();
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            info.HasBom = true;
            info.Encoding = new UTF8Encoding(false);
        }
        else
        {
            string tmp;
            info.Encoding = TryDecodeStrictUtf8(bytes, out tmp) ? new UTF8Encoding(false) : Encoding.GetEncoding("GB18030");
        }
        for (var i = 0; i < bytes.Length - 1; i++)
        {
            if (bytes[i] == 0x0D && bytes[i + 1] == 0x0A) { info.Crlf = true; break; }
        }
        return info;
    }

    private static string DecodeRepoText(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static string DecodeWorktree(byte[] bytes, out FileFormatInfo fmt)
    {
        fmt = DetectFormat(bytes);
        string text;
        if (!TryDecodeStrictUtf8(bytes, out text)) text = Encoding.GetEncoding("GB18030").GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static byte[] EncodeWorktree(string normalizedText, FileFormatInfo fmt)
    {
        var text = normalizedText;
        if (fmt != null && fmt.Crlf) text = text.Replace("\n", "\r\n");
        var bytes = (fmt != null ? fmt.Encoding : new UTF8Encoding(false)).GetBytes(text);
        if (fmt != null && fmt.HasBom)
        {
            var all = new byte[3 + bytes.Length];
            all[0] = 0xEF;
            all[1] = 0xBB;
            all[2] = 0xBF;
            Buffer.BlockCopy(bytes, 0, all, 3, bytes.Length);
            return all;
        }
        return bytes;
    }

    private static void SplitText(string text, out List<string> lines, out bool trailingNewline)
    {
        lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            trailingNewline = false;
            return;
        }
        trailingNewline = text[text.Length - 1] == '\n';
        var arr = text.Split('\n');
        var count = trailingNewline ? arr.Length - 1 : arr.Length;
        for (var i = 0; i < count; i++) lines.Add(arr[i]);
    }

    private static bool IsBinary(byte[] bytes)
    {
        var len = Math.Min(bytes.Length, 8000);
        for (var i = 0; i < len; i++)
        {
            if (bytes[i] == 0) return true;
        }
        return false;
    }

    // ---------- 消息发送 ----------

    private void SendStatus()
    {
        var target = _changesControl;
        if (target == null) return;
        var json = "{\"type\":\"status\"";
        if (_repoRoot == null)
        {
            json += ",\"repoPath\":null,\"repoName\":null,\"branch\":\"\",\"hasHead\":false";
        }
        else
        {
            json += ",\"repoPath\":\"" + J(_repoRoot) + "\",\"repoName\":\"" + J(Path.GetFileName(_repoRoot.TrimEnd('\\', '/'))) + "\",\"branch\":\"" + J(_status != null ? _status.Branch : "") + "\",\"hasHead\":" + ((_status != null && _status.HasHead) ? "true" : "false");
        }
        json += ",\"staged\":" + FilesJson(_status != null ? _status.Staged : null);
        json += ",\"unstaged\":" + FilesJson(_status != null ? _status.Unstaged : null);
        json += ",\"selected\":";
        if (_selectedPath != null && _selectedGroup != null)
            json += "{\"group\":\"" + J(_selectedGroup) + "\",\"path\":\"" + J(_selectedPath) + "\"}";
        else json += "{}";
        json += "}";
        target.PostStatusJson(json);
    }

    private static string FilesJson(List<GitFileEntry> files)
    {
        if (files == null || files.Count == 0) return "[]";
        var parts = new List<string>();
        foreach (var f in files)
        {
            var item = "{\"path\":\"" + J(f.Path) + "\",\"code\":\"" + J(f.Code) + "\"";
            if (f.OrigPath != null) item += ",\"origPath\":\"" + J(f.OrigPath) + "\"";
            item += "}";
            parts.Add(item);
        }
        return "[" + string.Join(",", parts) + "]";
    }

    private void SendToast(string text, bool error)
    {
        var json = "{\"type\":\"toast\",\"text\":\"" + J(text) + "\",\"error\":" + (error ? "true" : "false") + "}";
        if (_changesControl != null) _changesControl.PostJson(json);
        if (_diffControl != null && !ReferenceEquals(_diffControl, _changesControl)) _diffControl.PostJson(json);
    }

    private void SendAiBusy(bool busy)
    {
        var target = _changesControl;
        if (target != null) target.PostJson("{\"type\":\"aiBusy\",\"busy\":" + (busy ? "true" : "false") + "}");
    }

    private void SendSetCommitMessage(string text)
    {
        var target = _changesControl;
        if (target != null) target.PostJson("{\"type\":\"setCommitMessage\",\"text\":\"" + J(text) + "\"}");
    }

    private void SendCommitResult(bool ok, string output)
    {
        var target = _changesControl;
        if (target != null) target.PostJson("{\"type\":\"commitResult\",\"ok\":" + (ok ? "true" : "false") + ",\"output\":\"" + J(Shorten(output, 8000)) + "\"}");
    }

    // ---------- 工具函数 ----------

    private static Dictionary<string, object> ParseJson(string json)
    {
        try
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
        }
        catch
        {
            return null;
        }
    }

    private static string Str(Dictionary<string, object> d, string key)
    {
        object v;
        return d.TryGetValue(key, out v) ? v as string : null;
    }

    private static int IntOr(Dictionary<string, object> d, string key, int def)
    {
        object v;
        if (!d.TryGetValue(key, out v) || v == null) return def;
        try { return Convert.ToInt32(v); } catch { return def; }
    }

    private static bool Bool(Dictionary<string, object> d, string key, bool def)
    {
        object v;
        if (!d.TryGetValue(key, out v) || v == null) return def;
        try { return Convert.ToBoolean(v); } catch { return def; }
    }

    private static string LoadLastRepo()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool", "vsix-lastrepo.txt");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static void SaveLastRepo(string root)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "vsix-lastrepo.txt"), root);
        }
        catch
        {
            // 忽略
        }
    }

    private static string Hash8(string text)
    {
        using (var sha = System.Security.Cryptography.SHA1.Create())
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var hash = sha.ComputeHash(bytes);
            return BitConverter.ToString(hash, 0, 4).Replace("-", "");
        }
    }

    private static string Shorten(string text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t.Substring(0, max) + "…";
    }

    private static string J(string s)
    {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }
}
