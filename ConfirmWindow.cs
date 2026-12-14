using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Translapp;

/// <summary>
/// Small modal confirmation dialog.
///
/// Exists because MessageBox-style APIs in Avalonia are not available out of the box and a
/// destructive action (wiping a glossary, closing during a translation) must be confirmed in
/// the application's own styling, with the safe choice focused by default.
/// </summary>
public sealed class ConfirmWindow : Window
{
    private bool _result;

    private ConfirmWindow(string title, string message, string confirmLabel,
        bool danger, string cancelLabel)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.BgBrush;
        ShowInTaskbar = false;

        var body = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Palette.TextBrush,
            FontSize = 13,
            LineHeight = 20
        };

        var confirm = UiKit.Button(confirmLabel, () =>
        {
            _result = true;
            Close();
        }, accent: !danger, danger: danger);
        confirm.MinWidth = 120;

        var cancel = UiKit.Button(cancelLabel, Close);
        cancel.MinWidth = 100;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { cancel, confirm }
        };

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Spacing = 8,
                Children = { body, buttons }
            }
        };

        // Enter confirms, Escape cancels — the conventions users expect from a dialog.
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
            {
                _result = false;
                Close();
            }
            else if (e.Key == Avalonia.Input.Key.Enter)
            {
                _result = true;
                Close();
            }
        };
    }

    /// <summary>Shows the dialog and returns true when the user confirmed.</summary>
    public static async Task<bool> AskAsync(Window owner, string title, string message,
        string confirmLabel = "Tak", bool danger = false, string cancelLabel = "Anuluj")
    {
        var dialog = new ConfirmWindow(title, message, confirmLabel, danger, cancelLabel);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }
}
