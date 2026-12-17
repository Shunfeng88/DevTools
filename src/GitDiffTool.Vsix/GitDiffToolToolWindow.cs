using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace GitDiffTool.Vsix;

[Guid(ToolWindowGuidString)]
public sealed class GitDiffToolToolWindow : ToolWindowPane
{
    public const string ToolWindowGuidString = "a1d4f8b2-6c3e-4e9a-b7d1-5f2c8e6a9d31";

    public GitDiffToolToolWindow() : base(null)
    {
        Caption = "GitDiff 更改";
        Content = new DiffHostControl("changes", GitDiffToolPackage.Session.OnMessage);
        GitDiffToolPackage.Log("ToolWindow ctor");
    }

    public override void OnToolWindowCreated()
    {
        base.OnToolWindowCreated();
        GitDiffToolPackage.Log("ToolWindow OnToolWindowCreated");
    }

    protected override void Dispose(bool disposing)
    {
        GitDiffToolPackage.Log("ToolWindow Dispose disposing=" + disposing);
        base.Dispose(disposing);
    }
}
