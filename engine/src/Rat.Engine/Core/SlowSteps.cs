using System.Diagnostics;

namespace Rat.Core;

/// <summary>
/// Where a stutter's time went: while <see cref="Enabled"/> (the viewport's hitch log is on, RAT_HITCH_MS), the
/// world's tick times every step (a subsystem's tick group, an actor's or component's tick, the timers) and keeps
/// those over <see cref="ThresholdMs"/> for the viewport to print with a hitch. Off, nothing is timed.
/// </summary>
public static class SlowSteps
{
    public const double ThresholdMs = 5;
    public static bool Enabled;
    static readonly List<(string Name, double Ms)> _found = new();

    public static long Start() => Stopwatch.GetTimestamp();

    /// <summary>Records <paramref name="name"/> if the step begun at <paramref name="start"/> was slow.</summary>
    public static void End(long start, string name)
    {
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms >= ThresholdMs) _found.Add((name, ms));
    }

    /// <summary>Records <paramref name="owner"/>'s <paramref name="group"/> step if it was slow (named only then).</summary>
    public static void End(long start, object owner, object group)
    {
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms >= ThresholdMs) _found.Add(($"{owner.GetType().Name}.{group}", ms));
    }

    /// <summary>This frame's slow steps, slowest first ("" if none), and forgets them.</summary>
    public static string Drain()
    {
        if (_found.Count == 0) return "";
        var text = string.Join(", ", _found.OrderByDescending(f => f.Ms).Take(8).Select(f => $"{f.Name} {f.Ms:F0} ms"));
        _found.Clear();
        return text;
    }

    public static void Clear() => _found.Clear();
}
