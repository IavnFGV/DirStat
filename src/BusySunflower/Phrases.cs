using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>What is said about the disks in the windows, in the menu and near the clock.</summary>
internal static class Phrases
{
    internal static string Name => Speech.Text("app.name");

    internal static string Disk(string name) => name.TrimEnd('\\');

    /// <summary>For words with a colon after the name.</summary>
    internal static string Letter(string name) => name.TrimEnd('\\', ':');

    /// <summary>One line about the disk that is worst off.</summary>
    internal static string State(MonitorState state, MonitorConfig config)
    {
        if (state.Error != null) return Speech.Text("state.unknown");
        if (Mood.Worst(state) is not { } disk) return Speech.Text("state.unknown");
        var (name, free) = (Letter(disk.Name), Units.GiB(disk.FreeGiB));
        // WSL has its own end inside, it may come before the one of the disk.
        if (state.MinFreeGiB is { } least && least < disk.FreeGiB - .05) (name, free) = ("WSL", Units.GiB(least));
        return state.Level == DangerLevel.Normal ? Speech.Text("state.fine", name, free) : Speech.Text("state.low", name, free);
    }

    internal static string Tip(MonitorState state, MonitorConfig config) => Speech.Text("tray.tip", Name, State(state, config));

    internal static string Level(DangerLevel level) => level switch
    {
        DangerLevel.Emergency => Speech.Text("level.emergency"),
        DangerLevel.Critical => Speech.Text("level.critical"),
        DangerLevel.Warning => Speech.Text("level.warning"),
        _ => Speech.Text("level.normal"),
    };

    /// <summary>How fast the space goes and for how long it will last; nothing while it does not go.</summary>
    internal static string? Trend(Trend trend)
    {
        if (trend.GrowthGiBPerMinute < .01) return null;
        var speed = Speech.Text("trend.speed", Units.GiB(trend.GrowthGiBPerMinute));
        return trend.Eta is not { } left || left.TotalDays > 30 ? speed : Speech.Text("trend.lasts", speed,
            left.TotalDays >= 2 ? Speech.Text("time.days", Phrase.Number(left.TotalDays)) : left.TotalHours >= 2 ? Speech.Text("time.hours", Phrase.Number(left.TotalHours)) : Speech.Text("time.minutes", Phrase.Number(left.TotalMinutes)));
    }

    internal static string Speed(double bytesPerSecond) => Speech.Text("speed", Units.Bytes(bytesPerSecond));

    internal static string Kind(FileKind kind) => kind switch
    {
        FileKind.Video => Speech.Text("kind.video"),
        FileKind.Program => Speech.Text("kind.program"),
        FileKind.Data => Speech.Text("kind.data"),
        FileKind.Game => Speech.Text("kind.game"),
        FileKind.Picture => Speech.Text("kind.picture"),
        FileKind.Text => Speech.Text("kind.text"),
        FileKind.Unseen => Speech.Text("kind.unseen"),
        _ => Speech.Text("kind.other"),
    };

    internal static string Type(string type) => type switch
    {
        FileTypes.NoExtension => Speech.Text("type.none"),
        FileTypes.NotFile => Speech.Text("type.not-file"),
        FileTypes.OtherTypes => Speech.Text("type.others"),
        _ => type,
    };
}
