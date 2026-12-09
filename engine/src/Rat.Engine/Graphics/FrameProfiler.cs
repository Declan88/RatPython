using System.Diagnostics;

namespace Rat.Graphics;

/// <summary>CPU time between named marks, averaged per frame. (SDL GPU has no timestamp queries, so per-pass GPU time
/// is not available; whole-frame GPU throughput shows in the frame rate and RAT_BENCH.) Off unless
/// <see cref="Enabled"/>.</summary>
public sealed class FrameProfiler
{
    public bool Enabled;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, (double ms, int n)> _sum = new();
    private readonly List<string> _order = new();
    private string _current;
    private double _start;

    public void BeginFrame() => _current = null;

    /// <summary>Starts a section (ends the previous one).</summary>
    public void Mark(string name)
    {
        if (!Enabled) return;
        double now = _clock.Elapsed.TotalMilliseconds;
        if (_current != null)
        {
            if (!_sum.TryGetValue(_current, out var s)) _order.Add(_current);
            _sum[_current] = (s.ms + now - _start, s.n + 1);
        }
        _current = name;
        _start = now;
    }

    public void EndFrame()
    {
        if (!Enabled) return;
        Mark(null);
    }

    /// <summary>Average ms per frame for each section since the last report, then resets.</summary>
    public string Report()
    {
        var sb = new System.Text.StringBuilder();
        double total = 0;
        foreach (var name in _order)
        {
            var s = _sum[name];
            if (s.n == 0) continue;
            sb.Append($"  {name,-14} cpu {s.ms / s.n,7:F3} ms\n");
            total += s.ms / s.n;
        }
        sb.Append($"  {"TOTAL",-14} cpu {total,7:F3} ms");
        _sum.Clear();
        _order.Clear();
        return sb.ToString();
    }
}
