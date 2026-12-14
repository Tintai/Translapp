using Avalonia.Threading;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// Debounced settings writer.
///
/// The UI reports every change (a checkbox, a text box, the selected tab) and the writer
/// coalesces them into one save 400 ms later. Two reasons: a settings write on every
/// keystroke would hammer the disk, and a save only on exit loses everything when the
/// process is killed or the machine is shut down hard.
/// </summary>
public static class SettingsAutoSave
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(400);
    private static DispatcherTimer? _timer;
    private static bool _pending;

    public static void Touch()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Schedule();
            return;
        }
        Dispatcher.UIThread.Post(Schedule);
    }

    private static void Schedule()
    {
        _pending = true;

        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = Delay };
            _timer.Tick += (_, _) =>
            {
                _timer!.Stop();
                if (!_pending) return;
                _pending = false;
                Flush();
            };
        }

        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Writes immediately — used when the window closes.</summary>
    public static void Flush()
    {
        try
        {
            Settings.Current.Save();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Nie można zapisać ustawień: {ex.Message}");
        }
    }
}
