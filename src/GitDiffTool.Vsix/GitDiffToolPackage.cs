using System;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace GitDiffTool.Vsix;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideToolWindow(typeof(GitDiffToolToolWindow), Style = VsDockStyle.Tabbed)]
[ProvideEditorExtension(typeof(DiffEditorFactory), DiffEditorFactory.Extension, 0x40)]
[Guid(PackageGuidString)]
public sealed class GitDiffToolPackage : AsyncPackage
{
    public const string PackageGuidString = "b7a3c9e2-4f6d-4c1a-9e2b-8d5f1a7c3e60";
    public const string CmdSetGuidString = "f2c5e8a1-3b7d-4c9e-8a2f-1d6b9c4e7a50";
    private const int ShowWindowCommandId = 0x0100;

    internal static GitSession Session;

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        Log("InitializeAsync begin");
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        RegisterEditorFactory(new DiffEditorFactory(this));
        var uiShell = await GetServiceAsync(typeof(SVsUIShell)) as IVsUIShell;
        var dte = await GetServiceAsync(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
        Session = new GitSession(uiShell, this, dte);
        var commandService = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
        if (commandService != null)
        {
            var commandId = new CommandID(new Guid(CmdSetGuidString), ShowWindowCommandId);
            commandService.AddCommand(new MenuCommand(OnShowWindowCommand, commandId));
            Log("command registered");
        }
        Log("InitializeAsync done");
    }

    private void OnShowWindowCommand(object sender, EventArgs e)
    {
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                Log("command invoked");
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                var pane = await ShowToolWindowAsync(typeof(GitDiffToolToolWindow), 0, true, DisposalToken);
                var frame = pane?.Frame as IVsWindowFrame;
                Log("command show done pane=" + (pane == null ? "null" : pane.GetType().Name) + " frame=" + (frame == null ? "null" : frame.IsVisible().ToString()));
                if (frame != null)
                {
                    var hr = frame.Show();
                    Log("command frame.Show hr=0x" + hr.ToString("X") + " visible=" + frame.IsVisible());
                }
            }
            catch (Exception ex)
            {
                Log("command show failed: " + ex);
            }
        });
    }

    internal static void Log(string text)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitDiffTool", "vsix");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "log.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine);
        }
        catch
        {
            // 记录失败忽略
        }
    }
}
