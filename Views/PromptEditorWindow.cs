using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Translapp.Core;

namespace Translapp.Views;

/// <summary>
/// Editor for prompts.csv.
///
/// Prompts live in a CSV file rather than in the binary, so they can be edited here, in a
/// text editor or in a spreadsheet. This window is a convenience: it edits the same records
/// and writes the same file, with a live preview of the exact system message the model
/// receives — that preview is what makes the format contract and the appended glossary
/// visible instead of guessed.
/// </summary>
public sealed class PromptEditorWindow : Window
{
    private readonly string _mode;
    private readonly List<PromptProfile> _prompts;
    private readonly ListBox _list = new() { Width = 260 };
    private readonly TextBox _id = UiKit.Text("");
    private readonly TextBox _name = UiKit.Text("");
    private readonly ComboBox _modeBox = new() { MinWidth = 130 };
    private readonly TextBox _role = new() { AcceptsReturn = true, Height = 60, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _rules = new() { AcceptsReturn = true, Height = 150, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _proof = new() { AcceptsReturn = true, Height = 56, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Consolas,Menlo,DejaVu Sans Mono,monospace"),
        FontSize = 11.5
    };

    private PromptProfile? _current;
    private bool _loading;
    private Button _deleteButton = null!;
    private Button _duplicateButton = null!;
    private readonly TextBlock _readonlyNote = UiKit.Dim("");

    public PromptEditorWindow(string mode)
    {
        _mode = mode;
        _prompts = PromptCatalog.Load();

        Title = "Prompt dla AI — prompts.csv";
        Width = 1180;
        Height = 780;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.BgBrush;

        _modeBox.ItemsSource = new[] { "both", "game", "book", "proof" };

        // Nazwy promptow wbudowanych sa tlumaczone przy wyswietlaniu — w CSV leza w jednym jezyku.
        // null-guard: Avalonia wola szablon takze dla pustej pozycji (ItemsSource == null
        // w trakcie ReloadList) — bez tego NRE i crash calego edytora.
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PromptProfile>((p, _) =>
            new TextBlock { Text = p is null ? "" : PromptCatalog.LocalisedName(p) });

        Content = BuildLayout();
        ReloadList();
    }

    private Control BuildLayout()
    {
        _list.SelectionChanged += (_, _) => LoadSelected();
        _list.Height = 320;

        // Assign outside the collection initializer: an assignment expression is not a valid
        // element in a collection initializer.
        _duplicateButton = UiKit.Button("Duplikuj", DuplicatePrompt);
        _deleteButton = UiKit.Button("Usuń", DeletePrompt, danger: true);

        var listButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                UiKit.Button("+ Nowy", NewPrompt),
                _duplicateButton,
                _deleteButton
            }
        };

        var left = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                UiKit.H1("Zestawy promptów"),
                UiKit.Dim(T.Format("Plik: {0}", PromptCatalog.FilePath)),
                _list,
                listButtons
            }
        };

        _id.TextChanged += (_, _) => { if (!_loading && _current is not null) { _current.Id = _id.Text ?? ""; RefreshCurrentLabel(); } };
        _name.TextChanged += (_, _) => { if (!_loading && _current is not null) { _current.Name = _name.Text ?? ""; RefreshCurrentLabel(); } };
        _role.TextChanged += (_, _) => { if (!_loading && _current is not null) { _current.Role = _role.Text ?? ""; UpdatePreview(); } };
        _rules.TextChanged += (_, _) => { if (!_loading && _current is not null) { _current.Rules = _rules.Text ?? ""; UpdatePreview(); } };
        _proof.TextChanged += (_, _) => { if (!_loading && _current is not null) _current.ProofreadHint = _proof.Text ?? ""; };
        _modeBox.SelectionChanged += (_, _) =>
        {
            if (_loading || _current is null) return;
            _current.Mode = _modeBox.SelectedItem as string ?? "both";
            RefreshCurrentLabel();
        };

        var fields = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,*,Auto"),
                    Children =
                    {
                        UiKit.Field("Identyfikator (id)", _id),
                        WithColumn(UiKit.Field("Nazwa na liście", _name), 1),
                        WithColumn(UiKit.Field("Tryb", _modeBox), 2)
                    }
                },
                UiKit.Field("Rola — pierwsze zdanie promptu", _role),
                UiKit.Field("Zasady — jedna na linię", _rules,
                    "Format odpowiedzi (KLUCZ,TEKST albo §N§) dokleja program i nie da się go tu zepsuć."),
                UiKit.Field("Wskazówka do korekty (tylko książki, tryb „korekta gramatyki”)", _proof),
                _readonlyNote
            }
        };

        var previewPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6,
            Children =
            {
                UiKit.H2("Podgląd promptu"),
                UiKit.Dim("Dokładnie to, co dostanie model (bez glosariusza, który dokleja się przy tłumaczeniu)."),
                new Border
                {
                    Background = Palette.SurfaceAltBrush,
                    BorderBrush = Palette.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10),
                    Child = new ScrollViewer
                    {
                        Content = _preview,
                        Height = 190,
                        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
                    }
                }
            }
        };

        var right = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10,
            Children = { UiKit.H1("Edycja promptu"), fields, previewPanel }
        };

        // The form scrolls inside its card: without this a long prompt pushes the footer
        // buttons (Zapisz) past the bottom edge of the window.
        var rightCard = UiKit.Card(new ScrollViewer
        {
            Content = right,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 10, 0)
        });

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(14)
        };
        body.Children.Add(UiKit.Card(left));
        Grid.SetColumn(rightCard, 1);
        rightCard.Margin = new Thickness(10, 0, 0, 0);
        body.Children.Add(rightCard);

        var save = UiKit.Button("Zapisz prompts.csv", Save, accent: true);
        var close = UiKit.Button("Zamknij", Close);

        var footer = new Border
        {
            Background = Palette.SurfaceBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Children = { close, save }
            }
        };

        DockPanel.SetDock(footer, Dock.Bottom);
        var root = new DockPanel();
        root.Children.Add(footer);
        root.Children.Add(body);
        return root;
    }

    private static Control WithColumn(Control c, int column)
    {
        c.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(c, column);
        return c;
    }

    // ---------------------------------------------------------------- list & form

    private void ReloadList()
    {
        var selectedId = _current?.Id;
        _list.ItemsSource = null;
        _list.ItemsSource = _prompts;

        _current = _prompts.FirstOrDefault(p => p.Id == selectedId) ?? _prompts.FirstOrDefault();
        _list.SelectedItem = _current;
        LoadSelected();
    }

    private void LoadSelected()
    {
        if (_list.SelectedItem is not PromptProfile p) return;

        _current = p;
        _loading = true;

        var editable = !p.IsBuiltIn;

        _id.Text = p.Id;
        _id.IsEnabled = editable;       // the id anchors settings and reload
        _name.Text = PromptCatalog.LocalisedName(p);

        // Built-in prompts are reference material: viewable and duplicable, not editable.
        // Duplicating creates a user prompt that CAN be changed.
        _name.IsReadOnly = !editable;
        _role.IsReadOnly = !editable;
        _rules.IsReadOnly = !editable;
        _proof.IsReadOnly = !editable;
        _modeBox.IsEnabled = editable;
        _deleteButton.IsEnabled = editable;
        _duplicateButton.IsEnabled = true;

        UiKit.SetStatus(_readonlyNote, editable
            ? ""
            : "Prompt domyślny — tylko do odczytu. Użyj „Duplikuj”, aby zrobić własną, edytowalną kopię.");
        // ItemsSource, not Items: reading Items here returned an empty collection and the
        // mode always landed on "both", silently changing the profile on the next save.
        var modes = (_modeBox.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string> { "both" };
        _modeBox.SelectedItem = modes.FirstOrDefault(m => m.Equals(p.Mode, StringComparison.OrdinalIgnoreCase))
                                ?? modes[0];
        _role.Text = PromptCatalog.LocalisedRole(p);
        _rules.Text = PromptCatalog.LocalisedRules(p);
        _proof.Text = p.ProofreadHint;

        _loading = false;
        UpdatePreview();
    }

    private void RefreshCurrentLabel()
    {
        // The list shows Name; a plain object list needs a nudge to repaint after an edit.
        var index = _list.SelectedIndex;
        _list.ItemsSource = null;
        _list.ItemsSource = _prompts;
        _list.SelectedIndex = index;
    }

    private void NewPrompt()
    {
        var p = new PromptProfile
        {
            Id = "nowy-" + (_prompts.Count + 1),
            Name = "Nowy prompt",
            Mode = _mode,
            Role = "",
            Rules = ""
        };
        _prompts.Add(p);
        _current = p;
        ReloadList();
    }

    private void DuplicatePrompt()
    {
        if (_current is null) return;

        // The copy is a USER prompt from the start: it must be editable, otherwise duplication
        // of a built-in would produce another locked prompt and the user could never change it.
        var copy = new PromptProfile
        {
            Id = _current.Id + "-kopia-" + DateTime.Now.ToString("HHmmss"),
            Name = _current.Name + " (kopia)",
            Mode = _current.Mode,
            Role = _current.Role,
            Rules = _current.Rules,
            ProofreadHint = _current.ProofreadHint,
            IsBuiltIn = false
        };

        var at = _prompts.IndexOf(_current);
        _prompts.Insert(at + 1, copy);
        _current = copy;
        ReloadList();
    }

    private void DeletePrompt()
    {
        if (_current is null) return;

        // Built-in prompts are the good ones — they cannot be deleted, only reloaded.
        if (_current.IsBuiltIn)
        {
            Logger.Warn($"Prompt „{_current.Name}” jest domyślny i nie można go usunąć. " +
                        "Możesz go edytować albo przywrócić przez „Przeładuj domyślne prompty”.");
            return;
        }

        if (_prompts.Count <= 1)
        {
            Logger.Warn("Nie można usunąć ostatniego promptu.");
            return;
        }

        // Remove by identity, and only after the guards above. Removing an item that is not
        // in the list (stale _current) used to corrupt the selection and crash the window.
        var index = _prompts.IndexOf(_current);
        if (index < 0)
        {
            Logger.Warn("Nie można usunąć: prompt nie znajduje się na liście.");
            ReloadList();
            return;
        }

        _prompts.RemoveAt(index);
        _current = _prompts.ElementAtOrDefault(Math.Min(index, Math.Max(0, _prompts.Count - 1)));
        ReloadList();
    }

    private void UpdatePreview()
    {
        if (_current is null) return;

        // The preview mirrors what the translators actually build: role, rules, then the
        // format contract. The glossary is appended later and is not shown here.
        var sb = new StringBuilder();
        if (_current.Role.Trim().Length > 0) sb.AppendLine(_current.Role.Trim());
        sb.AppendLine();

        foreach (var line in _current.Rules.Replace("\r\n", "\n").Split('\n'))
            if (line.Trim().Length > 0)
                sb.AppendLine(line.Trim().StartsWith('•') ? line.Trim() : "• " + line.Trim());

        sb.AppendLine();
        sb.AppendLine(_mode == "book"
            ? "FORMAT: każdy akapit zaczyna się od znacznika §N§; zwróć tyle samo akapitów w tej samej kolejności; znaczniki ⟦n⟧ zachowaj."
            : "FORMAT: linie KLUCZ,TEKST; klucz niezmienny; zwróć tyle samo linii w tej samej kolejności; pusta linia jako KLUCZ,");

        _preview.Text = sb.ToString();
    }

    private void Save()
    {
        try
        {
            // An id is required to select a prompt later; autofill instead of refusing.
            var n = 0;
            foreach (var p in _prompts)
            {
                n++;
                if (string.IsNullOrWhiteSpace(p.Id)) p.Id = "prompt-" + n;
                if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
            }

            PromptCatalog.Save(_prompts);
            _prompts.Clear();
            _prompts.AddRange(PromptCatalog.Load());
            _current = _prompts.FirstOrDefault();
            ReloadList();

            Logger.Success(T.Format("Prompty zapisane: {0}", _prompts.Count));
        }
        catch (Exception ex)
        {
            Logger.Error("Nie można zapisać promptów", ex);
        }
    }
}
