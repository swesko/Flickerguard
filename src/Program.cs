namespace FlickerGuard;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => { AppPaths.Log("UI error: " + e.Exception); MessageBox.Show(e.Exception.Message, "FlickerGuard error"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppPaths.Log("Fatal: " + e.ExceptionObject);
        if (args.Length == 2 && args[0] == "--selftest") return SelfTest.Run(args[1]);
        Application.Run(new MainForm());
        return 0;
    }
}
