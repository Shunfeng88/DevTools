using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using IOleServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace GitDiffTool.Vsix;

[Guid(FactoryGuidString)]
[ComVisible(true)]
public sealed class DiffEditorFactory : IVsEditorFactory, IDisposable
{
    public const string FactoryGuidString = "8f0c3d6e-2b4a-4e9f-9c1d-7a5b3e2f6d90";
    public const string Extension = ".gdt";
    private ServiceProvider _vsServiceProvider;

    public DiffEditorFactory(Package package)
    {
        if (package == null) throw new ArgumentNullException("package");
    }

    public int SetSite(IOleServiceProvider psp)
    {
        _vsServiceProvider = new ServiceProvider(psp);
        return VSConstants.S_OK;
    }

    public object GetService(Type serviceType)
    {
        return _vsServiceProvider.GetService(serviceType);
    }

    public int MapLogicalView(ref Guid rguidLogicalView, out string pbstrPhysicalView)
    {
        pbstrPhysicalView = null;
        if (VSConstants.LOGVIEWID_Primary == rguidLogicalView) return VSConstants.S_OK;
        return VSConstants.E_NOTIMPL;
    }

    public int Close()
    {
        return VSConstants.S_OK;
    }

    public int CreateEditorInstance(
        uint grfCreateDoc,
        string pszMkDocument,
        string pszPhysicalView,
        IVsHierarchy pvHier,
        uint itemid,
        IntPtr punkDocDataExisting,
        out IntPtr ppunkDocView,
        out IntPtr ppunkDocData,
        out string pbstrEditorCaption,
        out Guid pguidCmdUI,
        out int pgrfCDW)
    {
        ppunkDocView = IntPtr.Zero;
        ppunkDocData = IntPtr.Zero;
        pguidCmdUI = Guid.Empty;
        pgrfCDW = 0;
        pbstrEditorCaption = "";
        if ((grfCreateDoc & (VSConstants.CEF_OPENFILE | VSConstants.CEF_SILENT)) == 0)
        {
            return VSConstants.E_INVALIDARG;
        }
        try
        {
            GitDiffToolPackage.Log("CreateEditorInstance start doc=" + pszMkDocument);
            IVsTextLines textBuffer;
            if (punkDocDataExisting == IntPtr.Zero)
            {
                var localRegistry = (ILocalRegistry)GetService(typeof(SLocalRegistry));
                if (localRegistry == null) return VSConstants.E_FAIL;
                IntPtr ptr;
                var iid = typeof(IVsTextLines).GUID;
                var clsid = typeof(VsTextBufferClass).GUID;
                localRegistry.CreateInstance(clsid, null, ref iid, 1, out ptr);
                GitDiffToolPackage.Log("text buffer created");
                try
                {
                    textBuffer = Marshal.GetObjectForIUnknown(ptr) as IVsTextLines;
                }
                finally
                {
                    Marshal.Release(ptr);
                }
                var objWSite = textBuffer as IObjectWithSite;
                if (objWSite != null)
                {
                    var oleServiceProvider = (IOleServiceProvider)GetService(typeof(IOleServiceProvider));
                    objWSite.SetSite(oleServiceProvider);
                }
                GitDiffToolPackage.Log("text buffer sited");
            }
            else
            {
                textBuffer = Marshal.GetObjectForIUnknown(punkDocDataExisting) as IVsTextLines;
                if (textBuffer == null) return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
            }
            var key = GitDiffToolPackage.Session?.GetKeyForMoniker(pszMkDocument) ?? "unstaged|unknown";
            var pane = new DiffDocumentPane(key, pszMkDocument, textBuffer);
            GitDiffToolPackage.Log("pane created");
            ppunkDocView = Marshal.GetIUnknownForObject(pane);
            ppunkDocData = Marshal.GetIUnknownForObject(textBuffer);
            GitDiffToolPackage.Log("CreateEditorInstance ok key=" + key);
            return VSConstants.S_OK;
        }
        catch (Exception ex)
        {
            GitDiffToolPackage.Log("CreateEditorInstance failed: " + ex);
            return VSConstants.E_FAIL;
        }
    }

    public void Dispose()
    {
        if (_vsServiceProvider != null)
        {
            _vsServiceProvider.Dispose();
            _vsServiceProvider = null;
        }
    }
}
