using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Bottom log panel.
///
/// Rows are <see cref="SelectableTextBlock"/>: they keep the colour-coded look AND allow
/// selecting and copying text (Ctrl+A / Ctrl+C). A read-only TextBox was used before, but it
/// forced a separate "selectable mode" switch and lost the colours.
///
/// Entries arrive from any thread, so they are queued onto the UI thread and the visible list
/// is capped — a long translation must not grow the control forever.
/// </summary>
public sealed class LogPanel : Border
{
    private const int MaxRows = 800;

    private readonly ScrollViewer _scroll;
    private readonly StackPanel _stack;
    private readonly CheckBox _autoScroll;

    public LogPanel()
    {
        Background = Palette.SurfaceBrush;
        BorderBrush = Palette.BorderBrush;
        BorderThickness = new Thickness(0, 1, 0, 0);
        Height = 170;

        _stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 1,
            Margin = new Thickness(10, 6)
        };

        _scroll = new ScrollViewer
        {
            Content = _stack,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };

        // Gap between the "Log" label and the autoscroll checkbox: they used to sit flush
        // against each other and read as a single control.
        _autoScroll = L10n.Content(new CheckBox
        {
            Content = T.S("Przewijaj automatycznie"),
            IsChecked = true,
            FontSize = 11,
            Margin = new Thickness(22, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        }, "Przewijaj automatycznie");

        var copyAll = UiKit.Button("Kopiuj cały log", CopyAll);
        copyAll.FontSize = 11;
        copyAll.Padding = new Thickness(8, 3);
        copyAll.Margin = new Thickness(10, 0, 0, 0);
        L10n.Tip(copyAll, "Kopiuje całą zawartość logu do schowka");

        var clear = UiKit.Button("Wyczyść log", () => _stack.Children.Clear());
        clear.FontSize = 11;
        clear.Padding = new Thickness(8, 3);
        clear.Margin = new Thickness(10, 0, 0, 0);

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _autoScroll, copyAll, clear }
        };

        var title = new TextBlock
        {
            Text = T.S("Log"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.TextDimBrush,
            VerticalAlignment = VerticalAlignment.Center
        };

        var head = new Border
        {
            Background = Palette.SurfaceBrush,
            Padding = new Thickness(10, 4),
            Child = new DockPanel { Children = { title, tools } }
        };
        // The tools dock to the right, so the gap to the title is fixed by the margin above.
        DockPanel.SetDock(tools, Dock.Right);

        // Grid, not DockPanel: two children in a DockPanel both default to Dock.Left and end
        // up side by side, which is why the log content used to be half-width.
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(head);
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);

        Child = root;

        foreach (var e in Logger.Snapshot()) Append(e);
        Logger.Entry += entry => Dispatcher.UIThread.Post(() => Append(entry));
    }

    private void CopyAll()
    {
        var sb = new StringBuilder();
        foreach (var child in _stack.Children)
        {
            if (child is SelectableTextBlock t) sb.AppendLine(t.Text);
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null) _ = clipboard.SetTextAsync(sb.ToString());
        }
        catch (Exception ex)
        {
            Logger.Warn(T.Format("Nie można skopiować logu: {0}", ex.Message));
        }
    }

    private void Append(LogEntry entry)
    {
        var color = entry.Level switch
        {
            LogLevel.Success => Palette.OkBrush,
            LogLevel.Warn => Palette.WarnBrush,
            LogLevel.Error => Palette.ErrorBrush,
            _ => Palette.TextDimBrush
        };

        // SelectableTextBlock keeps the per-line colour and still allows selecting a fragment.
        var row = new SelectableTextBlock
        {
            Text = $"{entry.TimeText}  {entry.Message}",
            FontSize = 11.5,
            Foreground = color,
            FontFamily = new FontFamily("Consolas,Menlo,DejaVu Sans Mono,monospace"),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        _stack.Children.Add(row);
        if (_stack.Children.Count > MaxRows)
            _stack.Children.RemoveAt(0);

        if (_autoScroll.IsChecked == true)
            _scroll.ScrollToEnd();
    }
}
