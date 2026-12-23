using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace GitCommitAi.Vsix;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideAutoLoad(UIContextGuids80.SolutionExists, PackageAutoLoadFlags.BackgroundLoad)]
[Guid(PackageGuidString)]
public sealed class GitCommitAiPackage : AsyncPackage
{
    public const string PackageGuidString = "5e7b1c3a-9d2f-4a6e-8b4c-2f1d7a9e6c30";

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        Log("InitializeAsync begin");
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var uiShell = await GetServiceAsync(typeof(SVsUIShell)) as IVsUIShell;
        GitChangesAiLog.StartInjector(this, uiShell);
        Log("InitializeAsync done");
    }

    internal static void Log(string text)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitCommitAi");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "log.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine);
        }
        catch
        {
            // 记录失败忽略
        }
    }
}
