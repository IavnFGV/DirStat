using System.Windows;
using System.Windows.Media;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>The colours of the map in one theme. Brushes and pens are made once.</summary>
internal sealed class MapColors
{
    private readonly Color[] kinds;
    private readonly Dictionary<Color, Brush> brushes = [];
    private readonly Dictionary<(Color, double), Pen> pens = [];
    private readonly Color inkDark = Named("InkDark"), inkLight = Named("InkLight");

    internal Color Seed { get; }
    internal Color Sun { get; }
    internal Color Came { get; }
    internal Color GoneInk { get; }
    internal Color Gone { get; }
    internal Color Ink { get; } = SceneLayer.ColorFor("Ink");
    internal Color Muted { get; } = SceneLayer.ColorFor("Muted");
    internal Color Surface { get; } = SceneLayer.ColorFor("Surface");
    internal Color First { get; } = SceneLayer.ColorFor("SignFirst");
    internal Color Second { get; } = SceneLayer.ColorFor("SignSecond");

    internal MapColors(bool dark)
    {
        var theme = dark ? "Dark." : "Light.";
        kinds = [.. Enum.GetNames<FileKind>().Select(kind => Named(theme + kind))];
        (Seed, Sun) = (Named(theme + "Seed"), Named(theme + "Sun"));
        (Came, GoneInk, Gone) = (Named(theme + "Came"), Named(theme + "GoneInk"), Named(theme + "Gone"));
    }

    internal static Color Named(string name) => (Color)Application.Current.FindResource("Map." + name);

    internal static Color Mix(Color a, Color b, double share)
    {
        share = Math.Clamp(share, 0, 1);
        byte Part(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromArgb(Part(a.A, b.A), Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B));
    }

    internal Color Of(FileKind kind) => kinds[(int)kind];

    /// <summary>Neighbouring files differ in shade: the hue still says the kind.</summary>
    internal Color Of(MapLeaf leaf)
    {
        var kind = FileKinds.Of(leaf.Node);
        return kind == FileKind.Unseen ? Of(kind) : Of(kind, leaf.Turn % 3);
    }

    internal Color Of(FileKind kind, int shade)
    {
        var colour = Of(kind);
        return shade switch
        {
            1 => Mix(colour, System.Windows.Media.Colors.White, .3),
            2 => Mix(colour, System.Windows.Media.Colors.Black, .2),
            _ => colour,
        };
    }

    /// <summary>Words on a block: the light ones only where they can be read.</summary>
    internal Color InkOn(Color block)
    {
        static double Part(byte value)
        {
            var v = value / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        var light = .2126 * Part(block.R) + .7152 * Part(block.G) + .0722 * Part(block.B);
        return 1.05 / (light + .05) >= 4.5 ? inkLight : inkDark;
    }

    internal Brush Brush(Color colour)
    {
        if (brushes.TryGetValue(colour, out var known)) return known;
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brushes[colour] = brush;
    }

    internal Pen Pen(Color colour, double width)
    {
        width = Math.Round(width * 4) / 4;
        if (pens.TryGetValue((colour, width), out var known)) return known;
        var pen = new Pen(Brush(colour), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pens[(colour, width)] = pen;
    }
}
