using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;

namespace MonitorApplet;

sealed class Segment(WatchItem item, ItemStatus status)
{
    public WatchItem Item = item;
    public ItemStatus Status = status;
    public DateTime NextPoll = DateTime.MinValue;
    public bool Busy, Hovered;
    public DispatcherTimer? LeaveTimer;
    public Border Root = null!;
    public ShapePath Spinner = null!;
    public TextBlock Symbol = null!;
    public TextBlock Detail = null!;
    public Border DetailHost = null!;
}

public partial class MainWindow : Window
{
    readonly string _configPath;
    readonly string? _snapshotPath;
    readonly int? _snapshotHover;
    AppConfig _cfg;
    readonly List<Segment> _segs = [];
    readonly DispatcherTimer _spin = new();
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    int _frame;
    Geometry[] _frames = [];
    FontFamily _font = null!;
    Typeface _typeface = null!;
    double _charW, _cellW, _cellH;
    Brush _dim = null!, _fg = null!, _hover = null!;
    Color _cRun, _cOk, _cFail, _cRev, _cDim;
    TextBlock? _prompt;
    // The window keeps one fixed size with room for any expansion; the bar sits in the
    // corner nearest the screen edge and expands into transparent (click-through) space.
    // Resizing or moving the window on hover is what made it open and close in a loop.
    bool _anchorRight, _anchorBottom, _promptHovered;
    double _anchorX, _anchorY, _cw, _ch;
    string? _notice;
    DispatcherTimer? _noticeTimer;

    public MainWindow(string configPath, string? snapshotPath = null, int? snapshotHover = null)
    {
        InitializeComponent();
        _configPath = configPath;
        _snapshotPath = snapshotPath;
        _snapshotHover = snapshotHover;
        _cfg = AppConfig.Load(configPath);

        ApplyStyle();
        Rebuild();
        PlaceInitially();

        Root.MouseLeftButtonDown += OnLeftDown;
        Root.MouseRightButtonUp += OnRightUp;
        Loaded += OnLoaded;

        _spin.Tick += (_, _) => SpinTick();
        _poll.Tick += (_, _) => PollTick();
    }

    // ---------- setup ----------

    void ApplyStyle()
    {
        var s = _cfg.Style;
        var t = _cfg.Theme;
        _font = new FontFamily(s.Font);
        _typeface = new Typeface(_font, FontStyles.Normal, s.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        _fg = Brush(t.Foreground);
        _dim = Brush(t.Dim);
        _hover = Brush(t.Hover);
        _cRun = Col(t.Running); _cOk = Col(t.Ok); _cFail = Col(t.Fail); _cRev = Col(t.Review); _cDim = Col(t.Dim);

        Root.Background = Brush(t.Background);
        Root.BorderBrush = Brush(t.Border);
        TipBorder.BorderBrush = Brush(t.Border);
        foreach (var tb in new[] { Tip })
        {
            tb.FontFamily = _font;
            tb.FontSize = s.FontSize - 1;
            tb.Foreground = _dim;
        }

        var m = Measure("M");
        _charW = m.WidthIncludingTrailingWhitespace;
        _cellH = Math.Ceiling(m.Height);
        var texts = s.SpinnerFrames.Select(Measure).ToList();
        _cellW = Math.Ceiling(Math.Max(texts.Max(f => f.WidthIncludingTrailingWhitespace), _charW) + 2);
        _frames = texts.Select(ft =>
        {
            var x = (_cellW - ft.WidthIncludingTrailingWhitespace) / 2;
            var y = (_cellH - ft.Height) / 2;
            var g = ft.BuildGeometry(new Point(x, y));
            g.Freeze();
            return g;
        }).ToArray();

        _spin.Interval = TimeSpan.FromMilliseconds(Math.Clamp(s.SpinnerIntervalMs, 30, 2000));
    }

    FormattedText Measure(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        _typeface, _cfg.Style.FontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static Color Col(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush(Col(hex));
        b.Freeze();
        return b;
    }

    TextBlock Text(string text, Brush fg) => new()
    {
        Text = text,
        FontFamily = _font,
        FontSize = _cfg.Style.FontSize,
        FontWeight = _cfg.Style.Bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = fg,
        VerticalAlignment = VerticalAlignment.Center,
    };

    void Rebuild()
    {
        var old = _segs.ToDictionary(s => s.Item.Key, s => s.Status);
        _segs.Clear();
        Bar.Children.Clear();

        _prompt = Text("> ", _dim);
        _prompt.MouseEnter += (_, _) => { _promptHovered = true; UpdateTip(); };
        _prompt.MouseLeave += (_, _) => { _promptHovered = false; UpdateTip(); };
        Bar.Children.Add(_prompt);

        foreach (var item in _cfg.Items.Take(_cfg.MaxItems))
        {
            var seg = MakeSegment(item, old.GetValueOrDefault(item.Key) ?? ItemStatus.Loading(StatusSource.DefaultName(item)));
            _segs.Add(seg);
            Bar.Children.Add(seg.Root);
            Paint(seg);
        }

        if (_segs.Count == 0)
            Bar.Children.Add(Text("right-click to add", _dim));

        UpdateTip();
        Relayout();
    }

    /// <summary>Measures the collapsed bar and sizes the window to fit the bar plus the widest expansion and the hint line.</summary>
    void Relayout()
    {
        var tipText = Tip.Text;
        var tipVis = TipRow.Visibility;

        TipRow.Visibility = Visibility.Collapsed;
        Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _cw = Math.Ceiling(Root.DesiredSize.Width);
        _ch = Math.Ceiling(Root.DesiredSize.Height);

        // Measure the hint line on its own: re-measuring Root before the window is shown returns the cached size.
        // The hint is two lines: details and timing, then what a click does.
        Tip.Text = "M\nM";
        Tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var withTip = _ch + Math.Ceiling(Tip.DesiredSize.Height) + 1;

        Tip.Text = tipText;
        TipRow.Visibility = tipVis;

        // Room for the widest expansion: " " + name(26) + " " + bar + " " + word(~12) + " " + elapsed(6).
        var expandChars = 49 + Math.Max(1, _cfg.Style.BarWidth);
        Width = _cw + Math.Ceiling(_charW * expandChars);
        Height = withTip + 2;
        Tip.MaxWidth = Width - 18;
        Place();
    }

    Segment MakeSegment(WatchItem item, ItemStatus status)
    {
        var s = new Segment(item, status);
        s.Spinner = new ShapePath
        {
            StrokeThickness = _cfg.Style.SpinnerOutline,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        s.Symbol = Text("", _fg);
        s.Symbol.HorizontalAlignment = HorizontalAlignment.Center;
        var cell = new Grid { Width = _cellW, Height = _cellH };
        cell.Children.Add(s.Spinner);
        cell.Children.Add(s.Symbol);

        var tag = Text(StatusSource.DefaultTag(item), _dim);
        tag.Margin = new Thickness(3, 0, 2, 0);

        s.Detail = Text("", _fg);
        s.Detail.TextWrapping = TextWrapping.NoWrap;
        s.Detail.HorizontalAlignment = HorizontalAlignment.Left;
        s.DetailHost = new Border { Width = 0, ClipToBounds = true, Child = s.Detail };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(cell);
        row.Children.Add(tag);
        row.Children.Add(s.DetailHost);

        s.Root = new Border
        {
            Child = row,
            Padding = new Thickness(3, 1, 4, 1),
            CornerRadius = new CornerRadius(3),
            Background = Brushes.Transparent,
            Tag = s,
            Cursor = Cursors.Hand,
        };
        s.Root.MouseEnter += (_, _) =>
        {
            s.LeaveTimer?.Stop();
            foreach (var other in _segs)
                if (other != s && other.Hovered) { other.LeaveTimer?.Stop(); SetHover(other, false); }
            if (!s.Hovered) SetHover(s, true);
        };
        s.Root.MouseLeave += (_, _) =>
        {
            // A short grace period so a brief slip off the edge doesn't collapse it.
            s.LeaveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Normal,
                (_, _) => { s.LeaveTimer!.Stop(); SetHover(s, false); }, Dispatcher) { IsEnabled = false };
            s.LeaveTimer.Stop();
            s.LeaveTimer.Start();
        };
        return s;
    }

    // ---------- drawing ----------

    Color KindColor(Kind k) => k switch
    {
        Kind.Running => _cRun,
        Kind.Ok => _cOk,
        Kind.Fail or Kind.Error => _cFail,
        Kind.Review => _cRev,
        _ => _cDim,
    };

    void Paint(Segment s)
    {
        var st = s.Status;
        var brush = new SolidColorBrush(KindColor(st.Kind));
        brush.Freeze();
        bool spinning = st.Kind is Kind.Running or Kind.Loading;
        s.Spinner.Visibility = spinning ? Visibility.Visible : Visibility.Collapsed;
        s.Symbol.Visibility = spinning ? Visibility.Collapsed : Visibility.Visible;
        if (spinning)
        {
            s.Spinner.Fill = brush;
            s.Spinner.Stroke = brush;
            s.Spinner.Data = _frames[_frame % _frames.Length];
        }
        else
        {
            var y = _cfg.Style;
            s.Symbol.Text = st.Kind switch
            {
                Kind.Ok => y.SymbolOk,
                Kind.Fail => y.SymbolFail,
                Kind.Review => y.SymbolReview,
                Kind.Error => y.SymbolError,
                _ => y.SymbolIdle,
            };
            s.Symbol.Foreground = brush;
        }
        s.Detail.Text = DetailText(s);
        s.Detail.Foreground = brush;
        if (s.Hovered) AnimateDetail(s, DetailWidth(s));
        UpdateTip();
    }

    string DetailText(Segment seg)
    {
        var st = seg.Status;
        if (st.Kind == Kind.Running && st.Progress is double p)
        {
            int w = Math.Max(1, _cfg.Style.BarWidth);
            int n = (int)Math.Round(Math.Clamp(p, 0, 1) * w);
            var bar = string.Concat(Enumerable.Repeat(_cfg.Style.BarFilled, n)) + string.Concat(Enumerable.Repeat(_cfg.Style.BarEmpty, w - n));
            // Elapsed is padded so the width doesn't change as it ticks.
            var elapsed = st.Started is { } s0 ? " " + StatusSource.Span(DateTimeOffset.UtcNow - s0).PadLeft(6) : "";
            return $" {Fit(st.Name, 26)} {bar} {st.Word}{elapsed}";
        }
        var took = st.Started is { } s && st.Finished is { } f && st.Kind != Kind.Loading && seg.Item.Type != "pr"
            ? " " + StatusSource.Span(f - s) : "";
        return $" {Fit(st.Name, 26 + Math.Max(1, _cfg.Style.BarWidth) + 1, pad: false)} {st.Word}{took}";
    }

    static string Fit(string s, int n, bool pad = true) => s.Length > n ? s[..(n - 1)] + "…" : pad ? s.PadRight(n) : s;

    double DetailWidth(Segment s)
    {
        s.Detail.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(s.Detail.DesiredSize.Width) + 2;
    }

    void AnimateDetail(Segment s, double to) =>
        s.DetailHost.BeginAnimation(WidthProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });

    void SetHover(Segment s, bool on)
    {
        s.Hovered = on;
        s.Root.Background = on ? _hover : Brushes.Transparent;
        AnimateDetail(s, on ? DetailWidth(s) : 0);
        UpdateTip();
    }

    void UpdateTip()
    {
        string? text = _notice;
        var hovered = _segs.FirstOrDefault(x => x.Hovered);
        if (text is null && hovered is not null)
        {
            var timing = StatusSource.Timing(hovered.Item, hovered.Status);
            text = $"{hovered.Status.Detail}{(timing is null ? "" : "  ·  " + timing)}\nclick: {hovered.Status.ClickHint}";
        }
        if (text is null && _promptHovered)
            text = $"{_segs.Count}/{_cfg.MaxItems} watched  ·  right-click to add or remove  ·  every {_cfg.PollSeconds}s";
        Tip.Text = text ?? "";
        TipRow.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void ShowNotice(string text)
    {
        _notice = text;
        UpdateTip();
        _noticeTimer?.Stop();
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _noticeTimer.Tick += (_, _) => { _noticeTimer!.Stop(); _notice = null; UpdateTip(); };
        _noticeTimer.Start();
    }

    void Flash(Segment s)
    {
        var c = KindColor(s.Status.Kind);
        var brush = new SolidColorBrush(Color.FromArgb(0x70, c.R, c.G, c.B));
        s.Root.Background = brush;
        var anim = new ColorAnimation(Color.FromArgb(0, c.R, c.G, c.B), TimeSpan.FromMilliseconds(500))
        {
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(3),
        };
        anim.Completed += (_, _) => s.Root.Background = s.Hovered ? _hover : Brushes.Transparent;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    void SpinTick()
    {
        _frame = (_frame + 1) % _frames.Length;
        var g = _frames[_frame];
        foreach (var s in _segs)
            if (s.Spinner.Visibility == Visibility.Visible)
                s.Spinner.Data = g;
    }

    // ---------- polling ----------

    void PollTick()
    {
        var now = DateTime.UtcNow;
        foreach (var s in _segs)
        {
            if (!s.Busy && now >= s.NextPoll)
                _ = PollAsync(s);
            else if (s.Status.Kind == Kind.Running)
                Paint(s); // elapsed time ticks every second
        }
        if (_segs.Any(x => x.Hovered)) UpdateTip();
    }

    async Task PollAsync(Segment s)
    {
        s.Busy = true;
        ItemStatus st;
        try
        {
            st = await StatusSource.FetchAsync(s.Item);
        }
        catch (Exception ex)
        {
            var msg = ex is GhException ? ex.Message : ex.GetType().Name + ": " + ex.Message;
            st = new ItemStatus(Kind.Error, s.Status.Kind == Kind.Loading ? StatusSource.DefaultName(s.Item) : s.Status.Name,
                "error", msg.Length > 80 ? msg[..79] + "…" : msg, s.Status.Url, "right-click to refresh or remove");
        }
        s.Busy = false;
        if (!_segs.Contains(s)) return;

        var prev = s.Status;
        s.Status = st;
        s.NextPoll = DateTime.UtcNow.AddSeconds(st.Kind == Kind.Running ? _cfg.ActivePollSeconds : _cfg.PollSeconds);
        Paint(s);
        if (prev.Kind is not (Kind.Loading or Kind.Error) && prev.Kind != st.Kind)
            Flash(s);
    }

    // ---------- mouse ----------

    static Segment? SegmentFrom(object? source)
    {
        var d = source as DependencyObject;
        while (d is not null)
        {
            if (d is Border { Tag: Segment seg }) return seg;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        var seg = SegmentFrom(e.OriginalSource);
        double x0 = Left, y0 = Top;
        try { DragMove(); } catch (InvalidOperationException) { }

        if (Math.Abs(Left - x0) > 2 || Math.Abs(Top - y0) > 2)
        {
            SetAnchors(Snap(BarRect()));
            Place();
            SavePosition();
        }
        else if (seg is not null)
        {
            Open(seg);
        }
    }

    void Open(Segment s)
    {
        if (s.Status.Url is not { } url) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("couldn't open link: " + ex.Message); }
    }

    void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        var seg = SegmentFrom(e.OriginalSource);
        var menu = new ContextMenu();

        MenuItem Item(string header, Action? click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (click is not null) mi.Click += (_, _) => click();
            menu.Items.Add(mi);
            return mi;
        }

        if (seg is not null)
        {
            Item(seg.Status.Name, null, false);
            Item("Open", () => Open(seg), seg.Status.Url is not null);
            if (seg.Item.Type == "workflow" && seg.Status.Kind == Kind.Fail && seg.Status.RunId is long id)
                Item("Rerun failed jobs", () => _ = Rerun(seg, id));
            Item("Refresh", () => { seg.NextPoll = DateTime.MinValue; });
            Item("Change tag…", () => EditTag(seg));
            Item("Remove", () => Remove(seg));
            menu.Items.Add(new Separator());
        }

        bool full = _cfg.Items.Count >= _cfg.MaxItems;
        Item(full ? $"Add status (full, {_cfg.MaxItems} max)" : "Add status…", () => _ = AddAsync(), !full);
        Item("Refresh all", () => { foreach (var s in _segs) s.NextPoll = DateTime.MinValue; });
        Item("Open config file", () =>
        {
            try { Process.Start(new ProcessStartInfo(_configPath) { UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_configPath}\"")); }
        });
        Item("Reload config", ReloadConfig);
        menu.Items.Add(new Separator());
        Item("Exit", Close);

        menu.PlacementTarget = Root;
        menu.IsOpen = true;
        e.Handled = true;
    }

    async Task AddAsync()
    {
        string link = "", tag = "";
        string? error = null;
        while (true)
        {
            var dlg = new InputDialog("Add status", [(ItemParser.Help, link), ("Tag (optional; PRs use their number)", tag)], _cfg.Theme, _cfg.Style, error);
            if (dlg.ShowDialog() != true) return;
            (link, tag) = (dlg.Values[0], dlg.Values[1]);
            try
            {
                var item = await ItemParser.ParseAsync(link, tag);
                if (_cfg.Items.Any(i => i.Key == item.Key)) { error = "That's already on the bar."; continue; }
                _cfg.Items.Add(item);
                Save();
                Rebuild();
                return;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
    }

    void EditTag(Segment s)
    {
        var dlg = new InputDialog("Change tag", [("Tag (leave empty for automatic)", s.Item.Tag ?? "")], _cfg.Theme, _cfg.Style);
        if (dlg.ShowDialog() != true) return;
        var v = dlg.Values[0];
        s.Item.Tag = v.Length == 0 ? null : v;
        Save();
        Rebuild();
    }

    void Remove(Segment s)
    {
        _cfg.Items.Remove(s.Item);
        Save();
        Rebuild();
    }

    async Task Rerun(Segment s, long runId)
    {
        try
        {
            await Gh.RunAsync("run", "rerun", runId.ToString(), "--failed", "-R", s.Item.Repo!);
            ShowNotice("rerun requested");
            s.NextPoll = DateTime.UtcNow.AddSeconds(3);
        }
        catch (Exception ex)
        {
            ShowNotice("rerun failed: " + ex.Message);
        }
    }

    void ReloadConfig()
    {
        try
        {
            _cfg = AppConfig.Load(_configPath);
            ApplyStyle();
            Rebuild();
        }
        catch (Exception ex)
        {
            ShowNotice("config error: " + ex.Message);
        }
    }

    void Save()
    {
        try { _cfg.Save(_configPath); }
        catch (Exception ex) { ShowNotice("couldn't save config: " + ex.Message); }
    }

    // ---------- position ----------

    void PlaceInitially()
    {
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Rect bar;
        if (_cfg.Left is double l && _cfg.Top is double t && vs.Contains(new Point(l + 4, t + 4)))
        {
            bar = new Rect(l, t, _cw, _ch);
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            bar = new Rect(wa.Right - _cw - 16, wa.Bottom - _ch - 8, _cw, _ch);
        }
        SetAnchors(bar);
        Place();
    }

    void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // Now there's a window handle, decide the anchors against the monitor it's really on.
        SetAnchors(BarRect());
        Place();

        _spin.Start();
        _poll.Start();
        PollTick();

        if (_snapshotPath is not null) _ = SnapshotAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Tool window: stays out of Alt+Tab.
        var h = new WindowInteropHelper(this).Handle;
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
    }

    Rect WorkArea()
    {
        var h = new WindowInteropHelper(this).Handle;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (h == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var r = mi.rcWork;
        return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY,
            (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
    }

    /// <summary>Where the collapsed bar is on screen, whichever corner of the window it sits in.</summary>
    Rect BarRect() => new(
        _anchorRight ? Left + Width - _cw : Left,
        _anchorBottom ? Top + Height - _ch : Top,
        _cw, _ch);

    Rect Snap(Rect r)
    {
        const double th = 20;
        var wa = WorkArea();
        if (Math.Abs(r.Left - wa.Left) < th) r.X = wa.Left;
        else if (Math.Abs(wa.Right - r.Right) < th) r.X = wa.Right - r.Width;
        if (Math.Abs(r.Top - wa.Top) < th) r.Y = wa.Top;
        else if (Math.Abs(wa.Bottom - r.Bottom) < th) r.Y = wa.Bottom - r.Height;
        return r;
    }

    /// <summary>
    /// Expands away from the nearest screen edge: on the right half the bar's right edge stays put,
    /// on the bottom half the bar stays put and the hint line opens above it.
    /// </summary>
    void SetAnchors(Rect bar)
    {
        var wa = WorkArea();
        _anchorRight = bar.Left + bar.Width / 2 > wa.Left + wa.Width / 2;
        _anchorBottom = bar.Top + bar.Height / 2 > wa.Top + wa.Height / 2;
        _anchorX = _anchorRight ? bar.Right : bar.Left;
        _anchorY = _anchorBottom ? bar.Bottom : bar.Top;

        Root.HorizontalAlignment = _anchorRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Root.VerticalAlignment = _anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        // The hint line may be wider than the bar; keep the bar pinned to the anchored side so it never moves.
        var side = _anchorRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Bar.HorizontalAlignment = side;
        Tip.HorizontalAlignment = side;
        Grid.SetRow(Bar, _anchorBottom ? 1 : 0);
        Grid.SetRow(TipRow, _anchorBottom ? 0 : 1);
        TipBorder.BorderThickness = _anchorBottom ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
    }

    void Place()
    {
        Left = _anchorRight ? _anchorX - Width : _anchorX;
        Top = _anchorBottom ? _anchorY - Height : _anchorY;
    }

    void SavePosition()
    {
        var r = BarRect();
        _cfg.Left = r.Left;
        _cfg.Top = r.Top;
        Save();
    }

    // ---------- self-test snapshot ----------

    async Task SnapshotAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline && _segs.Any(s => s.Status.Kind == Kind.Loading))
            await Task.Delay(300);
        if (_snapshotHover is int i && i >= 0 && i < _segs.Count)
        {
            SetHover(_segs[i], true);
            await Task.Delay(400);
        }
        await Task.Delay(150);
        UpdateLayout();

        const double scale = 2;
        // Root is drawn at its offset inside the (larger) window, so render window-sized and crop to it.
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(Root);
        var at = Root.TranslatePoint(new Point(0, 0), this);
        var crop = new Int32Rect((int)(at.X * scale), (int)(at.Y * scale),
            Math.Min((int)Math.Ceiling(Root.ActualWidth * scale), rtb.PixelWidth - (int)(at.X * scale)),
            Math.Min((int)Math.Ceiling(Root.ActualHeight * scale), rtb.PixelHeight - (int)(at.Y * scale)));
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new CroppedBitmap(rtb, crop)));
        using (var fs = File.Create(_snapshotPath!)) enc.Save(fs);
        Close();
    }

    // ---------- interop ----------

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80;

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
}
