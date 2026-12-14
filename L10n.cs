using System;
using System.Collections.Generic;
using System.Linq;

namespace Translapp;

/// <summary>
/// Rejestr tekstów interfejsu — pozwala zmienić język BEZ przebudowy układu.
///
/// Dlaczego nie przebudowa: kontrolki (TextBox, ListBox, przyciski) są polami widoku.
/// Ponowne wywołanie BuildLayout tworzy nowe panele, ale dodaje do nich TE SAME instancje,
/// co kończy się wyjątkiem „The Control already has a parent”. Przebudowa jest więc
/// strukturalnie niemożliwa dopóki pola są współdzielone.
///
/// Rozwiązanie: przy tworzeniu każda etykieta, przycisk i checkbox zapisuje siebie wraz
/// z polskim kluczem. Zmiana języka przechodzi po rejestrze i podmienia tylko teksty —
/// żadnego reparentowania, żadnego zamrożenia UI.
/// </summary>
public static class L10n
{
    private enum Kind { Text, Content, Watermark, Tooltip }

    private sealed class Entry
    {
        public WeakReference<object> Target { get; init; } = null!;
        public string Key { get; init; } = "";
        public Kind Kind { get; init; }
    }

    private static readonly List<Entry> Entries = new();
    private static readonly object Gate = new();

    /// <summary>Rejestruje `TextBlock.Text`, `Button.Content` itd. z kluczem do tłumaczenia.</summary>
    public static T Text<T>(T target, string key) where T : Avalonia.Controls.Control
    {
        Add(target, key, Kind.Text);
        return target;
    }

    public static T Content<T>(T target, string key) where T : Avalonia.Controls.Control
    {
        Add(target, key, Kind.Content);
        return target;
    }

    public static T Watermark<T>(T target, string key) where T : Avalonia.Controls.TextBox
    {
        Add(target, key, Kind.Watermark);
        return target;
    }

    public static T Tip<T>(T target, string key) where T : Avalonia.Controls.Control
    {
        Add(target, key, Kind.Tooltip);
        return target;
    }

    private static void Add(object target, string key, Kind kind)
    {
        if (string.IsNullOrEmpty(key)) return;
        lock (Gate)
        {
            // Usuń martwe wpisy przy okazji — okna są otwierane i zamykane wielokrotnie.
            Entries.RemoveAll(e => !e.Target.TryGetTarget(out _));
            Entries.Add(new Entry { Target = new WeakReference<object>(target), Key = key, Kind = kind });
        }
    }

    /// <summary>
    /// Podmienia wszystkie zarejestrowane teksty na aktualny język. Tanie: brak tworzenia
    /// kontrolek, więc można wołać przy każdej zmianie języka bez zamrażania okna.
    /// </summary>
    public static void Refresh()
    {
        List<Entry> snapshot;
        lock (Gate) snapshot = Entries.ToList();

        foreach (var e in snapshot)
        {
            if (!e.Target.TryGetTarget(out var obj)) continue;
            var value = T.S(e.Key);

            try
            {
                switch (e.Kind)
                {
                    case Kind.Text when obj is Avalonia.Controls.TextBlock tb:
                        tb.Text = value;
                        break;
                    case Kind.Content when obj is Avalonia.Controls.ContentControl cc:
                        cc.Content = value;
                        break;
                    case Kind.Watermark when obj is Avalonia.Controls.TextBox box:
                        box.Watermark = value;
                        break;
                    case Kind.Tooltip when obj is Avalonia.Controls.Control c:
                        Avalonia.Controls.ToolTip.SetTip(c, value);
                        break;
                }
            }
            catch
            {
                // Kontrolka mogła już zostać usunięta z drzewa — pomijamy.
            }
        }
    }

    /// <summary>Zapomina rejestr (przy zamykaniu okna, żeby nie trzymać martwych referencji).</summary>
    public static void Clear()
    {
        lock (Gate) Entries.Clear();
    }
}
