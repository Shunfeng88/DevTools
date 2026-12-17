using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace GitDiffTool.Vsix;

internal sealed class DiffHostControl : UserControl
{
    private static bool _loaderPathSet;
    private readonly Grid _root = new Grid();
    private readonly DispatcherTimer _guardTimer;
    private readonly Action<DiffHostControl, string> _onMessage;
    private WebView2 _webView;
    private IntPtr _webViewHwnd;
    private bool _busy;
    private bool _shutdown;
    private string _lastDiffSig;
    private string _lastStatusSig;

    public string View { get; }
    public string DocKey { get; set; }

    public DiffHostControl(string view, Action<DiffHostControl, string> onMessage)
    {
        View = view;
        _onMessage = onMessage;
        Content = _root;
        _guardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _guardTimer.Tick += OnGuardTick;
        _guardTimer.Start();
        Loaded += (s, e) => EnsureWebView();
        Unloaded += OnUnloaded;
        GitDiffToolPackage.Log("DiffHostControl ctor view=" + view);
    }

    private void OnGuardTick(object sender, EventArgs e)
    {
        EnsureWebView();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 标签页隐藏/切换会触发 Unloaded，不能在这里销毁 WebView，否则回到标签会重新加载并跳回顶部。
    }

    public void Shutdown()
    {
        _shutdown = true;
        _guardTimer.Stop();
        _webViewHwnd = IntPtr.Zero;
        DisposeWebView();
    }

    private async void EnsureWebView()
    {
        if (_shutdown) return;
        if (_busy) return;
        if (!IsVisible) return;
        var src = PresentationSource.FromVisual(this) as HwndSource;
        var hwnd = src?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;
        var alive = _webView != null && _webView.CoreWebView2 != null && _webViewHwnd == hwnd;
        if (alive) return;
        if (_webView != null)
        {
            GitDiffToolPackage.Log("webview lost (hwnd change or core null), recreate view=" + View);
            DisposeWebView();
        }
        _busy = true;
        try
        {
            _webViewHwnd = hwnd;
            var wv = new WebView2();
            _root.Children.Add(wv);
            _webView = wv;
            _lastDiffSig = null;
            _lastStatusSig = null;
            GitDiffToolPackage.Log("webview creating view=" + View + " hwnd=0x" + hwnd.ToString("X"));
            var appFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitDiffTool", "vsix");
            var webRoot = WebAssets.EnsureExtracted(appFolder);
            var extensionDir = Path.GetDirectoryName(typeof(DiffHostControl).Assembly.Location);
            var loaderDir = Path.Combine(extensionDir, "runtimes", "win-x64", "native");
            if (!_loaderPathSet && Directory.Exists(loaderDir))
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderDir);
                _loaderPathSet = true;
            }
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(appFolder, "WebView2"), null);
            await wv.EnsureCoreWebView2Async(env);
            if (!ReferenceEquals(_webView, wv) || wv.CoreWebView2 == null) return;
            var core = wv.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += OnWebMessageReceived;
            core.SetVirtualHostNameToFolderMapping("gitdiff.internal", webRoot, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("http://gitdiff.internal/index.html?view=" + View);
            GitDiffToolPackage.Log("WebView2 navigated view=" + View);
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("WebView2 init failed view=" + View + ": " + ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private void DisposeWebView()
    {
        var wv = _webView;
        _webView = null;
        if (wv == null) return;
        try
        {
            _root.Children.Remove(wv);
            wv.Dispose();
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("webview dispose failed: " + ex.Message);
        }
    }

    public void PostJson(string json)
    {
        if (_shutdown) return;
        var core = _webView?.CoreWebView2;
        if (core == null || json == null) return;
        try
        {
            core.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("PostJson failed: " + ex.Message);
        }
    }

    public void PostStatusJson(string json)
    {
        if (_shutdown) return;
        var core = _webView?.CoreWebView2;
        if (core == null || json == null) return;
        if (json == _lastStatusSig) return;
        _lastStatusSig = json;
        try { core.PostWebMessageAsJson(json); } catch (Exception ex) { GitDiffToolPackage.Log("PostStatusJson failed: " + ex.Message); }
    }

    public void PostDiffJson(string json, string signature)
    {
        if (_shutdown) return;
        var core = _webView?.CoreWebView2;
        if (core == null || json == null) return;
        if (signature == _lastDiffSig) return;
        _lastDiffSig = signature;
        try { core.PostWebMessageAsJson(json); } catch (Exception ex) { GitDiffToolPackage.Log("PostDiffJson failed: " + ex.Message); }
    }

    private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var json = e.WebMessageAsJson;
        if (!string.IsNullOrEmpty(json)) _onMessage?.Invoke(this, json);
    }
}
