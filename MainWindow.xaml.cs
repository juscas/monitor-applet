using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    // "just now": Fresh is whether the outline is pulsing; FlashedFor is the event already flashed for.
    public bool Fresh;
    public DateTimeOffset? FlashedFor;
    // The event the highlight is for, and when it ends (not until the tile is hovered).
    public DateTimeOffset? FreshEvent;
    public DateTime FreshUntil;
    public Grid Cell = null!;
    public TranslateTransform Hop = null!;
    public System.Windows.Shapes.Rectangle Sweep = null!;
    public DispatcherTimer? LeaveTimer;
    public Border Root = null!;
    public ShapePath Spinner = null!;
    public TextBlock Symbol = null!;
    public Border Badge = null!;
    public ShapePath BadgeInk = null!;
    public TextBlock TagText = null!;
    public StackPanel Row = null!;
    public TextBlock Detail = null!;
    public Border DetailHost = null!;
}

public partial class MainWindow : Window
{
    readonly string _configPath;
    readonly string? _snapshotPath;
    readonly string? _snapshotMode;
    AppConfig _cfg;
    readonly List<Segment> _segs = [];
    readonly DispatcherTimer _spin = new();
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    int _frame;
    Geometry[] _frames = [];
    Rect _spinCircle; // the circle the spinner's frames trace, in cell coordinates
    Point _dotCenter; // the middle of a status dot as drawn in its cell: where a count badge is centred
    FontFamily _font = null!;
    Typeface _typeface = null!;
    double _charW, _cellW, _cellH;
    Brush _dim = null!, _fg = null!, _hover = null!;
    Color _cRun, _cOk, _cFail, _cRev, _cDim, _cMerged;
    TextBlock? _prompt;
    // The window keeps one fixed size with room for any expansion; the bar sits in the
    // corner nearest the screen edge and expands into transparent (click-through) space.
    // Resizing or moving the window on hover is what made it open and close in a loop.
    bool _anchorRight, _anchorBottom, _promptHovered;
    double _anchorX, _anchorY, _cw, _ch;
    string? _notice;
    bool _noticeError;
    DispatcherTimer? _noticeTimer;
    Brush _failBrush = null!;

    // Inline editing: the + button turns into a text box in the bar; rename swaps a tag for one.
    TextBlock? _plus;
    TextBox? _input;
    Segment? _renaming;

    public MainWindow(string configPath, string? snapshotPath = null, string? snapshotMode = null)
    {
        InitializeComponent();
        _configPath = configPath;
        _snapshotPath = snapshotPath;
        _snapshotMode = snapshotMode;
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
        _failBrush = Brush(t.Fail);
        _cRun = Col(t.Running); _cOk = Col(t.Ok); _cFail = Col(t.Fail); _cRev = Col(t.Review); _cDim = Col(t.Dim); _cMerged = Col(t.Merged);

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
        // All frames together trace the spinner's circle; the count badge is drawn the same size and place.
        var all = _frames.Select(g => g.Bounds).Where(b => !b.IsEmpty).Aggregate(Rect.Union);
        var dia = Math.Round(Math.Max(all.Width, all.Height) + s.SpinnerOutline);
        _spinCircle = new Rect(all.X + all.Width / 2 - dia / 2, all.Y + all.Height / 2 - dia / 2, dia, dia);
        // The dot is drawn centred across the cell from its top, so its ink tells where a badge should sit.
        var dot = Measure(s.SymbolOk);
        var db = dot.BuildGeometry(new Point((_cellW - dot.WidthIncludingTrailingWhitespace) / 2, 0)).Bounds;
        _dotCenter = db.IsEmpty ? new Point(_cellW / 2, _cellH / 2) : new Point(db.X + db.Width / 2, db.Y + db.Height / 2);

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
        _input = null;
        _renaming = null;


        _prompt = Text("> ", _dim);

        _prompt.MouseEnter += (_, _) => { _promptHovered = true; UpdateTip(); };
        _prompt.MouseLeave += (_, _) => { _promptHovered = false; UpdateTip(); };
        Bar.Children.Add(_prompt);

        // Grouped by kind: builds, then PRs, then the review queue; added order within each group.
        foreach (var item in _cfg.Items.Take(_cfg.MaxItems).OrderBy(CategoryRank))
        {
            var seg = MakeSegment(item, old.GetValueOrDefault(item.Key) ?? ItemStatus.Loading(StatusSource.DefaultName(item)));
            _segs.Add(seg);
            Bar.Children.Add(seg.Root);
            Paint(seg);
        }

        _plus = Text(" + ", _dim);
        _plus.Cursor = Cursors.Hand;
        _plus.Visibility = _segs.Count < _cfg.MaxItems ? Visibility.Visible : Visibility.Collapsed;
        _plus.MouseEnter += (_, _) => _plus.Foreground = _fg;
        _plus.MouseLeave += (_, _) => _plus.Foreground = _dim;
        Bar.Children.Add(_plus);

        UpdateTip();
        Relayout();
    }

    static int CategoryRank(WatchItem it) => it.Type switch
    {
        "workflow" or "run" => 0,
        "branch" => 1,
        "pr" => 2,
        "reviews" or "approved" or "pending" => 3,
        _ => 4,
    };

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
        // Title, a list of PRs (one per line, then "+N more"), timing, and the click line.
        Tip.Text = string.Join("\n", Enumerable.Repeat("M", 4 + StatusSource.ListLines));
        Tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var withTip = _ch + Math.Ceiling(Tip.DesiredSize.Height) + 1;

        Tip.Text = tipText;
        TipRow.Visibility = tipVis;

        // The info box may be wider than a short bar: give it room for about 72 characters.
        // Also room for the add box (about 42 characters) to open at the end of the bar.
        Width = Math.Max(_cw + Math.Ceiling(_charW * 42), Math.Ceiling(_charW * 80) + 18);
        Height = withTip + 2;
        Tip.MaxWidth = Width - 18;
        Place();
    }

/// <summary>An empty badge: a circle the size of the spinner's, with the number drawn on it by SetBadge.</summary>
    (Border, ShapePath) MakeBadge()
    {
        var ink = new ShapePath
        {
            Fill = new SolidColorBrush(Col(_cfg.Theme.Background)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Stretch = Stretch.None,
        };
        var d = Math.Round(_spinCircle.Height);
        var b = new Border
        {
            CornerRadius = new CornerRadius(d / 2),
            Height = d,
            Width = d,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = ink,
        };
        return (b, ink);
    }

    /// <summary>
    /// Draws the number on a badge. The digits are an outline 60% of the circle's height, moved so the middle of
    /// the ink is the middle of the badge: no layout or font spacing involved. Two digits widen the circle into a pill.
    /// When placed in a status cell, the badge is centred on where the dot would be, on whole pixels.
    /// </summary>
    void SetBadge(Border b, ShapePath ink, string text, string font, bool inCell)
    {
        var d = b.Height;
        var face = new Typeface(new FontFamily(font), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        FormattedText Ft(double size) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size,
            Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var probe = Ft(100).BuildGeometry(new Point()).Bounds;
        var size = 100 * (d * 0.6) / Math.Max(1, probe.Height);
        var g = Ft(size).BuildGeometry(new Point());
        var r = g.Bounds;
        var w = Math.Max(d, Math.Round(r.Width + d * 0.5));
        b.Width = w;
        g.Transform = new TranslateTransform(w / 2 - (r.X + r.Width / 2), d / 2 - (r.Y + r.Height / 2));
        var flat = g.GetFlattenedPathGeometry();
        flat.Freeze();
        ink.Data = flat;
        if (inCell)
            b.Margin = new Thickness(Math.Max(0, Math.Round(_dotCenter.X - w / 2)), Math.Round(_dotCenter.Y - d / 2), 0, 0);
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
        // List statuses show a count badge instead: a dark number in a circle the size of the spinner.
        (s.Badge, s.BadgeInk) = MakeBadge();
        s.Badge.Visibility = Visibility.Collapsed;
        cell.Children.Add(s.Badge);

        var tag = Text(StatusSource.DefaultTag(item), _dim);
        tag.Margin = new Thickness(3, 0, 2, 0);
        s.TagText = tag;

        s.Detail = Text("", _fg);
        s.Detail.TextWrapping = TextWrapping.NoWrap;
        s.Detail.HorizontalAlignment = HorizontalAlignment.Left;
        s.DetailHost = new Border { Width = 0, ClipToBounds = true, Child = s.Detail };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(cell);
        row.Children.Add(tag);
        row.Children.Add(s.DetailHost);
        s.Row = row;

        // "just now": the dot hops, and each time it lands a line sweeps along the bottom of the tile.
        s.Cell = cell;
        s.Hop = new TranslateTransform();
        cell.RenderTransform = s.Hop;
        s.Sweep = new System.Windows.Shapes.Rectangle
        {
            Height = 1.5,
            Width = 0,
            RadiusX = 0.75,
            RadiusY = 0.75,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, -1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        var stack = new Grid();
        stack.Children.Add(row);
        stack.Children.Add(s.Sweep);

        s.Root = new Border
        {
            Child = stack,
            Padding = new Thickness(3, 1, 4, 1),
            CornerRadius = new CornerRadius(3),
            Background = Brushes.Transparent,
            Tag = s,
            Cursor = Cursors.Hand,
        };
        s.Root.MouseEnter += (_, _) =>
        {
            if (_renaming == s) return;
            s.LeaveTimer?.Stop();
            foreach (var other in _segs)
                if (other != s && other.Hovered) { other.LeaveTimer?.Stop(); SetHover(other, false); }
            if (!s.Hovered) SetHover(s, true);
            DismissFresh(s);
        };
        // Middle-click removes the status, like closing a browser tab.
        s.Root.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || _renaming == s) return;
            e.Handled = true;
            Remove(s);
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
        Kind.Merged => _cMerged,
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
        if (spinning) s.Badge.Visibility = Visibility.Collapsed;
        if (spinning)
        {
            s.Spinner.Fill = brush;
            s.Spinner.Stroke = brush;
            s.Spinner.Data = _frames[_frame % _frames.Length];
        }
        else
        {
            var y = _cfg.Style;
            // A list status (reviews, approved) shows its count in a badge instead of a dot.
            bool counted = st.Count is > 0;
            s.Badge.Visibility = counted ? Visibility.Visible : Visibility.Collapsed;
            s.Symbol.Visibility = counted ? Visibility.Collapsed : Visibility.Visible;
            if (counted)
            {
                SetBadge(s.Badge, s.BadgeInk, st.Count > 99 ? "99+" : st.Count!.Value.ToString(), _cfg.Style.CountFont, inCell: true);
                // Merges on a watched branch are white on red, approved PRs white on green; the review queue is
                // dark on its status colour.
                (s.Badge.Background, s.BadgeInk.Fill) = s.Item.Type switch
                {
                    "branch" => ((Brush)new SolidColorBrush(KindColor(Kind.Fail)), (Brush)Brushes.White),
                    "approved" => (new SolidColorBrush(KindColor(Kind.Ok)), Brushes.White),
                    _ => (brush, new SolidColorBrush(Col(_cfg.Theme.Background))),
                };
            }
            s.Symbol.Text = st.Kind switch
            {
                Kind.Ok or Kind.Merged => y.SymbolOk,
                Kind.Fail => y.SymbolFail,
                Kind.Review => y.SymbolReview,
                Kind.Error => y.SymbolError,
                _ => y.SymbolIdle,
            };
            s.Symbol.Foreground = brush;
            // The cell is one glyph wide; let it grow for a two-digit count.
            if (s.Symbol.Parent is Grid cell)
            {
                cell.Width = counted ? double.NaN : _cellW;
                cell.MinWidth = _cellW;
            }
        }
        s.Detail.Text = DetailText(s);
        s.Detail.Foreground = brush;
        UpdateTip();
        UpdateTray();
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

string BarText(double p, int w)
    {
        int n = (int)Math.Round(Math.Clamp(p, 0, 1) * w);
        return string.Concat(Enumerable.Repeat(_cfg.Style.BarFilled, n)) + string.Concat(Enumerable.Repeat(_cfg.Style.BarEmpty, w - n));
    }

    /// <summary>
    /// Fills the info box for a hovered status. The coloured, bold parts are the status itself: its title, and for a
    /// running build two bars lined up, "run" for the whole action and "stage" for the job it is on.
    /// </summary>
    void FillInfo(Segment seg)
    {
        var st = seg.Status;
        var color = new SolidColorBrush(KindColor(st.Kind));
        void Add(string text, bool strong = false) => Tip.Inlines.Add(new System.Windows.Documents.Run(text)
            { Foreground = strong ? color : _dim, FontWeight = strong ? FontWeights.Bold : FontWeights.Normal });

        // Details may mark names as **bold**: shown bold in the user colour.
        void AddMarked(string text)
        {
            var parts = text.Split("**");
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0)
                    Tip.Inlines.Add(new System.Windows.Documents.Run(parts[i])
                    {
                        Foreground = i % 2 == 1 ? new SolidColorBrush(Col(_cfg.Theme.User)) : _dim,
                        FontWeight = i % 2 == 1 ? FontWeights.Bold : FontWeights.Normal,
                    });
        }

        Tip.Inlines.Clear();
        var title = st.Title ?? st.Name;
        if (st.Kind == Kind.Running && st.Progress is double p)
        {
            const int w = 16;
            Add(title, true);
            Add("\nrun    ");
            Add($"{BarText(p, w)} {(int)(p * 100),3}%", true);
            if (st.Stage is { } g)
            {
                Add("\nstage  ");
                Add($"{BarText(g.Progress, w)} {(int)(g.Progress * 100),3}%", true);
                var where = g.StepName is null ? g.JobName : $"{g.JobName} › {g.StepName}";
                var steps = g.Steps > 0 ? $" · step {Math.Min(g.StepsDone + 1, g.Steps)}/{g.Steps}" : "";
                Add($"  job {g.Job}/{g.Jobs} {where}{steps}");
            }
            else Add($"\n{st.Detail}");
        }
        else
        {
            Add($"{title}  {st.Word}", true);
            AddMarked("\n" + st.Detail);
        }
        var timing = StatusSource.Timing(seg.Item, st);
        if (timing is not null)
        {
            // The elapsed time is what matters most on this line, so it stands out.
            var now = DateTimeOffset.UtcNow;
            string? elapsed = seg.Item.Type is "pr" or "branch" or "approved" or "pending"
                ? (seg.Item.Type == "pr" ? st.Finished : st.Started) is { } t ? StatusSource.Ago(t) : null
                : st.Started is { } a ? StatusSource.Span((st.Kind == Kind.Running ? now : st.Finished ?? now) - a) : null;
            // Highlights: who started it and when in their own colours; the elapsed time bold in the status colour.
            var marks = new List<(int At, string Text, Brush Brush, bool Bold)>();
            void Mark(string? text, Brush brush, bool bold, bool last = false)
            {
                if (string.IsNullOrEmpty(text)) return;
                int i = last ? timing.LastIndexOf(text, StringComparison.Ordinal) : timing.IndexOf(text, StringComparison.Ordinal);
                if (i >= 0 && !marks.Any(m => i < m.At + m.Text.Length && m.At < i + text.Length))
                    marks.Add((i, text, brush, bold));
            }
            Mark(elapsed, color, true, last: true);
            Mark(st.By, new SolidColorBrush(Col(_cfg.Theme.User)), false);
            Mark(st.Started is { } s1 ? StatusSource.Clock(s1) : null, new SolidColorBrush(Col(_cfg.Theme.Time)), false);

            Add("\n");
            int pos = 0;
            foreach (var m in marks.OrderBy(m => m.At))
            {
                if (m.At > pos) Add(timing[pos..m.At]);
                Tip.Inlines.Add(new System.Windows.Documents.Run(m.Text)
                    { Foreground = m.Brush, FontWeight = m.Bold ? FontWeights.Bold : FontWeights.Normal });
                pos = m.At + m.Text.Length;
            }
            if (pos < timing.Length) Add(timing[pos..]);
        }
        var click = st.ClickHint.Contains("right-click") ? st.ClickHint : st.ClickHint + "  ·  right-click for more";
        Add($"\nclick: {click}");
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
        // Hover only highlights the status; everything about it shows in the info box below.
        s.Root.Background = on ? _hover : Brushes.Transparent;
        s.TagText.TextDecorations = on ? TextDecorations.Underline : null;
        UpdateTip();
    }

    void UpdateTip()
    {
        string? text = _notice;
        var hovered = _segs.FirstOrDefault(x => x.Hovered);
        if (text is null && _input is not null)
            text = _renaming is not null
                ? "type a new tag, or leave it empty for the automatic one\nenter: save  ·  esc: cancel"
                : "paste a PR, workflow, run or branch link, owner/repo#123, owner/repo@branch, 'reviews', 'approved', 'pending'\na word after the link sets the tag\nenter: add  ·  esc: cancel";
        if (text is null && hovered is not null)
        {
            FillInfo(hovered);
            Tip.Foreground = _dim;
            TipRow.Visibility = Visibility.Visible;
            return;
        }
        if (text is null && _promptHovered)
            text = $"{_segs.Count}/{_cfg.MaxItems} watched  ·  every {_cfg.PollSeconds}s\ndrag to move  ·  + to add  ·  right-click for more";
        Tip.Text = text ?? "";
        Tip.Foreground = _notice is not null && _noticeError ? _failBrush : _dim;
        TipRow.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void ShowNotice(string text, bool error = false)
    {
        _notice = text;
        _noticeError = error;
        UpdateTip();
        _noticeTimer?.Stop();
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 6 : 3) };
        _noticeTimer.Tick += (_, _) => { _noticeTimer!.Stop(); _notice = null; UpdateTip(); };
        _noticeTimer.Start();
    }

    /// <summary>
    /// Keeps a tile's "just now" animation in step with its status: when a new event shows up while it is still
    /// "just now", the tile flashes once, then its dot hops and a line sweeps under it, and it
    /// keeps going until the tile is hovered, so it can't be missed.
    /// </summary>
    void UpdateFresh(Segment s, bool animate = true)
    {
        if (StatusSource.EventTime(s.Item, s.Status) is { } ev && ev != s.FreshEvent && StatusSource.IsJustNow(s.Item, s.Status))
        {
            s.FreshEvent = ev;
            // Already under the mouse: you're looking at it, so there's nothing to draw attention to.
            s.FreshUntil = s.Hovered ? DateTime.MinValue : DateTime.MaxValue;
        }
        bool fresh = DateTime.UtcNow < s.FreshUntil;
        if (fresh == s.Fresh) return;
        s.Fresh = fresh;
        if (!fresh)
        {
            StopJustNow(s);
            return;
        }
        s.Sweep.Fill = new SolidColorBrush(KindColor(s.Status.Kind));
        s.Sweep.Visibility = Visibility.Visible;
        if (!animate) return;
        StartJustNow(s);
        if (StatusSource.EventTime(s.Item, s.Status) != s.FlashedFor)
            Flash(s);
    }

    // One beat of the "just now" animation: the dot jumps, lands with a small bounce, and as it lands a line
    // grows along the bottom of the tile from the left, then slides off to the right. Then a pause, and again.
    static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(1400);
    const double Land = 0.32, Grown = 0.72, Gone = 1.12; // seconds into the beat

    void StartJustNow(Segment s)
    {
        static KeyTime At(double sec) => KeyTime.FromTimeSpan(TimeSpan.FromSeconds(sec));
        var up = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var down = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var hop = new DoubleAnimationUsingKeyFrames { Duration = Beat, RepeatBehavior = RepeatBehavior.Forever };
        hop.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(0)));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(-5, At(0.15), up));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, At(Land), down));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(-1.5, At(0.42), up));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, At(0.52), down));
        hop.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(Beat.TotalSeconds)));
        s.Hop.BeginAnimation(TranslateTransform.YProperty, hop);

        // The line starts under the middle of the dot (or badge) and runs to the end of the tile's content.
        s.Row.UpdateLayout();
        double w = Math.Max(s.Row.ActualWidth, s.Row.DesiredSize.Width);
        double x0 = Math.Round(SweepStart(s));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var width = new DoubleAnimationUsingKeyFrames { Duration = Beat, RepeatBehavior = RepeatBehavior.Forever };
        width.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(0)));
        width.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(Land)));
        width.KeyFrames.Add(new EasingDoubleKeyFrame(w - x0, At(Grown), ease));
        width.KeyFrames.Add(new EasingDoubleKeyFrame(0, At(Gone), ease));
        width.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(Beat.TotalSeconds)));
        var left = new ThicknessAnimationUsingKeyFrames { Duration = Beat, RepeatBehavior = RepeatBehavior.Forever };
        left.KeyFrames.Add(new DiscreteThicknessKeyFrame(new Thickness(x0, 0, 0, -1), At(0)));
        left.KeyFrames.Add(new DiscreteThicknessKeyFrame(new Thickness(x0, 0, 0, -1), At(Grown)));
        left.KeyFrames.Add(new EasingThicknessKeyFrame(new Thickness(w, 0, 0, -1), At(Gone), ease));
        left.KeyFrames.Add(new DiscreteThicknessKeyFrame(new Thickness(x0, 0, 0, -1), At(Beat.TotalSeconds)));
        s.Sweep.BeginAnimation(WidthProperty, width);
        s.Sweep.BeginAnimation(MarginProperty, left);
    }

    /// <summary>Where the middle of the tile's dot or count badge is, across the tile.</summary>
    double SweepStart(Segment s) => s.Badge.Visibility == Visibility.Visible
        ? s.Badge.Margin.Left + s.Badge.Width / 2
        : _dotCenter.X;

    void StopJustNow(Segment s)
    {
        s.Hop.BeginAnimation(TranslateTransform.YProperty, null);
        s.Hop.Y = 0;
        s.Sweep.BeginAnimation(WidthProperty, null);
        s.Sweep.BeginAnimation(MarginProperty, null);
        s.Sweep.Visibility = Visibility.Collapsed;
    }

    /// <summary>You've seen it: the highlight stops now.</summary>
    void DismissFresh(Segment s)
    {
        s.FreshUntil = DateTime.MinValue;
        UpdateFresh(s);
    }

    void Flash(Segment s)
    {
        s.FlashedFor = StatusSource.EventTime(s.Item, s.Status);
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
            UpdateFresh(s); // "just now" wears off after a minute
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
        // A finished single run rarely changes (only if it is rerun), so check it less often.
        s.NextPoll = DateTime.UtcNow.AddSeconds(st.Kind == Kind.Running ? _cfg.ActivePollSeconds
            : s.Item.Type == "run" ? Math.Max(_cfg.PollSeconds, 300) : _cfg.PollSeconds);
        // A branch's first look takes its current commit as seen, so only later pushes ping.
        if (s.Item.Type == "branch" && s.Item.SeenSha is null && st.Sha is not null)
        {
            s.Item.SeenSha = st.Sha;
            Save();
        }
        Paint(s);
        bool settled = prev.Kind is not (Kind.Loading or Kind.Error);
        if (s.Item.Type == "branch")
        {
            // Every new push pings, even while earlier ones are still unseen.
            if (settled && st.Kind == Kind.Review && st.Sha != prev.Sha)
            {
                Flash(s);
                System.Media.SystemSounds.Asterisk.Play();
            }
        }
        else if (s.Item.Type == "approved")
        {
            // A PR of yours that wasn't approved before now is.
            if (settled && st.Keys is { } now && now.Except(prev.Keys ?? []).Any())
            {
                Flash(s);
                System.Media.SystemSounds.Asterisk.Play();
            }
        }
        else if (settled && prev.Kind != st.Kind)
            Flash(s);
        // A colour change mid-animation restarts it in the new colour.
        if (prev.Kind != st.Kind && s.Fresh)
        {
            s.Fresh = false;
            StopJustNow(s);
        }
        // On the very first look, something that happened a moment ago animates but doesn't flash.
        if (!settled) s.FlashedFor = StatusSource.EventTime(s.Item, st);
        UpdateFresh(s);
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
        if (ReferenceEquals(e.OriginalSource, _plus))
        {
            StartAdd();
            e.Handled = true;
            return;
        }

        // Dragging anywhere moves the bar; a click on a status without moving opens it.
        var seg = SegmentFrom(e.OriginalSource);
        double x0 = Left, y0 = Top;
        try { DragMove(); } catch (InvalidOperationException) { }

        if (Math.Abs(Left - x0) > 2 || Math.Abs(Top - y0) > 2)
        {
            SetAnchors(Snap(BarRect()));
            Place();
            SavePosition();
        }
        else if (seg is not null && _renaming != seg)
        {
            Open(seg);
        }
    }

    void Open(Segment s)
    {
        if (s.Status.Url is not { } url) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("couldn't open link: " + ex.Message); }
        MarkSeen(s);
    }

    /// <summary>For a branch with new pushes: remember its current commit, so it goes quiet until the next push.</summary>
    void MarkSeen(Segment s)
    {
        if (s.Item.Type != "branch" || s.Status.Kind != Kind.Review || s.Status.Sha is not { } sha) return;
        s.Item.SeenSha = sha;
        Save();
        s.Status = s.Status with { Kind = Kind.Idle, Word = "quiet", ClickHint = "open commits" };
        s.NextPoll = DateTime.MinValue;
        Paint(s);
    }

    void OnRightUp(object sender, MouseButtonEventArgs e)
    {

        var menu = BuildMenu(SegmentFrom(e.OriginalSource));
        menu.PlacementTarget = Root;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    ContextMenu BuildMenu(Segment? seg)
    {
        var styles = Ui.MenuStyles(_cfg.Theme, _cfg.Style);
        var menu = new ContextMenu { Style = (Style)styles["menu"] };
        menu.Resources.MergedDictionaries.Add(styles);

        void Item(string header, Action? click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (click is not null) mi.Click += (_, _) => click();
            menu.Items.Add(mi);
        }

        if (seg is not null)
        {
            var name = seg.Status.Name.Length > 40 ? seg.Status.Name[..39] + "…" : seg.Status.Name;
            Item("> " + name, null, false);
            Item("open", () => Open(seg), seg.Status.Url is not null);
            if (seg.Item.Type is "workflow" or "run" && seg.Status.Kind == Kind.Fail && seg.Status.RunId is long id)
                Item("rerun failed jobs", () => _ = Rerun(seg, id));
            if (seg.Item.Type == "branch" && seg.Status.Kind == Kind.Review)
                Item("mark as seen", () => MarkSeen(seg));
            Item("refresh", () => { seg.NextPoll = DateTime.MinValue; });
            Item("rename tag", () => StartRename(seg));
            Item("remove  (middle-click)", () => Remove(seg));
            menu.Items.Add(new Separator { Style = (Style)styles["sep"] });
        }

        bool full = _cfg.Items.Count >= _cfg.MaxItems;
        Item(full ? $"add status (full, {_cfg.MaxItems} max)" : "add status", StartAdd, !full);
        Item("refresh all", () => { foreach (var s in _segs) s.NextPoll = DateTime.MinValue; });
        Item("open config", () =>
        {
            try { Process.Start(new ProcessStartInfo(_configPath) { UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_configPath}\"")); }
        });
        Item("reload config", ReloadConfig);
        menu.Items.Add(new Separator { Style = (Style)styles["sep"] });
        Item("exit", Close);
        return menu;
    }

    // ---------- inline editing ----------

    TextBox MakeInput(string text, int chars) => new()
    {
        Template = Ui.BoxTemplate,
        Text = text,
        Width = Math.Ceiling(_charW * chars) + 8,
        Background = Brushes.Black,
        Foreground = _fg,
        BorderBrush = _dim,
        CaretBrush = _fg,
        SelectionBrush = Brush(_cfg.Theme.Running),
        FontFamily = _font,
        FontSize = _cfg.Style.FontSize,
        FontWeight = _cfg.Style.Bold ? FontWeights.Bold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(2, 0, 2, 0),
    };

    void FocusInput(TextBox box)
    {
        Activate();
        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
    }

    /// <summary>Turns the + into a text box in the bar. Enter adds, Esc cancels.</summary>
    void StartAdd()
    {
        if (_input is not null && _renaming is null) { FocusInput(_input); return; }
        EndInput();
        if (_segs.Count >= _cfg.MaxItems)
        {
            ShowNotice($"the bar is full ({_cfg.MaxItems} max); remove one first", error: true);
            return;
        }

        var box = MakeInput("", 40);
        Bar.Children.Insert(Bar.Children.IndexOf(_plus!), box);
        _plus!.Visibility = Visibility.Collapsed;
        _input = box;
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await CommitAdd(box); }
            else if (e.Key == Key.Escape) { e.Handled = true; EndInput(); }
        };
        // Clicking away from an empty box closes it; one with text in it stays.
        box.LostKeyboardFocus += (_, _) =>
        {
            if (_input == box && !box.IsReadOnly && box.Text.Trim().Length == 0) EndInput();
        };
        FocusInput(box);
        UpdateTip();
    }

    async Task CommitAdd(TextBox box)
    {
        if (box.IsReadOnly) return;
        var text = box.Text.Trim();
        if (text.Length == 0) { EndInput(); return; }

        // "link" or "link tag words".
        var parts = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        box.IsReadOnly = true;
        ShowNotice("looking it up…");
        try
        {
            var item = await ItemParser.ParseAsync(parts[0], parts.Length > 1 ? parts[1] : null);
            if (_cfg.Items.Any(i => i.Key == item.Key))
            {
                box.IsReadOnly = false;
                ShowNotice(item.Type == "workflow"
                    ? "that workflow is already on the bar; paste a run link to watch one specific run"
                    : "that's already on the bar", error: true);
                FocusInput(box);
                return;
            }
            _cfg.Items.Add(item);
            Save();
            _notice = null;
            Rebuild();
        }
        catch (Exception ex)
        {
            box.IsReadOnly = false;
            ShowNotice(ex.Message, error: true);
            FocusInput(box);
        }
    }

    /// <summary>Swaps a status's tag for a text box. Enter saves (empty means automatic), Esc cancels.</summary>
    void StartRename(Segment s)
    {
        EndInput();
        if (s.Hovered) { s.LeaveTimer?.Stop(); SetHover(s, false); }

        var current = s.Item.Tag ?? StatusSource.DefaultTag(s.Item);
        var box = MakeInput(current, Math.Max(8, current.Length + 4));
        s.TagText.Visibility = Visibility.Collapsed;
        s.Row.Children.Insert(s.Row.Children.IndexOf(s.TagText), box);
        _input = box;
        _renaming = s;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var v = box.Text.Trim();
                s.Item.Tag = v.Length == 0 ? null : v;
                Save();
                Rebuild();
            }
            else if (e.Key == Key.Escape) { e.Handled = true; EndInput(); }
        };
        box.LostKeyboardFocus += (_, _) => { if (_input == box) EndInput(); };
        FocusInput(box);
        UpdateTip();
    }

    void EndInput()
    {
        if (_input is not { } box) return;
        _input = null;
        if (_renaming is { } r)
        {
            _renaming = null;
            r.Row.Children.Remove(box);
            r.TagText.Visibility = Visibility.Visible;
        }
        else
        {
            Bar.Children.Remove(box);
            if (_plus is not null) _plus.Visibility = _segs.Count < _cfg.MaxItems ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateTip();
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
        else
        {
            _tray = new Tray(_cfg.Theme.Background, ShowBar, () =>
            {
                // The menu closes on a click elsewhere only if the window has focus.
                Activate();
                var menu = BuildMenu(null);
                menu.PlacementTarget = Root;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
            });
            UpdateTray();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        base.OnClosed(e);
    }

    // ---------- tray ----------

    Tray? _tray;

    /// <summary>The tray dot takes the colour of the most urgent status; the tooltip counts them.</summary>
    void UpdateTray()
    {
        if (_tray is null) return;
        int Count(params Kind[] k) => _segs.Count(s => k.Contains(s.Status.Kind));
        int failed = Count(Kind.Fail, Kind.Error), running = Count(Kind.Running), waiting = Count(Kind.Review), ok = Count(Kind.Ok, Kind.Merged);
        var c = KindColor(failed > 0 ? Kind.Fail : running > 0 ? Kind.Running : waiting > 0 ? Kind.Review : ok > 0 ? Kind.Ok : Kind.Idle);
        var parts = new List<string>();
        if (failed > 0) parts.Add($"{failed} failed");
        if (running > 0) parts.Add($"{running} running");
        if (waiting > 0) parts.Add($"{waiting} waiting");
        if (ok > 0) parts.Add($"{ok} ok");
        var tip = "Monitor applet" + (parts.Count > 0 ? "\n" + string.Join(" · ", parts) : _segs.Count == 0 ? "\nnothing watched yet" : "");
        _tray.Update(System.Drawing.Color.FromArgb(c.R, c.G, c.B), tip);
    }

    /// <summary>
    /// Brings the bar back: onto a screen if it's somewhere you can't see (a monitor that was unplugged),
    /// above other windows, and blinks it so you can spot it.
    /// </summary>
    internal void ShowBar()
    {
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bar = BarRect();
        if (!vs.Contains(new Point(bar.Left + 4, bar.Top + 4)) || !vs.Contains(new Point(bar.Right - 4, bar.Bottom - 4)))
        {
            var wa = SystemParameters.WorkArea;
            SetAnchors(new Rect(wa.Right - _cw - 16, wa.Bottom - _ch - 8, _cw, _ch));
            Place();
            SavePosition();
        }
        Topmost = false;
        Topmost = true;
        Activate();
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(300))
        {
            RepeatBehavior = new RepeatBehavior(3),
        });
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
        double scale = double.TryParse(Environment.GetEnvironmentVariable("MONITOR_SNAPSHOT_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var sc) ? sc : 2;
        void SavePng(BitmapSource bmp)
        {
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(_snapshotPath!);
            e.Save(fs);
        }

        switch (_snapshotMode)
        {
            case { } m when int.TryParse(m, out var i) && i >= 0 && i < _segs.Count:
                SetHover(_segs[i], true);
                await Task.Delay(400);
                break;
            case { } m when m.StartsWith("add:"):
                // Types a link into the add box, presses Enter, and waits for the new status to load.
                StartAdd();
                _input!.Text = m[4..];
                await CommitAdd(_input);
                var until = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < until && _segs.Any(s => s.Status.Kind == Kind.Loading))
                    await Task.Delay(300);
                break;
            case "fresh":
                // Self-test: every tile as if its event had just happened, frozen at moments of the animation:
                // the dot at the top of its hop, the line growing, fully across, and sliding off.
                foreach (var (s, i) in _segs.Select((s, i) => (s, i)))
                {
                    s.Fresh = true;
                    s.FreshUntil = DateTime.MaxValue;
                    s.Sweep.Fill = new SolidColorBrush(KindColor(s.Status.Kind));
                    s.Row.UpdateLayout();
                    double x0 = Math.Round(SweepStart(s)), w = s.Row.ActualWidth - x0;
                    s.Sweep.Margin = new Thickness(x0, 0, 0, -1);
                    switch (i % 4)
                    {
                        case 0: s.Hop.Y = -5; break;
                        case 1: s.Sweep.Visibility = Visibility.Visible; s.Sweep.Width = w * 0.5; break;
                        case 2: s.Sweep.Visibility = Visibility.Visible; s.Sweep.Width = w; break;
                        case 3: s.Sweep.Visibility = Visibility.Visible; s.Sweep.Width = w * 0.4; s.Sweep.Margin = new Thickness(x0 + w * 0.6, 0, 0, -1); break;
                    }
                }
                await Task.Delay(200);
                break;
            case { } m when m.StartsWith("anim"):
            {
                // Self-test: records the "just now" animation as it plays on a few tiles, as numbered frames
                // named <snapshot>_<ms since start>.png. "anim:1,3" picks the tiles; the first also flashes.
                var picks = m.Length > 5 ? m[5..].Split(',').Select(int.Parse).Where(i => i < _segs.Count).ToList() : [0];
                foreach (var i in picks)
                {
                    var s = _segs[i];
                    s.FreshUntil = DateTime.MaxValue;
                    s.Fresh = true;
                    s.Sweep.Fill = new SolidColorBrush(KindColor(s.Status.Kind));
                    s.Sweep.Visibility = Visibility.Visible;
                    StartJustNow(s);
                }
                Flash(_segs[picks[0]]);
                UpdateLayout();
                var sw = Stopwatch.StartNew();
                var stem = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_snapshotPath!)!, System.IO.Path.GetFileNameWithoutExtension(_snapshotPath)!);
                while (sw.ElapsedMilliseconds < 4300)
                {
                    await Task.Delay(30);
                    var t = sw.ElapsedMilliseconds;
                    var fr = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale),
                        96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    fr.Render(Root);
                    var o = Root.TranslatePoint(new Point(0, 0), this);
                    var e = new PngBitmapEncoder();
                    e.Frames.Add(BitmapFrame.Create(new CroppedBitmap(fr, new Int32Rect((int)(o.X * scale), (int)(o.Y * scale),
                        Math.Min((int)Math.Ceiling(Root.ActualWidth * scale), fr.PixelWidth - (int)(o.X * scale)),
                        Math.Min((int)Math.Ceiling(Root.ActualHeight * scale), fr.PixelHeight - (int)(o.Y * scale))))));
                    using (var fs = File.Create($"{stem}_{t:00000}.png")) e.Save(fs);
                }
                Application.Current.Shutdown();
                return;
            }
            case "badges":
            {
                // Self-test: the real count badge in a range of fonts, with a spinner frame for scale.
                string[] fonts = ["Consolas", "Cascadia Mono", "Lucida Console", "Courier New", "Segoe UI", "Segoe UI Variable Display",
                    "Arial", "Verdana", "Tahoma", "Trebuchet MS", "Georgia", "Impact"];
                var amber = new SolidColorBrush(KindColor(Kind.Review));
                var green = new SolidColorBrush(KindColor(Kind.Ok));
                var panel = new StackPanel { Background = new SolidColorBrush(Col(_cfg.Theme.Background)) };
                foreach (var (f, i) in fonts.Select((f, i) => (f, i)))
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 3, 8, 3) };
                    row.Children.Add(new TextBlock { Text = $"{(char)('A' + i)}  {f}", Width = 230, FontFamily = _font, FontSize = 12,
                        Foreground = _dim, VerticalAlignment = VerticalAlignment.Center });
                    var spin = new ShapePath { Data = _frames[0], Fill = amber, Stroke = amber, StrokeThickness = _cfg.Style.SpinnerOutline };
                    row.Children.Add(new Grid { Width = _cellW, Height = _cellH, Children = { spin } });
                    row.Children.Add(Text(" mb   ", _dim));
                    foreach (var (n, brush) in new[] { ("6", amber), ("3", green), ("12", amber) })
                    {
                        var (b, ink) = MakeBadge();
                        b.Background = brush;
                        // Same cell as on the bar, next to a real dot for comparison.
                        SetBadge(b, ink, n, f, inCell: true);
                        row.Children.Add(new Grid { MinWidth = _cellW, Height = _cellH, Children = { b } });
                        row.Children.Add(Text(" rv ", _dim));
                        row.Children.Add(new Grid { Width = _cellW, Height = _cellH, Children = { new TextBlock { Text = _cfg.Style.SymbolOk, Foreground = brush, FontFamily = _font, FontSize = _cfg.Style.FontSize, FontWeight = _cfg.Style.Bold ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center } } });
                        row.Children.Add(Text(" rv  ", _dim));
                    }
                    panel.Children.Add(row);
                }
                panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                panel.Arrange(new Rect(panel.DesiredSize));
                var pb = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth * scale), (int)Math.Ceiling(panel.ActualHeight * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                pb.Render(panel);
                SavePng(pb);
                Application.Current.Shutdown();
                return;
            }
            case "add":
                StartAdd();
                _input!.Text = "https://github.com/owner/repo/pull/418 lobby";
                _input.CaretIndex = _input.Text.Length;
                break;
            case "rename" when _segs.Count > 1:
                StartRename(_segs[1]);
                break;
            case "menu" when _segs.Count > 1:
                var menu = BuildMenu(_segs[1]);
                menu.PlacementTarget = Root;
                menu.IsOpen = true;
                await Task.Delay(400);
                menu.UpdateLayout();
                var mb = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * scale), (int)Math.Ceiling(menu.ActualHeight * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                mb.Render(menu);
                SavePng(mb);
                menu.IsOpen = false;
                Application.Current.Shutdown();
                return;
        }
        await Task.Delay(150);
        UpdateLayout();

        // Root is drawn at its offset inside the (larger) window, so render window-sized and crop to it.
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(Root);
        var at = Root.TranslatePoint(new Point(0, 0), this);
        var crop = new Int32Rect((int)(at.X * scale), (int)(at.Y * scale),
            Math.Min((int)Math.Ceiling(Root.ActualWidth * scale), rtb.PixelWidth - (int)(at.X * scale)),
            Math.Min((int)Math.Ceiling(Root.ActualHeight * scale), rtb.PixelHeight - (int)(at.Y * scale)));
        SavePng(new CroppedBitmap(rtb, crop));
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
