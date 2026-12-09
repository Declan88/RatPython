namespace Rat.Framework;

/// <summary>When in the frame something ticks (Unreal's ETickingGroup). Groups run in this order.</summary>
public enum TickGroup
{
    /// <summary>Before physics: controllers, pawns, movement that feeds physics.</summary>
    PrePhysics,
    /// <summary>The physics step starts here.</summary>
    StartPhysics,
    /// <summary>Alongside physics: work that neither feeds nor reads this frame's simulation.</summary>
    DuringPhysics,
    /// <summary>The physics step has finished.</summary>
    EndPhysics,
    /// <summary>After physics: animation, attachments following simulated bodies, cameras.</summary>
    PostPhysics,
    /// <summary>Last: anything that needs the final positions of everything else.</summary>
    PostUpdateWork,
}

/// <summary>
/// Per-actor/component tick settings and state (Unreal's FTickFunction). Configure in the constructor:
/// <c>PrimaryActorTick.CanEverTick = true; PrimaryActorTick.Group = TickGroup.PostPhysics;</c>
/// </summary>
public sealed class TickFunction
{
    public bool CanEverTick;
    public bool StartWithTickEnabled = true;
    public TickGroup Group = TickGroup.PrePhysics;
    /// <summary>Seconds between ticks; 0 = every frame. The tick receives the time since its last tick.</summary>
    public float Interval;
    public bool TickEvenWhenPaused;

    internal Action<float> Target;
    internal string DebugName;
    internal bool Enabled;
    internal bool Registered;
    internal float Accumulated;
    internal readonly List<TickFunction> Prerequisites = new();
    internal TickManager Manager;

    public bool IsTickEnabled => Enabled;
    public bool IsRegistered => Registered;

    public void SetTickEnabled(bool enabled)
    {
        if (enabled && !CanEverTick) return;
        Enabled = enabled;
        if (enabled) Accumulated = 0;
    }

    /// <summary>Makes this tick run after <paramref name="other"/> when both are in the same group.</summary>
    public void AddPrerequisite(TickFunction other)
    {
        if (other == null || other == this || Prerequisites.Contains(other)) return;
        Prerequisites.Add(other);
        if (Manager != null) Manager.MarkDirty(Group);
    }

    public void RemovePrerequisite(TickFunction other)
    {
        if (Prerequisites.Remove(other) && Manager != null) Manager.MarkDirty(Group);
    }

    public override string ToString() => DebugName ?? "TickFunction";
}

/// <summary>Runs registered tick functions group by group, honouring prerequisites within a group.</summary>
internal sealed class TickManager
{
    readonly List<TickFunction>[] _groups;
    readonly bool[] _dirty;
    readonly List<TickFunction> _running = new();

    public TickManager()
    {
        int n = Enum.GetValues<TickGroup>().Length;
        _groups = new List<TickFunction>[n];
        _dirty = new bool[n];
        for (int i = 0; i < n; i++) _groups[i] = new List<TickFunction>();
    }

    public void Register(TickFunction f, Action<float> target, string debugName)
    {
        if (!f.CanEverTick || f.Registered) return;
        f.Target = target;
        f.DebugName = debugName;
        f.Registered = true;
        f.Manager = this;
        f.Enabled = f.StartWithTickEnabled;
        f.Accumulated = 0;
        _groups[(int)f.Group].Add(f);
        _dirty[(int)f.Group] = true;
    }

    public void Unregister(TickFunction f)
    {
        if (!f.Registered) return;
        f.Registered = false;
        f.Manager = null;
        _groups[(int)f.Group].Remove(f);
        _dirty[(int)f.Group] = true;
    }

    public void MarkDirty(TickGroup g) => _dirty[(int)g] = true;

    public void RunGroup(TickGroup group, float dt, bool paused)
    {
        int gi = (int)group;
        var list = _groups[gi];
        if (_dirty[gi])
        {
            SortByPrerequisites(list);
            _dirty[gi] = false;
        }
        // Iterate a snapshot: ticks may spawn or destroy actors. Newly registered functions start next frame.
        _running.Clear();
        _running.AddRange(list);
        foreach (var f in _running)
        {
            if (!f.Registered || !f.Enabled || (paused && !f.TickEvenWhenPaused)) continue;
            long start = Rat.Core.SlowSteps.Enabled ? Rat.Core.SlowSteps.Start() : 0;
            if (f.Interval > 0)
            {
                f.Accumulated += dt;
                if (f.Accumulated < f.Interval) continue;
                float elapsed = f.Accumulated;
                f.Accumulated = 0;
                f.Target(elapsed);
            }
            else
            {
                f.Target(dt);
            }
            if (start != 0) Rat.Core.SlowSteps.End(start, f.DebugName ?? "tick");
        }
        _running.Clear();
    }

    /// <summary>Stable topological sort: registration order, except that prerequisites come first.</summary>
    static void SortByPrerequisites(List<TickFunction> list)
    {
        if (list.TrueForAll(f => f.Prerequisites.Count == 0)) return;
        var inList = new HashSet<TickFunction>(list);
        var result = new List<TickFunction>(list.Count);
        var state = new Dictionary<TickFunction, int>();   // 1 = visiting, 2 = done
        void Visit(TickFunction f)
        {
            if (state.TryGetValue(f, out int s))
            {
                if (s == 1) Rat.Core.Log.Warn($"tick prerequisite cycle involving {f}");
                return;
            }
            state[f] = 1;
            foreach (var p in f.Prerequisites)
                if (inList.Contains(p)) Visit(p);
            state[f] = 2;
            result.Add(f);
        }
        foreach (var f in list) Visit(f);
        list.Clear();
        list.AddRange(result);
    }
}
