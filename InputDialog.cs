using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace MonitorApplet;

/// <summary>A small prompt with one or more labelled text boxes, styled like the bar.</summary>
public sealed class InputDialog : Window
{
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    static readonly ControlTemplate BoxTemplate = (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate TargetType='TextBox' {Ns}>" +
        "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='3' Padding='5,4'>" +
        "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>" +
        "</Border></ControlTemplate>");

    static readonly ControlTemplate ButtonTemplate = (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate TargetType='Button' {Ns}>" +
        "<Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' CornerRadius='3'>" +
        "<ContentPresenter/></Border></ControlTemplate>");

    readonly List<TextBox> _boxes = [];

    public string[] Values => _boxes.Select(b => b.Text.Trim()).ToArray();

    public InputDialog(string title, (string label, string value)[] fields, ThemeConfig theme, StyleConfig style, string? error = null)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var bg = B(theme.Background);
        var fg = B(theme.Foreground);
        var dim = B(theme.Dim);
        var border = B(theme.Border);
        var hover = B(theme.Hover);
        var font = new FontFamily(style.Font);
        var weight = style.Bold ? FontWeights.Bold : FontWeights.Normal;
        var size = style.FontSize;

        TextBlock Label(string text, Brush brush) => new()
        {
            Text = text, Foreground = brush, FontFamily = font, FontWeight = weight, FontSize = size - 1,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5),
        };

        var panel = new StackPanel { Margin = new Thickness(14, 10, 14, 12) };

        var head = Label("> " + title.ToLowerInvariant(), dim);
        head.Margin = new Thickness(0, 0, 0, 10);
        head.Cursor = Cursors.SizeAll;
        head.MouseLeftButtonDown += (_, _) => DragMove();
        panel.Children.Add(head);

        foreach (var (label, value) in fields)
        {
            panel.Children.Add(Label(label, dim));
            var box = new TextBox
            {
                Text = value,
                Template = BoxTemplate,
                Background = Brushes.Black,
                Foreground = fg,
                BorderBrush = border,
                CaretBrush = fg,
                SelectionBrush = B(theme.Running),
                FontFamily = font,
                FontWeight = weight,
                FontSize = size,
                Margin = new Thickness(0, 0, 0, 12),
            };
            box.GotKeyboardFocus += (_, _) => box.BorderBrush = dim;
            box.LostKeyboardFocus += (_, _) => box.BorderBrush = border;
            _boxes.Add(box);
            panel.Children.Add(box);
        }

        if (error is not null)
        {
            var err = Label(error, B(theme.Fail));
            err.Margin = new Thickness(0, 0, 0, 12);
            panel.Children.Add(err);
        }

        Button Btn(string text, Brush brush)
        {
            var b = new Button
            {
                Content = text, Template = ButtonTemplate, Background = Brushes.Transparent, Foreground = brush,
                FontFamily = font, FontWeight = weight, FontSize = size, Padding = new Thickness(6, 2, 6, 2),
                Cursor = Cursors.Hand, Margin = new Thickness(6, 0, 0, 0),
            };
            b.MouseEnter += (_, _) => b.Background = hover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            return b;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Btn("[ esc cancel ]", dim);
        cancel.IsCancel = true;
        var ok = Btn("[ enter ok ]", fg);
        ok.IsDefault = true;
        ok.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        Content = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = panel,
        };

        Loaded += (_, _) =>
        {
            Activate();
            if (_boxes.Count == 0) return;
            _boxes[0].Focus();
            _boxes[0].SelectAll();
        };
    }

    static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
