using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace GitCommitAi.Vsix;

internal static class GitChangesAiLog
{
    private const string GitChangesToolWindowGuid = "1C64B9C2-E352-428E-A56D-0ACE190B99A6";
    private const string CommitTextBoxName = "commentTextBox";
    private const string AiButtonTag = "GitCommitAi.AiWriteLog";
    private static bool _busy;
    private static DispatcherTimer _timer;
    private static bool _injectFailedLogged;
    private static Button _aiButton;

    public static void StartInjector(GitCommitAiPackage package, IVsUIShell uiShell)
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (s, e) => EnsureButton(package, uiShell);
        _timer.Start();
    }

    public static void Start(GitCommitAiPackage package)
    {
        _ = package.JoinableTaskFactory.RunAsync(async () =>
        {
            if (_busy) return;
            _busy = true;
            IVsStatusbar statusBar = null;
            try
            {
                await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                SetButtonBusy(true);
                GitCommitAiPackage.Log("ai write log invoked");
                var uiShell = await package.GetServiceAsync(typeof(SVsUIShell)) as IVsUIShell;
                statusBar = await package.GetServiceAsync(typeof(SVsStatusbar)) as IVsStatusbar;
                statusBar?.SetText("AI写日志：正在读取改动…");
                var dte = await package.GetServiceAsync(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
                var repoRoot = await ResolveRepoRootAsync(dte);
                if (repoRoot == null)
                {
                    statusBar?.SetText("");
                    await ShowMessageAsync(package, "未找到 Git 仓库：当前解决方案目录不在任何 Git 仓库中");
                    return;
                }
                var statTask = GitService.GetStagedStatAsync(repoRoot);
                var diffTask = GitService.GetStagedDiffAsync(repoRoot);
                var userTask = GitService.GetUserNameAsync(repoRoot);
                var statRun = await statTask;
                if (!statRun.Success)
                    throw new InvalidOperationException("读取暂存区改动失败：" + statRun.CombinedOutput.Trim());
                if (string.IsNullOrWhiteSpace(statRun.StdOut))
                {
                    statusBar?.SetText("");
                    await ShowMessageAsync(package, "暂存区没有改动，不生成提交日志");
                    return;
                }
                statusBar?.SetText("AI写日志：正在生成提交日志…");
                var cfg = AiClient.LoadConfig() ?? throw new InvalidOperationException("未找到模型配置（~/.qoder/settings.json 或 %APPDATA%\\GitDiffTool\\ai.json）");
                var diff = (await diffTask).StdOut;
                var user = await userTask;
                var history = await GitService.GetRecentSubjectsAsync(repoRoot, user);
                var prompt = AiClient.BuildUserPrompt(history, statRun.StdOut, diff);
                var text = await AiClient.GenerateAsync(cfg, AiClient.SystemPrompt, prompt, CancellationToken.None);
                await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!SetCommitMessage(uiShell, text))
                    throw new InvalidOperationException("未找到 Git 更改页的提交消息框，请在“Git 更改”窗口打开时重试");
                statusBar?.SetText("AI写日志：已生成提交日志（模型：" + cfg.Model + "）");
            }
            catch (Exception ex)
            {
                GitCommitAiPackage.Log("ai write log failed: " + ex);
                try
                {
                    if (statusBar != null)
                    {
                        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                        statusBar.SetText("");
                    }
                }
                catch
                {
                }
                await ShowMessageAsync(package, "AI写日志失败：" + ex.Message);
            }
            finally
            {
                try
                {
                    await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                    SetButtonBusy(false);
                }
                catch
                {
                }
                _busy = false;
            }
        });
    }

    private static async Task<string> ResolveRepoRootAsync(EnvDTE.DTE dte)
    {
        try
        {
            var solution = dte?.Solution;
            if (solution == null || string.IsNullOrEmpty(solution.FullName)) return null;
            var dir = Path.GetDirectoryName(solution.FullName);
            if (string.IsNullOrEmpty(dir)) return null;
            var r = await GitService.GetRepoRootAsync(dir);
            return r.Key ? r.Value : null;
        }
        catch (Exception ex)
        {
            GitCommitAiPackage.Log("resolve repo failed: " + ex.Message);
            return null;
        }
    }

    private static void EnsureButton(GitCommitAiPackage package, IVsUIShell uiShell)
    {
        try
        {
            var root = GetGitChangesContentRoot(uiShell);
            if (root == null) return;
            var panel = FindActionsPanel(root);
            if (panel == null) return;
            var grid = VisualTreeHelper.GetParent(panel) as Grid;
            Panel container = grid != null ? (Panel)grid : panel;
            foreach (UIElement child in container.Children)
            {
                var existing = child as FrameworkElement;
                if (existing != null && object.Equals(existing.Tag, AiButtonTag))
                {
                    _aiButton = existing as Button;
                    ApplyButtonState(_aiButton, _busy);
                    return;
                }
            }
            var template = (FindByName(root, "abortButton") ?? FindByName(root, "commitToAllButton")) as Button;
            var button = CreateAiButton(template, package);
            if (grid != null)
            {
                Grid.SetColumn(button, grid.ColumnDefinitions.Count > 1 ? 1 : 0);
                button.HorizontalAlignment = HorizontalAlignment.Right;
            }
            container.Children.Add(button);
            _aiButton = button;
            ApplyButtonState(_aiButton, _busy);
        }
        catch (Exception ex)
        {
            if (!_injectFailedLogged)
            {
                _injectFailedLogged = true;
                GitCommitAiPackage.Log("inject ai button failed: " + ex);
            }
        }
    }

    private static Button CreateAiButton(Button template, GitCommitAiPackage package)
    {
        Button button = null;
        if (template != null)
        {
            try { button = Activator.CreateInstance(template.GetType(), true) as Button; } catch { }
        }
        if (button == null) button = new Button();
        if (template != null && template.Style != null) button.Style = template.Style;
        button.Content = "AI写日志";
        button.Tag = AiButtonTag;
        button.Margin = new Thickness(12, 0, 0, 0);
        button.MinHeight = 23;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.ToolTip = "根据暂存区改动生成提交日志并填入上方提交消息框";
        button.Click += (s, e) => Start(package);
        return button;
    }

    private static void SetButtonBusy(bool busy)
    {
        ApplyButtonState(_aiButton, busy);
    }

    private static void ApplyButtonState(Button button, bool busy)
    {
        if (button == null) return;
        button.IsEnabled = !busy;
        button.Content = busy ? "生成中…" : "AI写日志";
    }

    private static Panel FindActionsPanel(DependencyObject root)
    {
        var anchor = FindByName(root, "amendCheckBox") ?? FindByName(root, "commitButton");
        if (anchor == null) return null;
        DependencyObject current = anchor;
        while (current != null)
        {
            var panel = current as WrapPanel;
            if (panel != null) return panel;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static bool SetCommitMessage(IVsUIShell uiShell, string text)
    {
        var root = GetGitChangesContentRoot(uiShell);
        var textBox = root == null ? null : FindTextBox(root);
        if (textBox == null) return false;
        textBox.Text = text;
        try
        {
            var binding = textBox.GetBindingExpression(TextBox.TextProperty);
            if (binding != null) binding.UpdateSource();
        }
        catch
        {
            // 绑定立即回写失败时，等待绑定的 Delay 自动回写
        }
        try
        {
            textBox.Focus();
            textBox.CaretIndex = textBox.Text.Length;
        }
        catch
        {
        }
        return true;
    }

    private static DependencyObject GetGitChangesContentRoot(IVsUIShell uiShell)
    {
        try
        {
            if (uiShell == null) return null;
            var guid = new Guid(GitChangesToolWindowGuid);
            IVsWindowFrame frame;
            if (uiShell.FindToolWindow(0u, ref guid, out frame) != 0 || frame == null) return null;
            if (frame.IsVisible() != 0) return null;
            object docView;
            frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out docView);
            var pane = docView as ToolWindowPane;
            return pane != null ? pane.Content as DependencyObject : null;
        }
        catch (Exception ex)
        {
            GitCommitAiPackage.Log("find git changes window failed: " + ex.Message);
            return null;
        }
    }

    private static TextBox FindTextBox(DependencyObject node)
    {
        var textBox = node as TextBox;
        if (textBox != null && textBox.Name == CommitTextBoxName) return textBox;
        if (!(node is Visual) && !(node is System.Windows.Media.Media3D.Visual3D)) return null;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var found = FindTextBox(VisualTreeHelper.GetChild(node, i));
            if (found != null) return found;
        }
        return null;
    }

    private static FrameworkElement FindByName(DependencyObject node, string name)
    {
        var element = node as FrameworkElement;
        if (element != null && element.Name == name) return element;
        if (!(node is Visual) && !(node is System.Windows.Media.Media3D.Visual3D)) return null;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var found = FindByName(VisualTreeHelper.GetChild(node, i), name);
            if (found != null) return found;
        }
        return null;
    }

    private static async Task ShowMessageAsync(GitCommitAiPackage package, string message)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            VsShellUtilities.ShowMessageBox(package, message, "GitCommitAi", OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }
        catch (Exception ex)
        {
            GitCommitAiPackage.Log("show message failed: " + ex.Message);
        }
    }
}
