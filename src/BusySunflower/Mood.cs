using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion;
using BusyGarden.Wpf;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>How a disk feels: seeds are the taken space, and the less is free, the lower the head.</summary>
internal static class Mood
{
    internal static double Of(double freeGiB, MonitorConfig config) =>
        RaySignShape.Smooth(Math.Clamp((config.WarningFreeGiB - freeGiB) / Math.Max(1, config.WarningFreeGiB - config.EmergencyFreeGiB), 0, 1));

    internal static PlantPose Pose(MonitorState state, MonitorConfig config)
    {
        var worst = Worst(state);
        return new(Fill: worst is { TotalGiB: > 0 } ? worst.UsedPercent / 100 : .6, Mood: state.MinFreeGiB is { } free ? Of(free, config) : 0);
    }

    /// <summary>The disk with the least free space.</summary>
    internal static DiskReading? Worst(MonitorState state) => state.Drives.Where(disk => disk.Error == null).MinBy(disk => disk.FreeGiB);

    internal static PlantColors Colours()
    {
        Color Named(string name) => SceneLayer.ColorFor(name);
        return new(Named("SignFirst"), Named("SignSecond"), Named("Hero"), MapColors.Named(Theme.Current!.Dark ? "Dark.Sun" : "Light.Sun"), Named("Muted"), Named("Surface"));
    }

    /// <summary>For the clock: the colours of the taskbar, and a red dot when the space is about to end. It never blinks.</summary>
    internal static DrawIcon Clock(PlantPose pose, bool alarm) => (canvas, size) =>
    {
        var (first, second, hero) = Theme.Current!.IconColors;
        Plants.Sign(canvas, size, pose, new(first, second, hero, first, second), alarm ? MapColors.Named("Alarm") : null);
    };
}

/// <summary>The big flower of the page about the disks, with the sun. It stands still; a new state is a new picture.</summary>
internal sealed class MoodView : FrameworkElement
{
    private PlantPose pose = new(Fill: .5);

    internal MoodView()
    {
        (Width, Height) = (190, 250);
        BusyGarden.Wpf.Theme.Current!.Changed += InvalidateVisual;
    }

    internal PlantPose Pose
    {
        get => pose;
        set
        {
            if (Math.Abs(pose.Fill - value.Fill) + Math.Abs(pose.Mood - value.Mood) < .01) return;
            pose = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext canvas)
    {
        var colours = Mood.Colours();
        var radius = Math.Min(ActualWidth * .3, ActualHeight * .25);
        Plants.Sun(canvas, new(ActualWidth * .87, 26 + pose.Mood * 20), 11, colours.Sun, 0, RaySignShape.Mix(1, .3, pose.Mood));
        Plants.Plant(canvas, new(ActualWidth * .42, radius * 1.15), radius, pose with { Yaw = .3 * (1 - pose.Mood) }, colours, (ActualHeight - 4) / radius - 1.15);
    }
}
