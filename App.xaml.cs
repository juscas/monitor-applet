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
        int? hover = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i])
            {
                case "--config" when i + 1 < e.Args.Length: configPath = System.IO.Path.GetFullPath(e.Args[++i]); break;
                case "--snapshot" when i + 1 < e.Args.Length: snapshot = System.IO.Path.GetFullPath(e.Args[++i]); break;
                case "--hover" when i + 1 < e.Args.Length: hover = int.Parse(e.Args[++i]); break;
                case "--dialog-snapshot" when i + 1 < e.Args.Length:
                    SnapshotDialog(System.IO.Path.GetFullPath(e.Args[++i]));
                    Shutdown();
                    return;
            }
        }

        _logPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath)!, "errors.log");
        DispatcherUnhandledException += OnUnhandled;

        // One instance per config file.
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(configPath.ToLowerInvariant())))[..16];
        _mutex = new Mutex(true, "MonitorApplet_" + key, out bool created);
        if (!created && snapshot is null)
        {
            Shutdown();
            return;
        }

        var w = new MainWindow(configPath, snapshot, hover);
        MainWindow = w;
        w.Show();
    }

    static void SnapshotDialog(string path)
    {
        var cfg = new AppConfig();
        var dlg = new InputDialog("Add status",
            [(ItemParser.Help, "https://github.com/owner/repo/pull/418"), ("Tag (optional; PRs use their number)", "")],
            cfg.Theme, cfg.Style, "That isn't a link this can follow.");
        dlg.Show();
        dlg.UpdateLayout();
        var el = (System.Windows.FrameworkElement)dlg.Content;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(el.ActualWidth * 2), (int)(el.ActualHeight * 2), 192, 192,
            System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        dlg.Close();
    }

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
