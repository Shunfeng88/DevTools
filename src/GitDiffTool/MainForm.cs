using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DirectN;
using DirectN.Extensions.Com;
using WebView2;
using WebView2.Utilities;

namespace GitDiffTool;

public sealed class MainForm : Form
{
    private const string HostName = "gitdiff.internal";
    private const int MaxDiffBytes = 2 * 1024 * 1024;

    private readonly string _appFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitDiffTool");
    private readonly string _configFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool");

    private IComObject<ICoreWebView2Controller>? _controller;
    private IComObject<ICoreWebView2>? _webView;
    private CoreWebView2Events? _webEvents;

    private string? _repoRoot;
    private GitStatusResult? _status;
    private string? _selectedGroup;
    private string? _selectedPath;
    private bool _aiBusy;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public MainForm()
    {
        Text = "GitDiffTool";
        BackColor = Color.FromArgb(30, 30, 30);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1440, 900);
        ClientSize = new Size(Math.Min(1360, area.Width - 80), Math.Min(840, area.Height - 80));
        MinimumSize = new Size(1000, 620);
        StartPosition = FormStartPosition.CenterScreen;
        LoadWindowState();
        FormClosing += (_, _) => SaveWindowState();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var dark = 1;
        if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
    }

    protected override void CreateHandle()
    {
        base.CreateHandle();
        _ = InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var userDataFolder = Path.Combine(_appFolder, "WebView2");
            var webRoot = WebAssets.EnsureExtracted(_appFolder);
            using var env = await WebView2.Functions.CreateCoreWebView2EnvironmentWithOptionsAsync(null, userDataFolder, null)
                ?? throw new InvalidOperationException("创建 WebView2 环境失败");
            _controller = await env.CreateCoreWebView2ControllerAsync(Handle)
                ?? throw new InvalidOperationException("创建 WebView2 控制器失败");
            _controller.DefaultBackgroundColor = new COREWEBVIEW2_COLOR { A = 255, R = 30, G = 30, B = 30 };
            _controller.IsVisible = false;
            UpdateWebBounds();
            var webView = _controller.CoreWebView2 ?? throw new InvalidOperationException("WebView2 初始化失败");
            _webView = webView;
            using (var settings = webView.Settings)
            {
                if (settings != null)
                {
                    settings.IsBuiltInErrorPageEnabled = false;
                    settings.IsStatusBarEnabled = false;
                    settings.AreBrowserAcceleratorKeysEnabled = false;
                }
            }
            _webEvents = new CoreWebView2Events(webView);
            _webEvents.WebMessageReceived += OnWebMessageReceived;
            _webEvents.DOMContentLoaded += (_, _) =>
            {
                if (_controller != null) _controller.IsVisible = true;
            };
            webView.SetVirtualHostNameToFolderMapping(HostName, webRoot, COREWEBVIEW2_HOST_RESOURCE_ACCESS_KIND.COREWEBVIEW2_HOST_RESOURCE_ACCESS_KIND_ALLOW);
            webView.Navigate($"http://{HostName}/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "WebView2 初始化失败：" + ex.Message, "GitDiffTool", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void UpdateWebBounds()
    {
        if (_controller == null) return;
        _controller.Bounds = RECT.Sized(0, 0, ClientRectangle.Width, ClientRectangle.Height);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateWebBounds();
    }

    private void OnWebMessageReceived(object? sender, ICoreWebView2WebMessageReceivedEventArgs e)
    {
        string? json;
        try { json = e.WebMessageAsJson; } catch { return; }
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = GetString(root, "type");
            switch (type)
            {
                case "ready": _ = OnPageReadyAsync(); break;
                case "pickRepo": PickRepo(); break;
                case "refresh": _ = RefreshAsync(null); break;
                case "select": _ = OnSelectAsync(GetString(root, "group"), GetString(root, "path")); break;
                case "stage": _ = OnStageAsync(GetString(root, "path")); break;
                case "unstage": _ = OnUnstageAsync(GetString(root, "path")); break;
                case "commit": _ = OnCommitAsync(GetString(root, "message") ?? ""); break;
                case "ai": _ = OnGenerateMessageAsync(); break;
            }
        }
        catch (Exception ex)
        {
            SendToast("消息处理失败：" + ex.Message, true);
        }
    }

    private async Task OnPageReadyAsync()
    {
        var last = LoadLastRepo();
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last))
        {
            var (ok, root) = await GitService.GetRepoRootAsync(last);
            if (ok)
            {
                _repoRoot = root;
                await RefreshAsync(null, true);
                return;
            }
        }
        SendStatus();
    }

    private void PickRepo()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 Git 仓库目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            SelectedPath = _repoRoot ?? LoadLastRepo() ?? "",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _ = OpenRepoAsync(dialog.SelectedPath);
    }

    private async Task OpenRepoAsync(string folder)
    {
        var (ok, root) = await GitService.GetRepoRootAsync(folder);
        if (!ok)
        {
            SendToast("所选目录不是 Git 仓库", true);
            if (_repoRoot == null) SendStatus();
            return;
        }
        _repoRoot = root;
        _status = null;
        _selectedGroup = null;
        _selectedPath = null;
        try
        {
            Directory.CreateDirectory(_configFolder);
            File.WriteAllText(Path.Combine(_configFolder, "lastrepo.txt"), root);
        }
        catch
        {
            // 记录失败不影响使用
        }
        await RefreshAsync(null, true);
    }

    private async Task RefreshAsync(string? toastText, bool autoSelect = false)
    {
        if (_repoRoot == null)
        {
            SendStatus();
            return;
        }
        try
        {
            _status = await GitService.GetStatusAsync(_repoRoot);
            if (_selectedPath != null)
            {
                if (!FindEntry(_selectedGroup, _selectedPath, out _))
                {
                    var other = _selectedGroup == "staged" ? "unstaged" : "staged";
                    if (FindEntry(other, _selectedPath, out _)) _selectedGroup = other;
                    else { _selectedGroup = null; _selectedPath = null; }
                }
            }
            if (autoSelect && _selectedPath == null && _status.Unstaged.Count > 0)
            {
                _selectedGroup = "unstaged";
                _selectedPath = _status.Unstaged[0].Path;
            }
            SendStatus();
            if (_selectedPath != null && _selectedGroup != null) await SendDiffForSelectionAsync();
            if (toastText != null) SendToast(toastText);
        }
        catch (Exception ex)
        {
            SendToast("刷新失败：" + ex.Message, true);
        }
    }

    private bool FindEntry(string? group, string path, out GitFileEntry? entry)
    {
        entry = null;
        var status = _status;
        if (status == null || group == null) return false;
        var list = group == "staged" ? status.Staged : status.Unstaged;
        entry = list.FirstOrDefault(f => f.Path == path);
        return entry != null;
    }

    private async Task OnSelectAsync(string? group, string? path)
    {
        if (_status == null || string.IsNullOrEmpty(group) || string.IsNullOrEmpty(path)) return;
        if (!FindEntry(group, path, out _)) return;
        _selectedGroup = group;
        _selectedPath = path;
        await SendDiffForSelectionAsync();
    }

    private async Task SendDiffForSelectionAsync()
    {
        var status = _status;
        var root = _repoRoot;
        if (root == null || status == null || _selectedPath == null || _selectedGroup == null) return;
        var staged = _selectedGroup == "staged";
        if (!FindEntry(_selectedGroup, _selectedPath, out var entry) || entry == null) return;
        try
        {
            byte[] oldBytes;
            byte[] newBytes;
            if (staged)
            {
                oldBytes = entry.Code != "A" && status.HasHead
                    ? await GitService.ShowBlobAsync(root, "HEAD:" + (entry.OrigPath ?? entry.Path)) ?? []
                    : [];
                newBytes = entry.Code != "D"
                    ? await GitService.ShowBlobAsync(root, ":0:" + entry.Path) ?? []
                    : [];
            }
            else
            {
                oldBytes = entry.Code != "U"
                    ? await GitService.ShowBlobAsync(root, ":0:" + entry.Path) ?? []
                    : [];
                var fullPath = Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                newBytes = entry.Code != "D" && File.Exists(fullPath) ? await File.ReadAllBytesAsync(fullPath) : [];
            }
            if (_selectedPath != entry.Path || _selectedGroup != (staged ? "staged" : "unstaged")) return;
            if (IsBinary(oldBytes) || IsBinary(newBytes))
            {
                SendDiff(entry, staged, null, null, "二进制文件，不支持差异比较");
                return;
            }
            if (oldBytes.Length > MaxDiffBytes || newBytes.Length > MaxDiffBytes)
            {
                SendDiff(entry, staged, null, null, "文件过大（超过 2 MB），暂不支持展示差异");
                return;
            }
            SendDiff(entry, staged, DecodeText(oldBytes), DecodeText(newBytes), null);
        }
        catch (Exception ex)
        {
            SendToast("读取文件差异失败：" + ex.Message, true);
        }
    }

    private async Task OnStageAsync(string? path)
    {
        if (_repoRoot == null || _status == null || string.IsNullOrEmpty(path)) return;
        var run = await GitService.AddAsync(_repoRoot, path);
        if (!run.Success)
        {
            SendToast("暂存失败：" + Shorten(run.CombinedOutput, 400), true);
            return;
        }
        _selectedGroup = "staged";
        _selectedPath = path;
        await RefreshAsync("已暂存 " + Path.GetFileName(path));
    }

    private async Task OnUnstageAsync(string? path)
    {
        if (_repoRoot == null || _status == null || string.IsNullOrEmpty(path)) return;
        var run = await GitService.UnstageAsync(_repoRoot, path, _status.HasHead);
        if (!run.Success)
        {
            SendToast("取消暂存失败：" + Shorten(run.CombinedOutput, 400), true);
            return;
        }
        _selectedGroup = "unstaged";
        _selectedPath = path;
        await RefreshAsync("已取消暂存 " + Path.GetFileName(path));
    }

    private async Task OnCommitAsync(string rawMessage)
    {
        if (_repoRoot == null || _status == null) return;
        var message = rawMessage.Replace("\r\n", "\n").Trim();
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
            SendToast("提交成功");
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
            SendToast("已生成提交日志（模型：" + cfg.Model + "）");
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

    private static bool IsBinary(byte[] bytes)
    {
        var len = Math.Min(bytes.Length, 8000);
        for (var i = 0; i < len; i++)
        {
            if (bytes[i] == 0) return true;
        }
        return false;
    }

    private static string DecodeText(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Shorten(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    // ---------- 发往页面的消息 ----------

    private void PostJson(Action<Utf8JsonWriter> build)
    {
        var webView = _webView;
        if (webView == null) return;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            build(w);
            w.WriteEndObject();
        }
        try
        {
            webView.PostWebMessageAsJson(Encoding.UTF8.GetString(ms.ToArray()));
        }
        catch
        {
            // 页面尚未就绪时丢弃
        }
    }

    private void SendStatus()
    {
        PostJson(w =>
        {
            w.WriteString("type", "status");
            if (_repoRoot == null)
            {
                w.WriteNull("repoPath");
                w.WriteNull("repoName");
                w.WriteString("branch", "");
                w.WriteBoolean("hasHead", false);
            }
            else
            {
                w.WriteString("repoPath", _repoRoot);
                w.WriteString("repoName", Path.GetFileName(_repoRoot.TrimEnd('\\', '/')));
                w.WriteString("branch", _status?.Branch ?? "");
                w.WriteBoolean("hasHead", _status?.HasHead ?? false);
            }
            WriteFiles(w, "staged", _status?.Staged ?? []);
            WriteFiles(w, "unstaged", _status?.Unstaged ?? []);
            w.WriteStartObject("selected");
            if (_selectedPath != null && _selectedGroup != null)
            {
                w.WriteString("group", _selectedGroup);
                w.WriteString("path", _selectedPath);
            }
            w.WriteEndObject();
        });
    }

    private static void WriteFiles(Utf8JsonWriter w, string name, List<GitFileEntry> files)
    {
        w.WriteStartArray(name);
        foreach (var file in files)
        {
            w.WriteStartObject();
            w.WriteString("path", file.Path);
            w.WriteString("code", file.Code);
            if (file.OrigPath != null) w.WriteString("origPath", file.OrigPath);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private void SendDiff(GitFileEntry entry, bool staged, string? leftText, string? rightText, string? message)
    {
        PostJson(w =>
        {
            w.WriteString("type", "diff");
            w.WriteString("group", staged ? "staged" : "unstaged");
            w.WriteString("path", entry.Path);
            w.WriteString("leftLabel", staged ? "HEAD" : "索引");
            w.WriteString("rightLabel", staged ? "索引" : "工作树");
            if (message != null) w.WriteString("message", message);
            w.WriteString("leftText", leftText ?? "");
            w.WriteString("rightText", rightText ?? "");
        });
    }

    private void SendToast(string text, bool error = false)
    {
        PostJson(w =>
        {
            w.WriteString("type", "toast");
            w.WriteString("text", text);
            w.WriteBoolean("error", error);
        });
    }

    private void SendAiBusy(bool busy)
    {
        PostJson(w =>
        {
            w.WriteString("type", "aiBusy");
            w.WriteBoolean("busy", busy);
        });
    }

    private void SendSetCommitMessage(string text)
    {
        PostJson(w =>
        {
            w.WriteString("type", "setCommitMessage");
            w.WriteString("text", text);
        });
    }

    private void SendCommitResult(bool ok, string output)
    {
        PostJson(w =>
        {
            w.WriteString("type", "commitResult");
            w.WriteBoolean("ok", ok);
            w.WriteString("output", Shorten(output, 8000));
        });
    }

    // ---------- 配置持久化 ----------

    private static string LoadLastRepo()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool", "lastrepo.txt");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static string WindowStateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool", "window.txt");

    private void LoadWindowState()
    {
        try
        {
            if (!File.Exists(WindowStateFile)) return;
            var parts = File.ReadAllText(WindowStateFile).Split(';');
            if (parts.Length < 5) return;
            if (!int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y)
                || !int.TryParse(parts[2], out var width) || !int.TryParse(parts[3], out var height)) return;
            if (width < MinimumSize.Width || height < MinimumSize.Height) return;
            var bounds = new Rectangle(x, y, width, height);
            if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            if (parts[4] == "1") WindowState = FormWindowState.Maximized;
        }
        catch
        {
            // 状态文件损坏时回退默认居中窗口
        }
    }

    private void SaveWindowState()
    {
        try
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var maximized = WindowState == FormWindowState.Maximized ? "1" : "0";
            Directory.CreateDirectory(_configFolder);
            File.WriteAllText(WindowStateFile, $"{bounds.X};{bounds.Y};{bounds.Width};{bounds.Height};{maximized}");
        }
        catch
        {
            // 写入失败不影响退出
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _webEvents?.Dispose();
            _webEvents = null;
            Interlocked.Exchange(ref _webView, null)?.Dispose();
            var controller = Interlocked.Exchange(ref _controller, null);
            if (controller != null)
            {
                try { controller.Close(false); } catch { }
                controller.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
