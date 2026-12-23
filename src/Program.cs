namespace FlickerGuard;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => { AppPaths.Log("UI error: " + e.Exception); MessageBox.Show(e.Exception.Message, "FlickerGuard error"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppPaths.Log("Fatal: " + e.ExceptionObject);
        Application.Run(new MainForm());
    }
}
