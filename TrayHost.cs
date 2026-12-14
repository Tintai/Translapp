using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Minimise-to-tray behaviour for the main window.
///
/// The tray icon lives in the shell notification area (Windows) / the desktop tray (Linux)
/// and carries the basic menu: show the window, cancel a running job, quit. Two ways in:
///   • the minimise button, when <see cref="Settings.MinimizeToTray"/> is on,
///   • the "Do traya" item in the window's own menu.
///
/// The icon object must stay alive for as long as the window: a collected TrayIcon removes
/// itself from the tray without any error, which looks like "the icon disappeared".
/// </summary>
public sealed class TrayHost : IDisposable
{
    private readonly Window _window;
    private readonly TrayIcon _icon;
    private readonly Action? _onCancel;
    private NativeMenuItem? _cancelItem;
    private bool _disposed;

    public TrayHost(Window window, Action? onCancel)
    {
        _window = window;
        _onCancel = onCancel;

        using var stream = AssetLoader.Open(new Uri("avares://Translapp/Assets/appicon.ico"));
        _icon = new TrayIcon
        {
            Icon = new WindowIcon(stream),
            ToolTipText = AppInfo.Name,
            IsVisible = false
        };

        _icon.Clicked += (_, _) => Restore();

        var menu = new NativeMenu();

        var show = new NativeMenuItem("Pokaż okno");
        show.Click += (_, _) => Restore();

        _cancelItem = new NativeMenuItem("Przerwij tłumaczenie") { IsEnabled = false };
        _cancelItem.Click += (_, _) =>
        {
            _onCancel?.Invoke();
            UpdateTooltip();
        };

        var quit = new NativeMenuItem("Zakończ program");
        quit.Click += (_, _) => Quit();

        menu.Items.Add(show);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_cancelItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);

        _icon.Menu = menu;

        BusyState.Changed += UpdateTooltip;
        UpdateTooltip();
    }

    /// <summary>Hides the window and shows the tray icon.</summary>
    public void HideToTray()
    {
        _icon.IsVisible = true;
        _window.Hide();
        UpdateTooltip();
    }

    /// <summary>Brings the window back and hides the icon again.</summary>
    public void Restore()
    {
        _icon.IsVisible = false;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public bool IsInTray => _icon.IsVisible;

    private void UpdateTooltip()
    {
        if (_cancelItem is not null)
            _cancelItem.IsEnabled = BusyState.IsBusy && _onCancel is not null;

        var text = BusyState.IsBusy
            ? $"{AppInfo.Name} — tłumaczenie w toku ({BusyState.Description})"
            : AppInfo.Name;
        try { _icon.ToolTipText = text; } catch { /* tooltip text is cosmetic */ }
    }

    private void Quit()
    {
        SettingsAutoSave.Flush();

        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            _window.Close();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        BusyState.Changed -= UpdateTooltip;
        _icon.IsVisible = false;
        _icon.Dispose();
    }
}
