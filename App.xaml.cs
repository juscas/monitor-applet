using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace MonitorApplet;

public partial class App : Application
{
    Mutex? _mutex;
    string _logPath = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string configPath = AppConfig.DefaultPath;
        string? snapshot = null;
        string? mode = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i])
            {
                case "--config" when i + 1 < e.Args.Length: configPath = System.IO.Path.GetFullPath(e.Args[++i]); break;
                case "--snapshot" when i + 1 < e.Args.Length: snapshot = System.IO.Path.GetFullPath(e.Args[++i]); break;
                // Self-test: a status index to hover, or add, rename, menu.
                case "--hover" or "--mode" when i + 1 < e.Args.Length: mode = e.Args[++i]; break;
            }
        }

        _logPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath)!, "errors.log");
        DispatcherUnhandledException += OnUnhandled;

        // One instance per config file.
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(configPath.ToLowerInvariant())))[..16];
        _mutex = new Mutex(true, "MonitorApplet_" + key, out bool created);
        // Launching it again (the pinned taskbar icon, the Start menu) brings the running bar back instead.
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "MonitorApplet_show_" + key);
        if (!created && snapshot is null)
        {
            // This launch came from a click, so it may hand bringing a window to the front over to the running one.
            AllowSetForegroundWindow(-1);
            show.Set();
            Shutdown();
            return;
        }

        var w = new MainWindow(configPath, snapshot, mode);
        MainWindow = w;
        w.Show();

        if (snapshot is null)
            new Thread(() =>
            {
                while (show.WaitOne())
                    Dispatcher.BeginInvoke(w.ShowBar);
            }) { IsBackground = true, Name = "show requests" }.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_logPath)!);
            System.IO.File.AppendAllText(_logPath, $"[{DateTime.Now:s}] {e.Exception}\n\n");
        }
        catch { }
        e.Handled = true;
    }
}
