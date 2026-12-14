using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Drag &amp; drop plumbing shared by every path field.
///
/// A drop can carry folders, files or both; the caller decides what it accepts. The handler
/// reports whether it consumed the drop, so a rejected drag shows the normal "no drop"
/// cursor instead of silently doing nothing.
///
/// Uses the current Avalonia API (<see cref="IDataTransfer"/>). The older IDataObject
/// overloads still work but are deprecated in 11.3 and produce CS0618 on every build.
/// </summary>
public static class DropTarget
{
    /// <summary>Marks a control as a drop area for folders.</summary>
    public static void ForFolder(Control control, Action<string> onFolder) =>
        Attach(control, items => items.FirstOrDefault(Directory.Exists), onFolder);

    /// <summary>Marks a control as a drop area for a file with one of the given extensions.</summary>
    public static void ForFile(Control control, Action<string> onFile, params string[] extensions) =>
        Attach(control,
            items => items.FirstOrDefault(p =>
                File.Exists(p) &&
                (extensions.Length == 0 ||
                 extensions.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase)))),
            onFile);

    private static void Attach(Control control, Func<IEnumerable<string>, string?> pick, Action<string> onAccept)
    {
        DragDrop.SetAllowDrop(control, true);

        control.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var path = pick(ExtractPaths(e.DataTransfer));
            e.DragEffects = path is null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        });

        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var path = pick(ExtractPaths(e.DataTransfer));
            if (path is not null) onAccept(path);
            e.Handled = true;
        });
    }

    /// <summary>
    /// Reads the dropped paths. Files come through the file format; the text format is read
    /// as a fallback for drags that arrive as paths in plain text (some Linux file managers).
    /// </summary>
    public static List<string> ExtractPaths(IDataTransfer? transfer)
    {
        var result = new List<string>();
        if (transfer is null) return result;

        try
        {
            var files = transfer.TryGetFiles();
            if (files is not null)
            {
                foreach (var f in files)
                {
                    var path = f.TryGetLocalPath();
                    if (!string.IsNullOrWhiteSpace(path)) result.Add(path!);
                }
            }
        }
        catch
        {
            // File format absent — fall through to text.
        }

        if (result.Count == 0)
        {
            try
            {
                var text = transfer.TryGetText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    foreach (var line in text.Split('\n'))
                    {
                        var p = line.Trim().TrimEnd('\r');
                        if (p.Length == 0) continue;

                        if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                        {
                            try { p = new Uri(p).LocalPath; } catch { continue; }
                        }

                        if (Directory.Exists(p) || File.Exists(p)) result.Add(p);
                    }
                }
            }
            catch
            {
                // No text format either; an empty list is the honest answer.
            }
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Wraps a path field into a row: [ drop area with the text box ] [ clear ] [ browse ]
    /// and returns the parts the caller needs to wire up. The clear button is disabled
    /// automatically while a translation is running, because emptying a path mid-job would
    /// leave the job writing into a folder nobody can see.
    /// </summary>
    public static (Border Drop, Button Clear, Grid Row) PathField(
        Control inner, string hint, Action<string> onDrop, Action onClear,
        Func<IEnumerable<string>, string?> pick, params (Control Control, double Margin)[] trailing)
    {
        var drop = Wrap(inner, hint, onDrop, pick);

        var clear = UiKit.Button("✕", onClear, danger: true);
        clear.Padding = new Thickness(9, 2);
        clear.MinHeight = 30;
        clear.MinWidth = 32;
        clear.VerticalAlignment = VerticalAlignment.Center;
        L10n.Tip(clear, "Wyczyść pole");

        var columns = new List<string> { "*", "Auto" };
        columns.AddRange(trailing.Select(_ => "Auto"));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns)) };
        row.Children.Add(drop);

        clear.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(clear, 1);
        row.Children.Add(clear);

        for (var i = 0; i < trailing.Length; i++)
        {
            var c = trailing[i].Control;
            c.Margin = new Thickness(trailing[i].Margin, 0, 0, 0);
            Grid.SetColumn(c, i + 2);
            row.Children.Add(c);
        }

        return (drop, clear, row);
    }

    /// <summary>
    /// Wraps a control so it looks and behaves like a drop area: the border highlights while
    /// a compatible item hovers over it.
    /// </summary>
    public static Border Wrap(Control inner, string hint, Action<string> onDrop,
        Func<IEnumerable<string>, string?> pick)
    {
        var border = new Border
        {
            Background = Palette.SurfaceAltBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = inner
        };

        DragDrop.SetAllowDrop(border, true);

        border.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var path = pick(ExtractPaths(e.DataTransfer));
            if (path is null)
            {
                e.DragEffects = DragDropEffects.None;
            }
            else
            {
                e.DragEffects = DragDropEffects.Copy;
                border.BorderBrush = Palette.AccentBrush;
            }
            e.Handled = true;
        });

        border.AddHandler(DragDrop.DragLeaveEvent, (_, _) => border.BorderBrush = Palette.BorderBrush);

        border.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            border.BorderBrush = Palette.BorderBrush;
            var path = pick(ExtractPaths(e.DataTransfer));
            if (path is not null) onDrop(path);
            e.Handled = true;
        });

        L10n.Tip(border, hint);
        return border;
    }
}
