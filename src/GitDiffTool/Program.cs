using System.Reflection;
using System.Runtime.InteropServices;
using WebView2.Utilities;

namespace GitDiffTool;

internal static class Program
{
    private const string MutexName = "GitDiffTool_SingleInstance";
    private const string ShowEventName = "GitDiffTool_SingleInstance_Show";
    private const int SwRestore = 9;

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            AllowSetForegroundWindow(new IntPtr(-1));
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            return;
        }

        ApplicationConfiguration.Initialize();
        WebView2Utilities.Initialize(Assembly.GetExecutingAssembly());
        if (string.IsNullOrWhiteSpace(WebView2Utilities.GetAvailableCoreWebView2BrowserVersionString()))
        {
            MessageBox.Show("未检测到 WebView2 Runtime，请先安装 Microsoft Edge WebView2 Runtime。", "GitDiffTool",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var form = new MainForm();
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                showSignal.WaitOne();
                while (!form.IsHandleCreated) Thread.Sleep(50);
                try
                {
                    form.BeginInvoke(() =>
                    {
                        if (form.WindowState == FormWindowState.Minimized)
                        {
                            form.WindowState = FormWindowState.Normal;
                        }
                        ShowWindow(form.Handle, SwRestore);
                        form.Activate();
                        form.BringToFront();
                        SetForegroundWindow(form.Handle);
                    });
                }
                catch (Exception)
                {
                    // 窗口已关闭时忽略
                }
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        Application.Run(form);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(IntPtr dwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
