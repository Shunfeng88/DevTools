using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.TextManager.Interop;

namespace GitDiffTool.Vsix;

[ComVisible(true)]
internal sealed class DiffDocumentPane : WindowPane
{
    private readonly string _key;
    private DiffHostControl _control;

    public DiffDocumentPane(string key, string moniker, IVsTextLines textBuffer) : base(null)
    {
        _key = key;
        GitDiffToolPackage.Log("DiffDocumentPane ctor " + key);
    }

    protected override void Initialize()
    {
        base.Initialize();
        _control = new DiffHostControl("diff", GitDiffToolPackage.Session.OnMessage) { DocKey = _key };
        GitDiffToolPackage.Session?.RegisterDocumentControl(_key, _control);
        Content = _control;
    }

    protected override void OnClose()
    {
        GitDiffToolPackage.Log("DiffDocumentPane OnClose " + _key);
        try { _control?.Shutdown(); } catch { }
        base.OnClose();
        GitDiffToolPackage.Session?.OnDocumentClosed(_key);
    }
}
