using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorApplet;

/// <summary>A small prompt with one or more labelled text boxes.</summary>
public sealed class InputDialog : Window
{
    readonly List<TextBox> _boxes = [];

    public string[] Values => _boxes.Select(b => b.Text.Trim()).ToArray();

    public InputDialog(string title, (string label, string value)[] fields, string? error = null)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(14) };
        foreach (var (label, value) in fields)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap });
            var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 10), FontFamily = new FontFamily("Consolas"), Padding = new Thickness(3) };
            _boxes.Add(box);
            panel.Children.Add(box);
        }
        if (error is not null)
            panel.Children.Add(new TextBlock { Text = error, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 72, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 2, 8, 2) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Padding = new Thickness(8, 2, 8, 2) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) =>
        {
            if (_boxes.Count == 0) return;
            _boxes[0].Focus();
            _boxes[0].SelectAll();
        };
    }
}
