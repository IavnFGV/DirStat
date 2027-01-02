using System.Globalization;

namespace BusySunflower;

/// <summary>
/// What the drawing costs and what the window does meanwhile, so that the minute when it became dear can be found, and what was before it.
/// Every piece goes to monitor.log; to the journal of a report only the turns, as it keeps no more than five hundred lines.
/// </summary>
internal sealed class DrawingLog(Action<string> write, Action<(string Name, object Value)[]> turn)
{
    internal const string Hidden = "hidden", Minimized = "minimized", Covered = "covered", Seen = "seen";
    private const double Minute = 59, Enough = 25;
    private (string Window, string Scene) was = (Hidden, "none");
    private double since = double.NaN, spentThen, read = double.NaN;
    private bool dear;

    /// <param name="now">Seconds.</param>
    /// <param name="spent">Seconds of the processor that the drawing has taken.</param>
    /// <param name="window">Hidden, minimized, covered or seen.</param>
    /// <param name="scene">What is in it: reading, closing, folders, types, changes.</param>
    internal void Look(double now, double spent, string window, string scene)
    {
        if (double.IsNaN(since)) (since, spentThen) = (now, spent);
        var (took, same) = (now - since, was == (window, scene));
        if (same && (took < Minute || window is Hidden or Minimized)) return;
        var share = took > 0 ? (spent - spentThen) / took : 0;
        write(string.Create(CultureInfo.InvariantCulture, $"Drawing: {was.Window}, {was.Scene}, {took:F0} s, {share * 100:F1} % of a core{(same ? "" : $"; now {window}, {scene}")}"));
        if (was.Scene is "reading" or "closing") read = now; // It is dear then, and that is usual.
        else if (took >= Enough && was.Window is (Covered or Seen) && share > CostJudge.Much != dear)
        {
            dear = !dear;
            turn([("dear", dear), ("core_percent", Math.Round(share * 100)), ("window", was.Window), ("scene", was.Scene), ("minutes_after_reading", double.IsNaN(read) ? -1 : Math.Round((now - read) / 60))]);
        }
        (was, since, spentThen) = ((window, scene), now, spent);
    }
}
