using Avalonia.Media;

namespace Translapp;

/// <summary>
/// Single source of colours for the whole UI. Every brush is created once so the
/// visual tree does not allocate a new one per binding, and the palette stays coherent
/// across the tabs.
/// </summary>
public static class Palette
{
    public static readonly Color Bg = Color.Parse("#171A21");
    public static readonly Color Surface = Color.Parse("#1E2229");
    public static readonly Color SurfaceAlt = Color.Parse("#262B34");
    public static readonly Color Border = Color.Parse("#333A45");
    public static readonly Color Accent = Color.Parse("#4C8DFF");
    public static readonly Color AccentSoft = Color.Parse("#2A4A7F");
    public static readonly Color Text = Color.Parse("#E6EAF0");
    public static readonly Color TextDim = Color.Parse("#9AA4B2");
    public static readonly Color Ok = Color.Parse("#4CC38A");
    public static readonly Color Warn = Color.Parse("#E5B454");
    public static readonly Color Error = Color.Parse("#E5645C");

    public static readonly IBrush BgBrush = new SolidColorBrush(Bg);
    public static readonly IBrush SurfaceBrush = new SolidColorBrush(Surface);
    public static readonly IBrush SurfaceAltBrush = new SolidColorBrush(SurfaceAlt);
    public static readonly IBrush BorderBrush = new SolidColorBrush(Border);
    public static readonly IBrush AccentBrush = new SolidColorBrush(Accent);
    public static readonly IBrush AccentSoftBrush = new SolidColorBrush(AccentSoft);
    public static readonly IBrush TextBrush = new SolidColorBrush(Text);
    public static readonly IBrush TextDimBrush = new SolidColorBrush(TextDim);
    public static readonly IBrush OkBrush = new SolidColorBrush(Ok);
    public static readonly IBrush WarnBrush = new SolidColorBrush(Warn);
    public static readonly IBrush ErrorBrush = new SolidColorBrush(Error);
}
