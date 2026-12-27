using System.Diagnostics;

namespace FlickerGuard;

static class Program
{
    /// <summary>Given to the new FlickerGuard after a display-driver restart: it waits for the old one to close.</summary>
    public const string Restarted = "--restarted";
    static bool _errorShown;

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetColorMode(SystemColorMode.Dark);   // dark scroll bars, lists and boxes
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppPaths.Log("Fatal: " + e.ExceptionObject);
        if (args.Length >= 2 && args[0] == "--selftest") return SelfTest.Run(args[1], args.Contains("--no-capture"));

        // Two copies would overwrite each other's settings and, worse, each other's undo list.
        using var one = new Mutex(false, @"Local\FlickerGuard-is-running");
        bool first;
        try { first = one.WaitOne(args.Contains(Restarted) ? 20_000 : 0); } catch (AbandonedMutexException) { first = true; }   // the last one crashed
        if (!first) { ShowRunningOne(); return 0; }
        Application.Run(new MainForm());
        one.ReleaseMutex();
        return 0;
    }

    static void ShowError(Exception ex)
    {
        AppPaths.Log("UI error: " + ex);
        if (_errorShown) return;   // an error that repeats must not bury the screen in message boxes
        _errorShown = true;
        MessageBox.Show(ex.Message + "\n\nDetails are in app.log.", "FlickerGuard error");
        _errorShown = false;
    }

    static void ShowRunningOne()
    {
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(me.ProcessName))
            using (p)
            {
                if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                Native.ShowWindow(p.MainWindowHandle, Native.SW_RESTORE);
                Native.SetForegroundWindow(p.MainWindowHandle);
            }
    }
}
