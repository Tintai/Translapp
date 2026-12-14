using Avalonia.Threading;
using Translapp.Core;

namespace Translapp;

/// <summary>
/// One shared "a job is running" flag for the whole window.
///
/// Destructive actions (clearing a path, wiping the glossary, closing the program) must be
/// unavailable while a translation is in flight: clearing the output folder mid-run would
/// delete the resume file the job is writing to, and closing the window would kill the
/// process with half a batch unsaved.
///
/// Views subscribe with <see cref="Changed"/> and disable their own buttons; nothing polls.
/// The flag is reference counted, because the game tab can run several files at once and the
/// book tab its own job — the window is busy as long as ANY of them is running.
/// </summary>
public static class BusyState
{
    private static int _count;
    private static string _description = "";

    /// <summary>Raised on the UI thread whenever the busy state changes.</summary>
    public static event Action? Changed;

    public static bool IsBusy => Volatile.Read(ref _count) > 0;

    /// <summary>What is running, for the confirmation dialog and the tray tooltip.</summary>
    public static string Description => _description;

    /// <summary>
    /// Marks a job as started. Returns a token that MUST be disposed when the job ends —
    /// use it in a using block so an exception cannot leave the window permanently busy.
    /// </summary>
    public static IDisposable Enter(string description)
    {
        Interlocked.Increment(ref _count);
        _description = description;
        Notify();
        return new Scope(description);
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public Scope(string description)
        {
            // The description is kept for the dialog; the scope itself only needs to
            // release the counter exactly once.
            _ = description;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var left = Interlocked.Decrement(ref _count);
            if (left <= 0)
            {
                Interlocked.Exchange(ref _count, 0);
                _description = "";
            }

            Notify();
        }
    }

    private static void Notify()
    {
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke();
        else Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    /// <summary>Clears the flag unconditionally — used when a window is torn down.</summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref _count, 0);
        _description = "";
        Notify();
    }
}
