using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Translapp.Core;
using Translapp.Core.Books;

namespace Translapp.Views;

/// <summary>
/// Read-only table for "Podgląd pliku" (game lines) and the EPUB paragraph preview.
///
/// For a book that is being translated it can also follow the job live: the window polls the
/// translator's blocks a few times per second and updates only the rows whose text actually
/// changed, so the table never flashes and the scroll position never jumps.
///
/// Two things make that possible and both matter:
///   • the bound collection is an <see cref="ObservableCollection{T}"/> that is synced
///     incrementally — replacing ItemsSource outright (as 1.20 did) rebuilds every container
///     on every tick, which the user sees as a visible refresh;
///   • each row raises PropertyChanged, and the row template binds to it, so a finished
///     paragraph repaints one cell instead of recreating the list.
///
/// Virtualising ListBox: a 13 000-paragraph book must not materialise 13 000 controls.
/// </summary>
public sealed class LinePreviewWindow : Window
{
    private readonly ListBox _list;
    private readonly TextBlock _summary;
    private readonly TextBlock _hint;
    private readonly CheckBox _onlyMissing;
    private readonly TextBox _filter;
    private readonly CheckBox _live;
    private readonly DispatcherTimer? _timer;
    private readonly Button _copyButton;
    private readonly CheckBox _autoScroll;
    private readonly TextBlock _etaText;

    private readonly IReadOnlyList<LinePreviewRow> _all;
    private readonly string _subject;

    /// <summary>Live job reading; null for a finished or non-live file.</summary>
    private Func<LiveJobStats?>? _stats;

    /// <summary>
    /// Last row scrolled to. Autoscroll must fire once per newly finished paragraph, not once
    /// per tick: a ScrollIntoView on every 700 ms would fight the user's own scrolling.
    /// </summary>
    private LinePreviewRow? _lastAutoScrolled;

    /// <summary>Pixel width of the key column, measured once from the file being previewed.</summary>
    private readonly double _keyWidth;

    /// <summary>Rows currently visible after the filter — the only collection the list binds to.</summary>
    private readonly ObservableCollection<LinePreviewRow> _visible = new();

    private Action<IReadOnlyList<LinePreviewRow>>? _refreshSource;

    public LinePreviewWindow(string title, IReadOnlyList<LinePreviewRow> rows)
    {
        _subject = title;
        Title = T.S("Podgląd") + " — " + _subject;
        Width = 1180;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.BgBrush;

        _all = rows;
        _filter = UiKit.Text("", T.S("filtruj (klucz lub tekst)"));
        _onlyMissing = UiKit.Check("Tylko bez tłumaczenia");
        _live = UiKit.Check("Odświeżaj na żywo");
        _autoScroll = UiKit.Check("Przewijaj do ostatniego akapitu");
        _hint = UiKit.Dim("", 11);
        _hint.TextTrimming = TextTrimming.CharacterEllipsis;

        // Measured BEFORE the list is built: the row template captures the width in a closure,
        // so assigning it afterwards would capture zero and collapse the column.
        //
        // The key column is sized from the data ONCE and shared by the header and every row.
        // Letting each grid use "Auto" would give the header column the width of the word
        // "Klucz" and the rows the width of a file name — the header labels for Oryginał and
        // Tłumaczenie would then sit at different x positions than their own data.
        _keyWidth = MeasureKeyColumn(rows);

        _list = new ListBox
        {
            ItemsSource = _visible,
            ItemTemplate = new FuncDataTemplate<LinePreviewRow>((_, _) => BuildRow(_keyWidth), supportsRecycling: true),
            Background = Palette.SurfaceBrush
        };

        _summary = UiKit.Dim(T.Format("{0} linii", rows.Count));
        _etaText = UiKit.Dim("");

        var head = new Border
        {
            Background = Palette.SurfaceBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8),
            Child = new Grid
            {
                ColumnDefinitions = Columns(_keyWidth),
                Children = { Header("Nr"), Header("Klucz", 1), Header("Oryginał", 3), Header("Tłumaczenie", 4) }
            }
        };

        var top = UiKit.Row(10, _filter, _onlyMissing, _live, _autoScroll, _summary, _etaText);
        top.Margin = new Thickness(12, 8);

        _copyButton = UiKit.Button("Kopiuj akapit", () => CopySelected(LinePreviewRow.CopyMode.Both));
        _copyButton.IsEnabled = false;
        L10n.Tip(_copyButton, "Ctrl+C kopiuje oryginał i tłumaczenie razem");

        // The one-shot hint starts empty; SyncCopyState fills it once a row is selected.
        _hint.Text = "";

        var close = UiKit.Button("Zamknij", Close);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { _copyButton, close }
        };
        Grid.SetColumn(buttons, 1);

        var footer = new Border
        {
            Padding = new Thickness(12, 8),
            Background = Palette.SurfaceBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { _hint, buttons }
            }
        };

        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);

        var root = new DockPanel();
        root.Children.Add(head);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_list);
        Content = root;

        _filter.TextChanged += (_, _) => ApplyFilter();
        _onlyMissing.IsCheckedChanged += (_, _) => ApplyFilter();
        _list.SelectionChanged += (_, _) => SyncCopyState();

        BuildContextMenu();

        // Ctrl+C copies the paragraph together with its translation — the common case is
        // carrying one paragraph out of the program, not the whole list.
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                CopySelected(LinePreviewRow.CopyMode.Both);
                e.Handled = true;
            }
        };

        // Live refresh: the rows are mutated by the translation job, so the view is repainted
        // on a timer. The rows themselves are updated in place — see RefreshLive.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => RefreshLive();
        _live.IsCheckedChanged += (_, _) =>
        {
            if (_live.IsChecked == true) _timer.Start();
            else _timer.Stop();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            T.Changed -= OnLanguageChanged;
        };

        // Tytuł okna też jest tekstem interfejsu — bez tego zostawał w języku z chwili otwarcia.
        T.Changed += OnLanguageChanged;

        ApplyFilter();
        SyncCopyState();
    }

    /// <summary>Odświeża tytuł okna po zmianie języka interfejsu.</summary>
    private void OnLanguageChanged()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                Title = T.S("Podgląd") + " — " + _subject;
                L10n.Refresh();
                SyncCopyState();
            }
            catch { /* okno mogło już zostać zamknięte */ }
        });
    }

    /// <summary>
    /// Turns the window into a live view of a running translation: the callback replaces the
    /// row list on every tick, and the only-missing filter stays useful while it fills in.
    /// </summary>
    public void EnableLive(Action<IReadOnlyList<LinePreviewRow>> refreshSource, Func<LiveJobStats?>? stats = null)
    {
        _refreshSource = refreshSource;
        _stats = stats;
        _live.IsVisible = true;
        _live.IsChecked = true;
        _onlyMissing.IsChecked = true;

        // Autoscroll matters most while following a job, so it starts on — but it stays a
        // checkbox, because reading an earlier paragraph is a legitimate thing to want and a
        // forced jump every 700 ms would make that impossible. The estimate has nothing live to
        // report until EnableLive is called, so it only appears here.
        _autoScroll.IsVisible = true;
        _autoScroll.IsChecked = true;
        _etaText.IsVisible = true;

        _timer?.Start();
    }

    private void RefreshLive()
    {
        if (_refreshSource is null) return;

        try
        {
            _refreshSource(_all);

            // A row that just received a translation may have to leave the filtered view, but
            // only then: recomputing membership on every tick would reshuffle the list under the
            // user's cursor for no reason. The sync below is incremental, so even a membership
            // change moves existing containers instead of rebuilding them.
            ApplyFilter();
            UpdateEstimate();
            AutoScrollToLatest();
        }
        catch
        {
            // A repaint must never take the window down.
        }
    }

    /// <summary>
    /// Scrolls to the last paragraph that has a translation — once, and only when that paragraph
    /// changed. Scrolling on every tick would keep the view pinned and make any attempt to read
    /// an earlier paragraph impossible.
    /// </summary>
    private void AutoScrollToLatest()
    {
        if (_autoScroll.IsChecked != true) return;

        LinePreviewRow? latest = null;
        for (var i = _all.Count - 1; i >= 0; i--)
        {
            if (_all[i].HasTranslation) { latest = _all[i]; break; }
        }

        if (latest is null || ReferenceEquals(latest, _lastAutoScrolled)) return;
        _lastAutoScrolled = latest;

        // The row may be filtered out — scrolling to something invisible does nothing, so the
        // list is asked about the item it actually holds.
        if (!_visible.Contains(latest)) return;

        _list.ScrollIntoView(latest);
    }

    /// <summary>
    /// Writes the estimate into its own label. Formatting lives here, the arithmetic in
    /// <see cref="LiveJobStats.Eta"/> — the reason is that the arithmetic is what needs a test,
    /// and a test cannot reach into a control.
    /// </summary>
    private void UpdateEstimate()
    {
        if (_stats is null) return;

        LiveJobStats? s;
        try { s = _stats(); }
        catch { return; }
        if (s is null) return;

        var eta = s.Eta;
        if (eta is null)
        {
            // No estimate yet (too few paragraphs this session) or the job is over.
            UiKit.SetStatus(_etaText, s.Running && s.Remaining > 0
                ? T.S("Szacowanie czasu: zbieram dane…")
                : "");
            return;
        }

        UiKit.SetStatus(_etaText,
            T.Format("Pozostało około {0}  •  {1:0.#} akapitów/min  •  koniec około {2}",
                Humanize(eta.Value),
                s.RatePerMinute,
                DateTime.Now.Add(eta.Value).ToString("HH:mm")));
    }

    /// <summary>
    /// "3 min 20 s" reads better than "00:03:20" and survives translation. Hours only appear
    /// when there are hours: a book that finishes in 400 s must not say "0 godz. 6 min".
    /// </summary>
    private static string Humanize(TimeSpan t)
    {
        if (t.TotalSeconds < 60) return $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} s";
        if (t.TotalMinutes < 60)
        {
            var min = (int)t.TotalMinutes;
            var sec = t.Seconds;
            return sec == 0 ? $"{min} min" : $"{min} min {sec} s";
        }

        var hours = (int)t.TotalHours;
        var minutes = t.Minutes;
        return minutes == 0 ? $"{hours} godz." : $"{hours} godz. {minutes} min";
    }

    /// <summary>
    /// Recomputes which rows the filter lets through and brings <see cref="_visible"/> in line
    /// with it using per-item operations only. Removing and inserting individual items keeps
    /// existing containers alive; assigning a new ItemsSource would recreate all of them.
    /// </summary>
    private void ApplyFilter()
    {
        var q = _filter.Text?.Trim() ?? "";
        var onlyMissing = _onlyMissing.IsChecked == true;

        var desired = _all.Where(r =>
            (!onlyMissing || !r.HasTranslation) &&
            (q.Length == 0 ||
             r.Key.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             r.Source.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             r.Result.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        SyncVisible(desired);

        var done = _all.Count(r => r.HasTranslation);
        UiKit.SetStatus(_summary,
            T.Format("{0} z {1} linii  •  przetłumaczone {2} ({3}%)",
                _visible.Count, _all.Count, done,
                (100.0 * done / Math.Max(1, _all.Count)).ToString("0.#")));

        SyncCopyState();
    }

    /// <summary>
    /// Minimal edit script turning the current view into <paramref name="desired"/>: drop what
    /// no longer belongs, then move the survivors and insert the newcomers at their positions.
    /// </summary>
    private void SyncVisible(List<LinePreviewRow> desired)
    {
        var keep = new HashSet<LinePreviewRow>(desired, ReferenceComparer.Instance);

        for (var i = _visible.Count - 1; i >= 0; i--)
            if (!keep.Contains(_visible[i])) _visible.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            var row = desired[i];
            var at = IndexOf(row);

            if (at < 0) _visible.Insert(i, row);
            else if (at != i) _visible.Move(at, i);
        }
    }

    private int IndexOf(LinePreviewRow row)
    {
        for (var i = 0; i < _visible.Count; i++)
            if (ReferenceEquals(_visible[i], row)) return i;
        return -1;
    }

    private sealed class ReferenceComparer : IEqualityComparer<LinePreviewRow>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(LinePreviewRow? a, LinePreviewRow? b) => ReferenceEquals(a, b);
        public int GetHashCode(LinePreviewRow o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
    }

    // ---------------------------------------------------------------- copying

    private void BuildContextMenu()
    {
        var menu = new ContextMenu();

        var both = MenuItem("Kopiuj akapit", () => CopySelected(LinePreviewRow.CopyMode.Both));
        var src = MenuItem("Kopiuj oryginał", () => CopySelected(LinePreviewRow.CopyMode.Source));
        var dst = MenuItem("Kopiuj tłumaczenie", () => CopySelected(LinePreviewRow.CopyMode.Translation));

        menu.Items.Add(both);
        menu.Items.Add(src);
        menu.Items.Add(dst);
        _list.ContextMenu = menu;

        // A right click does not select a ListBox row, so the menu would act on whatever was
        // selected before. Select the row under the pointer first, then let the menu open.
        _list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_list).Properties.IsRightButtonPressed) SelectRowUnder(e.Source as Visual);
        }, RoutingStrategies.Tunnel);
    }

    private static MenuItem MenuItem(string key, Action onClick)
    {
        var item = L10n.Content(new MenuItem { Header = T.S(key) }, key);
        item.Click += (_, _) => onClick();
        return item;
    }

    private void SelectRowUnder(Visual? source)
    {
        var item = source?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is LinePreviewRow row) _list.SelectedItem = row;
    }

    private void SyncCopyState()
    {
        var row = _list.SelectedItem as LinePreviewRow;

        _copyButton.IsEnabled = row is not null;

        // The context menu entries are only useful with a row under the pointer; grey them out
        // rather than letting a click copy an empty string.
        if (_list.ContextMenu is null) return;
        foreach (var item in _list.ContextMenu.Items.OfType<MenuItem>())
            item.IsEnabled = row is not null;

        if (row is null) SetHint("Zaznacz akapit, aby go skopiować");
    }

    // The hint is its own small line, not the shared status bar: it carries copy feedback and
    // must not overwrite the job status the shell shows at the bottom of the main window.
    private void SetHint(string text, bool error = false, bool ok = false)
    {
        _hint.Text = T.S(text);
        _hint.Foreground = error ? Palette.ErrorBrush : ok ? Palette.OkBrush : Palette.TextDimBrush;
    }

    private void SetHintFormat(string pattern, params object?[] args)
    {
        _hint.Text = TF.Format(pattern, args);
        _hint.Foreground = Palette.OkBrush;
    }

    private void CopySelected(LinePreviewRow.CopyMode mode)
    {
        if (_list.SelectedItem is not LinePreviewRow row) return;

        var text = row.CopyText(mode);
        if (text.Length == 0)
        {
            SetHint("Ten akapit nie ma tekstu do skopiowania", error: true);
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;

            _ = clipboard.SetTextAsync(text);

            var pattern = mode switch
            {
                LinePreviewRow.CopyMode.Source => "Skopiowano oryginał akapitu {0}",
                LinePreviewRow.CopyMode.Translation => "Skopiowano tłumaczenie akapitu {0}",
                _ => row.Result.Length > 0
                    ? "Skopiowano akapit {0} razem z tłumaczeniem"
                    : "Skopiowano akapit {0} (bez tłumaczenia)"
            };

            SetHintFormat(pattern, row.Number);
        }
        catch (Exception ex)
        {
            _hint.Text = TF.Format("Nie można skopiować: {0}", ex.Message);
            _hint.Foreground = Palette.ErrorBrush;
        }
    }

    // ---------------------------------------------------------------- rendering

    /// <summary>
    /// Column template shared by the header and every row, so both interpret the same widths.
    /// A method rather than a constant because the key width depends on the file being shown.
    /// </summary>
    private static ColumnDefinitions Columns(double keyWidth) =>
        new($"70,{keyWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},2,*,*");

    /// <summary>
    /// Width of the key column, measured from the longest key in the file. Measured rather than
    /// guessed: keys here are XHTML file names and "index_split_000.html" needs roughly twice
    /// the room of "ch.xhtml". Clamped so one pathological name cannot squeeze the text columns
    /// out of the window — beyond the cap the key is ellipsised instead.
    /// </summary>
    private static double MeasureKeyColumn(IReadOnlyList<LinePreviewRow> rows)
    {
        const double minWidth = 56;
        const double maxWidth = 340;

        var typeface = new Typeface(FontFamily.Parse("Consolas,Menlo,DejaVu Sans Mono,monospace"));
        var widest = 0.0;

        foreach (var row in rows)
        {
            if (row.Key.Length == 0) continue;

            var text = new FormattedText(row.Key,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                11.5,
                Palette.AccentBrush);

            if (text.Width > widest) widest = text.Width;
        }

        // +16 leaves a gap between the longest key and the text column beside it.
        return Math.Clamp(widest + 16, minWidth, maxWidth);
    }

    private static TextBlock Header(string text, int column = 0)
    {
        var tb = L10n.Text(new TextBlock
        {
            Text = T.S(text),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.TextDimBrush,
            VerticalAlignment = VerticalAlignment.Center
        }, text);
        if (column > 0) Grid.SetColumn(tb, column);
        return tb;
    }

    /// <summary>
    /// Builds one row of the table. Every value is BOUND, not assigned: the container is
    /// recycled across rows and mutated in place by the live refresh, and a direct Text
    /// assignment would either show the wrong paragraph after recycling or force the whole
    /// list to be rebuilt to show a change.
    /// </summary>
    private static Control BuildRow(double keyWidth)
    {
        var grid = new Grid
        {
            // Sized to the key text, not a guessed 70 px: the key used to sit in a box far
            // too wide for it while the two text columns — the ones a reader actually looks
            // at — were squeezed. The two star columns keep whatever is left.
            ColumnDefinitions = Columns(keyWidth),
            Margin = new Thickness(0, 1)
        };

        var num = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("Consolas,Menlo,DejaVu Sans Mono,monospace")
        };
        num.Bind(TextBlock.TextProperty, new Binding(nameof(LinePreviewRow.NumberText)));
        num.Bind(TextBlock.ForegroundProperty, new Binding(nameof(LinePreviewRow.StateBrush)));
        grid.Children.Add(num);

        var key = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.AccentBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = new FontFamily("Consolas,Menlo,DejaVu Sans Mono,monospace")
        };
        key.Bind(TextBlock.TextProperty, new Binding(nameof(LinePreviewRow.DisplayKey)));
        Grid.SetColumn(key, 1);
        grid.Children.Add(key);

        var src = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.TextDimBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(8, 0)
        };
        src.Bind(TextBlock.TextProperty, new Binding(nameof(LinePreviewRow.DisplaySource)));
        Grid.SetColumn(src, 3);
        grid.Children.Add(src);

        var dst = new TextBlock
        {
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(8, 0)
        };
        dst.Bind(TextBlock.TextProperty, new Binding(nameof(LinePreviewRow.DisplayResult)));
        dst.Bind(TextBlock.ForegroundProperty, new Binding(nameof(LinePreviewRow.ResultBrush)));
        Grid.SetColumn(dst, 4);
        grid.Children.Add(dst);

        return grid;
    }
}

/// <summary>
/// One row of the preview table. The raw <see cref="Source"/> and <see cref="Result"/> are kept
/// whole — copying must not hand the user a truncated line — while the display properties
/// shorten what the table draws.
///
/// The setters raise PropertyChanged because the live refresh mutates these objects while the
/// list is bound to them: without notification the table would show stale text until something
/// forced a full rebuild.
/// </summary>
public sealed class LinePreviewRow : INotifyPropertyChanged
{
    /// <summary>Which of the two texts a copy request should produce.</summary>
    public enum CopyMode { Source, Translation, Both }

    private int _number;
    private string _key = "";
    private string _source = "";
    private string _result = "";
    private string _state = "";
    private bool _hasTranslation;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Number
    {
        get => _number;
        set { if (_number == value) return; _number = value; Raise(nameof(NumberText)); }
    }

    public string Key
    {
        get => _key;
        set { if (_key == value) return; _key = value; Raise(nameof(DisplayKey)); }
    }

    public string Source
    {
        get => _source;
        set { if (_source == value) return; _source = value; Raise(nameof(DisplaySource)); }
    }

    public string Result
    {
        get => _result;
        set
        {
            if (_result == value) return;
            _result = value;
            Raise(nameof(DisplayResult));
            Raise(nameof(ResultBrush));
        }
    }

    public string State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            Raise(nameof(StateBrush));
            Raise(nameof(ResultBrush));
        }
    }

    /// <summary>True when this row already carries a translated text (drives colour and filter).</summary>
    public bool HasTranslation
    {
        get => _hasTranslation;
        set
        {
            if (_hasTranslation == value) return;
            _hasTranslation = value;
            Raise(nameof(ResultBrush));
        }
    }

    public string NumberText => _number.ToString();
    public string DisplayKey => Truncate(_key, 90);
    public string DisplaySource => Truncate(_source, 400);
    public string DisplayResult => Truncate(_result, 400);

    /// <summary>Colour of the row number, keyed by the job state.</summary>
    public IBrush StateBrush => State switch
    {
        "OK" => Palette.OkBrush,
        "pusta" => Palette.WarnBrush,
        "—" => Palette.TextDimBrush,
        "błąd" => Palette.ErrorBrush,
        "w toku" => Palette.AccentBrush,
        _ => Palette.TextBrush
    };

    /// <summary>Colour of the translation cell: bright when translated, state-coloured otherwise.</summary>
    public IBrush ResultBrush => HasTranslation ? Palette.TextBrush : StateBrush;

    /// <summary>
    /// What lands on the clipboard. It always uses the WHOLE source and translation, never the
    /// shortened display values — a copied paragraph that silently stops at 400 characters is
    /// worse than no copy at all.
    ///
    /// The combined mode puts the original above the translation with no separator line: it
    /// pastes straight into a document or a bug report, and a paragraph without a translation
    /// degrades to just the original instead of a dangling blank line.
    /// </summary>
    public string CopyText(CopyMode mode) => mode switch
    {
        CopyMode.Source => _source,
        CopyMode.Translation => _result,
        _ => _source.Length == 0 ? _result
            : _result.Length == 0 ? _source
            : _source + Environment.NewLine + _result
    };

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
