using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Translapp;

/// <summary>Reports a one-line status to the shell; error paints it red, ok paints it green.</summary>
public delegate void StatusSink(string text, bool error = false, bool ok = false);

/// <summary>
/// Small helpers that build the repetitive parts of the UI in code.
/// Avalonia has no visual designer here, so keeping construction in one place is what
/// makes the tabs consistent and reviewable.
/// </summary>
public static class UiKit
{
    public static TextBlock H1(string text) => L10n.Text(new TextBlock
    {
        Text = T.S(text),
        FontSize = 17,
        FontWeight = FontWeight.SemiBold,
        Foreground = Palette.TextBrush,
        Margin = new Thickness(0, 0, 0, 2)
    }, text);

    public static TextBlock H2(string text) => L10n.Text(new TextBlock
    {
        Text = T.S(text),
        FontSize = 13,
        FontWeight = FontWeight.SemiBold,
        Foreground = Palette.TextBrush,
        Margin = new Thickness(0, 2, 0, 0)
    }, text);

    public static TextBlock Dim(string text, double size = 12) => L10n.Text(new TextBlock
    {
        Text = T.S(text),
        FontSize = size,
        Foreground = Palette.TextDimBrush,
        TextWrapping = TextWrapping.Wrap
    }, text);

    public static TextBlock Label(string text) => L10n.Text(new TextBlock
    {
        Text = T.S(text),
        FontSize = 12,
        Foreground = Palette.TextDimBrush,
        Margin = new Thickness(0, 0, 0, 3)
    }, text);

    public static Button Button(string text, Action onClick, bool accent = false, bool danger = false)
    {
        var b = L10n.Content(new Button
        {
            Content = T.S(text),
            VerticalAlignment = VerticalAlignment.Center
        }, text);
        if (accent) b.Classes.Add("accent");
        if (danger) b.Classes.Add("danger");
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>Checkbox whose caption is translated; use this instead of `new CheckBox`.</summary>
    public static CheckBox Check(string text, bool isChecked = false) => L10n.Content(new CheckBox
    {
        Content = T.S(text),
        IsChecked = isChecked
    }, text);

    public static TextBox Text(string value, string watermark = "")
    {
        return new TextBox
        {
            Text = value,
            Watermark = watermark
        };
    }

    public static Border Card(Control content, double padding = 14) => new()
    {
        Background = Palette.SurfaceBrush,
        BorderBrush = Palette.BorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(padding),
        Child = content
    };

    public static StackPanel Row(double spacing = 8, params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Column(double spacing = 6, params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>Label above a control — the layout used everywhere in the settings tabs.</summary>
    public static StackPanel Field(string label, Control control, string? hint = null)
    {
        var col = new StackPanel { Orientation = Orientation.Vertical, Spacing = 3 };
        col.Children.Add(Label(label));
        col.Children.Add(control);
        if (hint is not null) col.Children.Add(Dim(hint, 11));
        return col;
    }

    /// <summary>
    /// Label above a row of controls. The controls must not already have a parent — a control
    /// can only live in one place in the visual tree, and re-parenting it throws at startup.
    /// Use this instead of building a Field and then replacing its child.
    /// </summary>
    public static StackPanel FieldRow(string label, double spacing, params Control[] controls)
    {
        var row = new Grid();
        row.ColumnDefinitions = new ColumnDefinitions(
            string.Join(",", Enumerable.Repeat("Auto", controls.Length - 1)) +
            (controls.Length > 1 ? ",*" : "*"));

        for (var i = 0; i < controls.Length; i++)
        {
            controls[i].Margin = new Thickness(i == 0 ? 0 : spacing, 0, 0, 0);
            Grid.SetColumn(controls[i], i);
            row.Children.Add(controls[i]);
        }

        var col = new StackPanel { Orientation = Orientation.Vertical, Spacing = 3 };
        col.Children.Add(Label(label));
        col.Children.Add(row);
        return col;
    }

    public static Border Separator() => new()
    {
        Height = 1,
        Background = Palette.BorderBrush,
        Margin = new Thickness(0, 8)
    };

    public static TextBlock Status(string text = "", IBrush? brush = null) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = brush ?? Palette.TextDimBrush,
        TextWrapping = TextWrapping.Wrap
    };

    /// <summary>Colour-coded single-line status used by every tab's footer.</summary>
    public static void SetStatus(TextBlock target, string text, bool error = false, bool ok = false)
    {
        // The bottom status bar is user-facing text and must follow the interface language.
        target.Text = T.S(text);
        target.Foreground = error ? Palette.ErrorBrush : ok ? Palette.OkBrush : Palette.TextDimBrush;
    }
}
