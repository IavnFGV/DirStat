using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>A folder that has changed lately, and the two lines about it. Fresh goes from 1 to 0 with time.</summary>
internal sealed record ChangeMark(DiskTreeNode Folder, bool Came, string Much, string When, double Fresh);

/// <summary>
/// The map of a disk: one file is one block, its area is its weight and its colour is its kind. While the disk is being read, the field is here.
/// Every layer is a picture of its own, and frames are asked for only while something moves.
/// </summary>
internal sealed class MapView : FrameworkElement
{
    private enum Scene { Nothing, Map, Reading, Closing }

    private const double Least = 60, FrameTime = 1 / 32d, Edge = 6;
    private readonly VisualCollection layers;
    private readonly DrawingVisual before = new(), blocks = new(), names = new(), marks = new(), frame = new();
    private MapColors colours;
    private MapLayout? map;
    private Field? field;
    private Scene scene;
    private DiskTreeNode? node, hovered, marked;
    private IReadOnlyList<string>? order;
    private IReadOnlyList<DiskTreeNode> finished = [];
    private IReadOnlyList<long> kinds = [];
    private long used;
    private double share, shown, began, last, changed = double.NegativeInfinity;
    private (Box Whole, Box Part, bool Deeper)? zoom;
    private bool running, again;
    private double drawn = -1;
    private int planted, up;
    private MapLayout? known;
    private IReadOnlyList<ChangeMark> news = [];

    internal MapView()
    {
        layers = new(this) { before, blocks, names, marks, frame };
        colours = new(Theme.Current?.Dark == true);
        ClipToBounds = true;
        SizeChanged += (_, _) => Again();
        IsVisibleChanged += (_, _) => Want();
        Unloaded += (_, _) => Run(false);
    }

    /// <summary>The block under the mouse, null when there is none.</summary>
    internal event Action<DiskTreeNode?>? Hovered;
    /// <summary>The user wants to look inside.</summary>
    internal event Action<DiskTreeNode>? Asked;
    /// <summary>A click on what has nothing inside: the user has chosen it.</summary>
    internal event Action<DiskTreeNode>? Picked;
    /// <summary>The right button on a block: the user wants to do something with it.</summary>
    internal event Action<DiskTreeNode>? Called;
    /// <summary>The user wants to go up.</summary>
    internal event Action? Left;
    /// <summary>The petals have closed up, or there was nothing to wait for: the map can be used.</summary>
    internal event Action? Settled;

    /// <summary>A file that is a whole disk itself has seeds on it.</summary>
    internal Func<DiskTreeNode, bool> IsDisk { get; set; } = _ => false;

    internal bool Reading => scene is Scene.Reading;
    /// <summary>The flowers are turning into the map.</summary>
    internal bool Closing => scene is Scene.Closing;
    internal long Frames { get; private set; }
    /// <summary>Flowers on the field now.</summary>
    internal int Flowers => this.field?.Up ?? 0;

    protected override int VisualChildrenCount => layers.Count;
    protected override Visual GetVisualChild(int index) => layers[index];
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private Box Bounds => new(Edge, Edge, Math.Max(1, ActualWidth - 2 * Edge), Math.Max(1, ActualHeight - 2 * Edge));
    private double LeastArea => Math.Max(Least, Bounds.Area / 15_000);
    private static double Seconds(string name) => Timings.Get(name).Seconds;

    /// <summary>Another theme.</summary>
    internal void Paint()
    {
        colours = new(Theme.Current?.Dark == true);
        Again();
    }

    /// <summary>A size, a theme or a language has changed: everything is drawn where it stands, without motion.</summary>
    internal void Again()
    {
        if (ActualWidth < 1) return;
        zoom = null;
        if (scene == Scene.Closing) Settle();
        if (scene == Scene.Map && node != null) { map = MapLayout.Of(node, Bounds, LeastArea, order); DrawMap(); }
        else if (scene == Scene.Reading)
        {
            DropField();
            StartField();
            Step(true);
        }
        Calm();
        Frame();
    }

    internal void Clear()
    {
        DropField();
        (scene, node, map, zoom) = (Scene.Nothing, null, null, null);
        foreach (var layer in new[] { before, blocks, names, marks, frame }) using (layer.RenderOpen()) { }
        Point(null);
        Want();
    }

    /// <summary>Shows a disk or a folder. A folder opens out of its place, and goes back into it.</summary>
    internal void Show(DiskTreeNode next, IReadOnlyList<string>? order = null)
    {
        var (was, old) = (scene == Scene.Map ? node : null, map);
        DropField();
        (scene, node, this.order, zoom, finished, kinds) = (Scene.Map, next, order, null, [], []);
        Point(null);
        if (ActualWidth < 1) return;
        map = MapLayout.Of(next, Bounds, LeastArea, order);
        if (was != null && was != next && old != null && Animations.Allowed)
        {
            var deeper = Inside(next, was);
            var part = deeper ? old.BoxOf(next) : Inside(was, next) ? map.BoxOf(was) : null;
            Swap();
            zoom = (Bounds, part ?? Bounds, deeper || part == null);
        }
        else using (before.RenderOpen()) { }
        changed = Animations.Now;
        DrawMap();
        Calm();
        Move(Animations.Now);
        Want();
        Settled?.Invoke();
    }

    /// <summary>The same folder has other files in it: the blocks are drawn anew where they stand now, without motion.</summary>
    internal void Refresh(DiskTreeNode next, IReadOnlyList<string>? order)
    {
        if (scene != Scene.Map || ActualWidth < 1) return;
        (node, this.order, zoom) = (next, order, null);
        map = MapLayout.Of(next, Bounds, LeastArea, order);
        DrawMap();
        Calm();
        // Another block may lie under the mouse now.
        if (IsMouseOver) { hovered = Under(Mouse.GetPosition(this)); Hovered?.Invoke(hovered); }
        Frame();
    }

    private static bool Inside(DiskTreeNode node, DiskTreeNode folder)
    {
        for (var one = node; one != null; one = one.Parent) if (one == folder) return true;
        return false;
    }

    // The picture that was here goes to the layer below.
    private void Swap()
    {
        using var canvas = before.RenderOpen();
        if (blocks.Drawing is { } drawing) canvas.DrawDrawing(drawing);
    }

    /// <summary>A disk begins to be read, or it is opened while it is being read.</summary>
    internal void Watch()
    {
        DropField();
        (scene, node, order, finished, kinds, share, shown, zoom) = (Scene.Reading, null, null, [], [], 0, 0, null);
        Point(null);
        if (map != null && Animations.Allowed) Swap();
        else using (before.RenderOpen()) { }
        map = null;
        foreach (var layer in new[] { blocks, names, marks }) using (layer.RenderOpen()) { }
        began = Animations.Now;
        StartField();
        Step(true);
        Want();
    }

    /// <summary>How far the disk has got.</summary>
    internal void Tell(double share, long used, IReadOnlyList<DiskTreeNode> finished, IReadOnlyList<long> kinds)
    {
        if (scene != Scene.Reading) return;
        this.kinds = kinds;
        (this.share, this.used, this.finished) = (Math.Max(this.share, share), used, finished);
        if (!Animations.Allowed) Step(true);
        Want();
    }

    /// <summary>The disk has been read. With animation the petals close up into the blocks, a click ends that at once.</summary>
    internal void Finish(DiskTreeNode tree, IReadOnlyList<string>? order)
    {
        if (scene != Scene.Reading || field == null || ActualWidth < 1 || !Animations.Allowed || !IsVisible)
        {
            Show(tree, order);
            return;
        }
        (scene, node, this.order, share, drawn) = (Scene.Closing, tree, order, 1, -1);
        map = MapLayout.Of(tree, Bounds, LeastArea, order);
        // They are drawn once and beforehand, though nobody sees them yet: then nothing heavy is left for the time of the motion.
        blocks.CacheMode = names.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).PixelsPerDip);
        (blocks.Opacity, names.Opacity, blocks.Transform, before.Opacity) = (.004, .004, null, 0);
        DrawMap();
        field.Tell(kinds);
        field.Finish(MapLayout.Of(tree, Bounds, field.Least, order), map, Animations.Now);
        began = Math.Max(field.Ready, Animations.Now) + Seconds("morph"); // The whole field stands for a moment: it is worth a look.
        Want();
    }

    private void Settle()
    {
        DropField();
        (scene, changed, finished, kinds) = (Scene.Map, Animations.Now, [], []); // The parts are a second copy of the whole disk.
        Calm();
        Want();
        Settled?.Invoke();
    }

    private void StartField()
    {
        if (ActualWidth < 1) return;
        (field, planted, up, known) = (new(Bounds, colours, VisualTreeHelper.GetDpi(this).PixelsPerDip), 0, 0, null);
        layers.Insert(2, field.Whole); // Over the blocks, under the names.
    }

    private void DropField()
    {
        if (field == null) return;
        layers.Remove(field.Whole);
        field = null;
    }

    /// <summary>Everything stands still and is seen.</summary>
    private void Calm()
    {
        blocks.CacheMode = names.CacheMode = null;
        (before.Opacity, blocks.Opacity, names.Opacity, marks.Opacity) = (0, 1, 1, 1);
        (before.Transform, blocks.Transform) = (null, null);
    }

    private void DrawMap()
    {
        using (var canvas = blocks.RenderOpen()) Blocks(canvas, map!);
        using (var canvas = names.RenderOpen()) Names(canvas, map!);
        Marks();
    }

    /// <summary>The folders that have changed lately. The rest of the map is paler while they are fresh.</summary>
    internal void Tell(IReadOnlyList<ChangeMark> news)
    {
        if (this.news.SequenceEqual(news)) return;
        this.news = news;
        Marks();
    }

    /// <summary>Marks that have found a place on the map.</summary>
    internal int Marked { get; private set; }

    private void Marks()
    {
        using var canvas = marks.RenderOpen();
        Marked = 0;
        if (scene != Scene.Map || map == null || news.Count == 0) return;
        var places = new List<(ChangeMark Mark, Rect Box)>();
        foreach (var mark in news)
            for (var at = mark.Folder; at != null && at != node; at = at.Parent) // Too small for the map: the folder around it tells.
                if (map.BoxOf(at) is { } box) { places.Add((mark, new(box.X, box.Y, box.W, box.H))); break; }
        if (places.Count == 0) return;
        var veil = .75 * places.Max(one => one.Mark.Fresh);
        Veil(new(RenderSize), veil, places.Select(one => one.Box));
        foreach (var (mark, box) in places) Veil(box, veil * (1 - mark.Fresh), places.Where(one => one.Box != box && box.Contains(one.Box)).Select(one => one.Box));

        var (font, size, pixels) = ((FontFamily)FindResource("TextFont"), (double)FindResource("NoteSize"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var taken = new List<Rect>();
        foreach (var (mark, box) in places)
        {
            var (plate, seen) = (mark.Came ? colours.Came : colours.Gone, .35 + .65 * mark.Fresh);
            // Words are always read: on a pale plate they have the colour of the theme.
            var ink = colours.Brush(seen < .7 ? colours.Ink : colours.InkOn(plate));
            FormattedText Words(string text, FontWeight weight, double more) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new(font, FontStyles.Normal, weight, FontStretches.Normal), size + more, ink, pixels);
            var (first, second) = (Words(mark.Much, FontWeights.SemiBold, 1), Words(mark.When, FontWeights.Normal, 0));
            var (wide, high) = (Math.Max(first.Width, second.Width) + 20, first.Height + second.Height + 8);
            var at = new Rect(Math.Clamp(box.X + (box.Width - wide) / 2, 2, Math.Max(2, ActualWidth - wide - 2)), Math.Clamp(box.Y + (box.Height - high) / 2, 2, Math.Max(2, ActualHeight - high - 2)), wide, high);
            if (taken.Any(one => one.IntersectsWith(at))) continue; // The bigger one is there already, the list has them all.
            taken.Add(at);
            canvas.DrawRoundedRectangle(colours.Brush(MapColors.Mix(colours.Surface, plate, seen)), null, at, 10, 10);
            canvas.DrawText(first, new(at.X + (wide - first.Width) / 2, at.Y + 4));
            canvas.DrawText(second, new(at.X + (wide - second.Width) / 2, at.Y + 4 + first.Height));
        }
        Marked = taken.Count;

        void Veil(Rect over, double seen, IEnumerable<Rect> except)
        {
            if (seen < .01) return;
            Geometry holes = new GeometryGroup { FillRule = FillRule.Nonzero, Children = [.. except.Select(one => new RectangleGeometry(one))] };
            var shape = Geometry.Combine(new RectangleGeometry(over), holes, GeometryCombineMode.Exclude, null);
            canvas.DrawGeometry(colours.Brush(Color.FromArgb((byte)(seen * 255), colours.Surface.R, colours.Surface.G, colours.Surface.B)), null, shape);
        }
    }

    private void Blocks(DrawingContext canvas, MapLayout map)
    {
        foreach (var group in map.Leaves.GroupBy(colours.Of))
        {
            var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var path = shape.Open())
                foreach (var leaf in group)
                {
                    var box = leaf.Box;
                    var gap = Math.Min(1, Math.Min(box.W, box.H) * .12);
                    var (x, y, r, b) = (box.X + gap, box.Y + gap, box.Right - gap, box.Bottom - gap);
                    var round = Math.Min(box.W, box.H) > 10 ? 3 : 0;
                    path.BeginFigure(new(x + round, y), true, true);
                    if (round == 0) { path.PolyLineTo([new(r, y), new(r, b), new(x, b)], false, false); continue; }
                    var corner = new Size(round, round);
                    path.LineTo(new(r - round, y), false, false);
                    path.ArcTo(new(r, y + round), corner, 0, false, SweepDirection.Clockwise, false, false);
                    path.LineTo(new(r, b - round), false, false);
                    path.ArcTo(new(r - round, b), corner, 0, false, SweepDirection.Clockwise, false, false);
                    path.LineTo(new(x + round, b), false, false);
                    path.ArcTo(new(x, b - round), corner, 0, false, SweepDirection.Clockwise, false, false);
                    path.LineTo(new(x, y + round), false, false);
                    path.ArcTo(new(x + round, y), corner, 0, false, SweepDirection.Clockwise, false, false);
                }
            shape.Freeze();
            canvas.DrawGeometry(colours.Brush(group.Key), null, shape);
        }
        foreach (var leaf in map.Leaves)
        {
            if (Math.Min(leaf.Box.W, leaf.Box.H) < 60 || !IsDisk(leaf.Node)) continue;
            const int seeds = 34;
            var size = Math.Min(leaf.Box.W, leaf.Box.H) * .6;
            var pen = colours.Pen(MapColors.Mix(colours.Of(leaf), colours.InkOn(colours.Of(leaf)), .45), size * .045);
            for (var i = 0; i < seeds; i++)
            {
                var (x, y, _) = Plants.Seed(i, seeds);
                Plants.Dash(canvas, pen, new(leaf.Box.X + leaf.Box.W / 2 + x * size, leaf.Box.Y + leaf.Box.H / 2 + 12 + y * size), Plants.SeedTurn(i), size * .035);
            }
        }
    }

    private void Names(DrawingContext canvas, MapLayout map)
    {
        var font = (FontFamily)FindResource("TextFont");
        var size = (double)FindResource("NoteSize");
        var (usual, bold) = (new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), new Typeface(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal));
        var pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Word(string text, double x, double y, double width, Color colour, Typeface face)
        {
            if (width < 12) return;
            var words = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, colours.Brush(colour), pixels) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            canvas.DrawText(words, new(x, y));
        }
        foreach (var folder in map.Folders)
            if (folder.Title > 0) Word($"{folder.Node.Name}  {Units.Bytes(folder.Node.Size)}", folder.Box.X + 6, folder.Box.Y + 1, folder.Box.W - 12, colours.Ink, bold);
        foreach (var leaf in map.Leaves)
        {
            if (leaf.Box.W <= 76 || leaf.Box.H <= 40) continue;
            var ink = colours.InkOn(colours.Of(leaf));
            var disk = IsDisk(leaf.Node);
            Word(leaf.Node.DisplayName, leaf.Box.X + 9, leaf.Box.Y + 6, leaf.Box.W - 18, ink, disk ? bold : usual);
            Word(disk ? Speech.Text("map.inside-wsl", Units.Bytes(leaf.Node.Size)) : Units.Bytes(leaf.Node.Size), leaf.Box.X + 9, leaf.Box.Y + 22, leaf.Box.W - 18, ink, usual);
        }
    }

    // ---------------------------------------------------------------- time
    internal bool Moving(double now) => IsVisible && ActualWidth > 0 && scene switch
    {
        Scene.Reading => Animations.Allowed,
        Scene.Closing => true,
        Scene.Map => zoom != null || now < changed + Seconds("load-fade"),
        _ => false,
    };

    private void Want() => Run(Moving(Animations.Now));

    private void Run(bool on)
    {
        if (on == running) return;
        running = on;
        if (on) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = Animations.Now;
        if (scene != Scene.Closing && now - last < FrameTime) return; // The petals close up with every frame of the screen.
        Frames++;
        if (scene == Scene.Map) Move(now);
        else Step(false);
        last = now;
        Want();
    }

    // A folder opens: its block grows to the whole map, and what was around goes away beyond the edges.
    private void Move(double now)
    {
        var at = Animations.Allowed ? (now - changed) / Seconds("hover") : 1;
        if (zoom is not { } way || at >= 1)
        {
            zoom = null;
            Calm();
            return;
        }
        var p = MotionEase.At("hover", at);
        if (!way.Deeper) p = 1 - p;
        var (whole, part) = (way.Whole, way.Part);
        double Go(double a, double b) => RaySignShape.Mix(a, b, p);
        var place = new Box(Go(part.X, whole.X), Go(part.Y, whole.Y), Go(part.W, whole.W), Go(part.H, whole.H));
        var (around, inside) = way.Deeper ? (before, blocks) : (blocks, before);
        around.Transform = Between(part, place);
        inside.Transform = Between(whole, place);
        (around.Opacity, inside.Opacity) = way.Part == way.Whole ? (1 - p, p) : (1 - Math.Clamp(p * 2 - 1, 0, 1), Math.Clamp(p * 3, 0, 1));
        names.Opacity = marks.Opacity = Math.Clamp((at - .7) / .3, 0, 1);
    }

    private static MatrixTransform Between(Box from, Box to)
    {
        var (x, y) = (to.W / from.W, to.H / from.H);
        return new(x, 0, 0, y, to.X - from.X * x, to.Y - from.Y * y);
    }

    /// <summary>One picture of the field.</summary>
    private void Step(bool all)
    {
        if (field == null) return;
        var now = Animations.Now;
        if (!Animations.Allowed)
        {
            if (map == null || planted != finished.Count)
            {
                (map, planted) = (MapLayout.OfReading(finished, used, Bounds, LeastArea), finished.Count);
                DrawMap();
                Calm();
            }
            field.DrawStill(share, map.End);
            return;
        }
        if (scene == Scene.Reading)
        {
            // The news come in steps, the sun goes evenly.
            shown = all && last == 0 ? share : RaySignShape.Mix(shown, share, 1 - Math.Exp(-1.5 * Math.Clamp(now - last, 0, .1)));
            var start = Math.Clamp((now - began) / Seconds("hover"), 0, 1);
            before.Opacity = 1 - start;
            field.Whole.Opacity = start;
            field.Tell(kinds);
            field.Draw(shown, 0, start, now);
            // The sun may still be on its way over a ready folder, so its colours are told until it has passed.
            if (planted == finished.Count && field.Up == up) return;
            if (known == null || planted != finished.Count) known = MapLayout.OfReading(finished, used, Bounds, field.Least);
            (planted, up) = (finished.Count, field.Up);
            field.Know(known, now);
            return;
        }
        shown = RaySignShape.Mix(shown, 1, 1 - Math.Exp(-5 * Math.Clamp(now - last, 0, .1)));
        var closed = Math.Clamp((now - began) / Field.Close, 0, 1);
        // One after another: the petals become blocks, the blocks make place for the names, the names appear.
        var after = now - began - Field.Close - Seconds("lap-fade");
        var gathered = Math.Clamp(after / Seconds("morph"), 0, 1);
        var named = Math.Clamp((after - Seconds("morph")) / Seconds("load-fade"), 0, 1);
        if (named >= 1) { Settle(); return; }
        before.Opacity = 0;
        // The same blocks with even corners lie below.
        marks.Opacity = named;
        (field.Whole.Opacity, blocks.Opacity, names.Opacity) = (1 - named, named > 0 ? 1 : .004, Math.Max(named, .004));
        if (closed >= 1)
        {
            if (gathered != drawn) field.Gather(MotionEase.At("morph", gathered));
            drawn = gathered;
            return;
        }
        field.Draw(shown, MotionEase.At("hero-run", closed), 1 - Math.Clamp((shown - .97) / .025, 0, 1), now);
    }

    // ---------------------------------------------------------------- the mouse
    protected override void OnRender(DrawingContext canvas) => canvas.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // The mouse is seen between the blocks too.

    /// <summary>A frame around a block: under the mouse, or of the chosen line of the list.</summary>
    internal void Point(DiskTreeNode? at)
    {
        if (at == hovered) return;
        hovered = at;
        Frame();
    }

    /// <summary>The chosen block keeps its frame while the mouse goes over the others.</summary>
    internal void Mark(DiskTreeNode? at)
    {
        if (at == marked) return;
        marked = at;
        Frame();
    }

    private void Frame()
    {
        using var canvas = frame.RenderOpen();
        if (scene != Scene.Map) return;
        if (marked != hovered) Around(marked, 3);
        Around(hovered, hovered == marked ? 3 : 2);

        void Around(DiskTreeNode? at, double width)
        {
            if (at == null || map?.BoxOf(at) is not { } box || box.W < 4 || box.H < 4) return;
            canvas.DrawRoundedRectangle(null, colours.Pen(colours.Ink, width), new(box.X + width / 2, box.Y + width / 2, Math.Max(0, box.W - width), Math.Max(0, box.H - width)), 3, 3);
        }
    }

    private DiskTreeNode? Under(Point at)
    {
        if (scene != Scene.Map || map == null || zoom != null) return null;
        return map.LeafAt(at.X, at.Y)?.Node ?? map.Folders.LastOrDefault(folder => folder.Box.Has(at.X, at.Y))?.Node;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = Under(e.GetPosition(this));
        if (at == hovered) return;
        Cursor = at == null ? null : Cursors.Hand;
        Point(at);
        Hovered?.Invoke(at);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Point(null);
        Hovered?.Invoke(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        again = e.ClickCount > 1;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (scene == Scene.Closing) { Settle(); return; }
        if (again) return; // The second half of a double click: another folder lies here already.
        if (Under(e.GetPosition(this)) is not { } at) return;
        if (IsDisk(at)) { Asked?.Invoke(at); return; }
        // One step at a time: the folder that lies in the one shown now.
        while (at.Parent != null && at.Parent != node) at = at.Parent;
        if (at.Children.Count > 0) Asked?.Invoke(at);
        else Picked?.Invoke(at);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (scene != Scene.Map) return;
        if (Under(e.GetPosition(this)) is { FullPath.Length: > 0 } at) Called?.Invoke(at);
        else Left?.Invoke();
    }
}
