using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Translapp.Core;
using Translapp.Views;

namespace Translapp;

/// <summary>
/// Shell window: header with the app name, a tab strip and one shared log panel.
/// The tabs are self-contained views — none of them owns the shell.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly GameView _gameView;
    private readonly BookView _bookView;
    private readonly GlossaryView _glossaryView;
    private readonly SettingsView _settingsView;
    private readonly LogPanel _log;
    private readonly TextBlock _statusText;
    private TrayHost? _tray;
    private bool _reallyClosing;

    public MainWindow()
    {
        Title = $"{AppInfo.Name} {AppInfo.Version}";
        Width = 1180;
        Height = 820;
        MinWidth = 940;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.BgBrush;

        _statusText = new TextBlock
        {
            Text = T.S("Gotowy."),
            FontSize = 12,
            Foreground = Palette.TextDimBrush,
            VerticalAlignment = VerticalAlignment.Center
        };

        _gameView = new GameView(SetStatus);
        _bookView = new BookView(SetStatus);
        _glossaryView = new GlossaryView(SetStatus);
        _settingsView = new SettingsView(SetStatus);
        _log = new LogPanel();

        var tabGame = new TabItem { Content = _gameView };
        var tabBook = new TabItem { Content = _bookView };
        var tabGloss = new TabItem { Content = _glossaryView };
        var tabSettings = new TabItem { Content = _settingsView };

        var tabs = new TabControl { Items = { tabGame, tabBook, tabGloss, tabSettings } };

        void ApplyTexts()
        {
            tabGame.Header = T.S("Tłumaczenie gry / moda");
            tabBook.Header = T.S("Tłumaczenie książki (EPUB)");
            tabGloss.Header = T.S("Słownik i reguły");
            tabSettings.Header = T.S("Ustawienia");
            Title = AppInfo.Name + " " + AppInfo.Version;
        }

        ApplyTexts();
        // Post z priorytetem Background: przebudowa nie blokuje natychmiastowego odswiezenia
        // okna, wiec zmiana jezyka nie zacina UI. Wyjatek nie moze ubic programu.
        T.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Translapp.Core.CrashLog.Guard("MainWindow.cs.ApplyTexts", ApplyTexts),
            Avalonia.Threading.DispatcherPriority.Background);

        var logToggle = new CheckBox
        {
            Content = T.S("Log"),
            IsChecked = Settings.Current.LogVisible,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        logToggle.IsCheckedChanged += (_, _) =>
        {
            _log.IsVisible = logToggle.IsChecked == true;
            Settings.Current.LogVisible = logToggle.IsChecked == true;
            SettingsAutoSave.Touch();
        };
        _log.IsVisible = Settings.Current.LogVisible;

        var menuButton = new Button
        {
            Content = "☰",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Padding = new Thickness(10, 2),
            MinHeight = 26,
            FontSize = 14
        };
        L10n.Tip(menuButton, "Menu programu");

        var headerLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = "Translapp",
                    FontSize = 16,
                    FontWeight = FontWeight.Bold,
                    Foreground = Palette.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = T.S("gry, mody, książki EPUB"),
                    FontSize = 12,
                    Foreground = Palette.TextDimBrush,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };

        DockPanel.SetDock(logToggle, Dock.Right);
        var menu = new MenuFlyout();
        AddMenuItem(menu, "Pokaż log / ukryj log", () =>
        {
            logToggle.IsChecked = logToggle.IsChecked != true;
        });
        AddMenuItem(menu, "Schowaj do traya", () => _tray?.HideToTray());
        AddMenuItem(menu, "Przerwij tłumaczenie", CancelRunningJobs);
        AddMenuItem(menu, "Otwórz folder danych", OpenDataFolder);
        menu.Items.Add(new MenuItem { Header = "─────────────", IsEnabled = false });
        AddMenuItem(menu, "Zakończ program", () =>
        {
            _reallyClosing = false;
            Close();
        });

        menuButton.Flyout = menu;

        var headerContent = new DockPanel { Children = { logToggle, headerLeft, menuButton } };

        var header = new Border
        {
            Background = Palette.SurfaceBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10),
            Child = headerContent
        };

        var footer = new Border
        {
            Background = Palette.SurfaceBrush,
            BorderBrush = Palette.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 6),
            Child = _statusText
        };

        // Tabs take the remaining height; the log sits under them and can be hidden.
        var main = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        main.Children.Add(tabs);
        Grid.SetRow(_log, 1);
        main.Children.Add(_log);

        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);

        var root = new DockPanel();
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(main);
        Content = root;

        // SelectedIndex must be applied AFTER the items exist: assigning it in the object
        // initializer is reset when the Items collection is populated, which silently
        // dropped the restored tab.
        tabs.SelectedIndex = Math.Clamp(Settings.Current.SelectedTab, 0, tabs.ItemCount - 1);

        tabs.SelectionChanged += (_, _) =>
        {
            if (tabs.SelectedIndex < 0) return;
            Settings.Current.SelectedTab = tabs.SelectedIndex;
            SettingsAutoSave.Touch();
        };

        // Tray: the window can be parked in the notification area and restored from there.
        _tray = new TrayHost(this, CancelRunningJobs);

        // Minimising sends the window to the tray when the option is on (default).
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            if (WindowState != WindowState.Minimized) return;
            if (!Settings.Current.MinimizeToTray) return;
            _tray?.HideToTray();
        };

        // Closing while a translation runs asks first: the process would die with half a
        // batch unsaved, and the resume file would point at work that never reached disk.
        Closing += async (_, e) =>
        {
            if (_reallyClosing) return;

            if (BusyState.IsBusy)
            {
                e.Cancel = true;
                var busyDescription = BusyState.Description;

                var confirmed = await ConfirmWindow.AskAsync(this,
                    "Tłumaczenie w toku",
                    $"Trwa tłumaczenie ({busyDescription}).\n\n" +
                    "Zamknięcie programu przerwie pracę. Postęp jest zapisywany po każdej partii, " +
                    "więc po ponownym uruchomieniu możesz wznowić od miejsca przerwania — " +
                    "ale ostatnia, nieukończona partia zostanie przetłumaczona ponownie.\n\n" +
                    "Zamknąć program?",
                    confirmLabel: "Przerwij i zamknij", danger: true,
                    cancelLabel: "Zostaw otwarte");

                if (!confirmed) return;

                CancelRunningJobs();
                SettingsAutoSave.Flush();
                _reallyClosing = true;
                Close();
                return;
            }

            // Idle close: optionally park in the tray instead of exiting.
            if (Settings.Current.CloseToTray && _tray is not null)
            {
                e.Cancel = true;
                _tray.HideToTray();
                SetStatus("Program działa w traju. Kliknij ikonę, aby wrócić.");
                return;
            }

            SettingsAutoSave.Flush();
            _reallyClosing = true;
        };

        Closed += (_, _) =>
        {
            SettingsAutoSave.Flush();
            _tray?.Dispose();
            _tray = null;
            BusyState.Reset();
        };

        Logger.Entry += entry =>
        {
            if (entry.Level == LogLevel.Error) SetStatus(entry.Message, true);
        };
    }

    /// <summary>
    /// Asks every view to stop its job. Used by the tray menu and by the close confirmation:
    /// one entry point, so "cancel" means the same thing wherever it is invoked.
    /// </summary>
    private void CancelRunningJobs()
    {
        _gameView.CancelJob();
        _bookView.CancelJob();
    }

    private static void AddMenuItem(MenuFlyout menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void OpenDataFolder()
    {
        try
        {
            AppInfo.EnsureDirs();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppInfo.DataDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            SetStatus("Nie można otworzyć folderu: " + ex.Message, true);
        }
    }

    private void SetStatus(string text, bool error = false, bool ok = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetStatus(text, error, ok));
            return;
        }
        UiKit.SetStatus(_statusText, text, error, ok);
    }
}
