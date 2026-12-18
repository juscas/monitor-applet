using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace MonitorApplet;

/// <summary>
/// The applet's icon in the notification area by the clock: a small dark tile with a dot in the colour of the
/// most urgent status (failed, then running, then waiting, then fine), and a tooltip summing the bar up.
/// Left-click brings the bar back on screen; right-click opens the app's own menu.
/// </summary>
sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Gdi.Color _back;
    Gdi.Icon? _current;
    string? _drawn;

    public Tray(string background, Action onClick, Action onMenu)
    {
        _back = Gdi.ColorTranslator.FromHtml(background);
        _icon = new Forms.NotifyIcon { Text = "Monitor applet", Visible = false };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) onClick();
            else if (e.Button == Forms.MouseButtons.Right) onMenu();
        };
        Update(Gdi.Color.Gray, "Monitor applet");
        _icon.Visible = true;
    }

    /// <summary>Redraws the dot and sets the tooltip; does nothing if neither changed.</summary>
    public void Update(Gdi.Color dot, string tip)
    {
        // The notification area cuts tooltips at 127 characters.
        tip = tip.Length > 127 ? tip[..126] + "…" : tip;
        var key = $"{dot.ToArgb()}|{tip}";
        if (key == _drawn) return;
        _drawn = key;
        _icon.Text = tip;

        int n = Forms.SystemInformation.SmallIconSize.Width;
        using var bmp = new Gdi.Bitmap(n, n);
        using (var g = Gdi.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Gdi.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Gdi.Color.Transparent);
            // A dark rounded tile, like the bar, so it shows on light and dark taskbars alike.
            float r = n * 0.22f, w = n - 1;
            using var tile = new Gdi.Drawing2D.GraphicsPath();
            tile.AddArc(0, 0, 2 * r, 2 * r, 180, 90);
            tile.AddArc(w - 2 * r, 0, 2 * r, 2 * r, 270, 90);
            tile.AddArc(w - 2 * r, w - 2 * r, 2 * r, 2 * r, 0, 90);
            tile.AddArc(0, w - 2 * r, 2 * r, 2 * r, 90, 90);
            tile.CloseFigure();
            using (var b = new Gdi.SolidBrush(_back)) g.FillPath(b, tile);
            using (var p = new Gdi.Pen(Gdi.Color.FromArgb(0x55, 0x55, 0x55), 1)) g.DrawPath(p, tile);
            float d = n * 0.5f;
            using var dotBrush = new Gdi.SolidBrush(dot);
            g.FillEllipse(dotBrush, (n - d) / 2f, (n - d) / 2f, d, d);
        }
        var h = bmp.GetHicon();
        var icon = Gdi.Icon.FromHandle(h);
        _icon.Icon = icon;
        if (_current is not null) { DestroyIcon(_current.Handle); _current.Dispose(); }
        _current = icon;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_current is not null) { DestroyIcon(_current.Handle); _current.Dispose(); }
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
}
