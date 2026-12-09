using Rat.Objects;

namespace Rat.Framework;

public readonly record struct TimerHandle(long Id)
{
    public bool IsValid => Id != 0;
}

/// <summary>
/// Game-time timers for a world (Unreal's FTimerManager). Timers stop while the world is paused and are cleared
/// automatically when their owner is destroyed.
/// </summary>
public sealed class TimerManager
{
    sealed class Timer
    {
        public long Id;
        public double Expire;
        public float Rate;
        public bool Loop;
        public bool Paused;
        public double PausedRemaining;
        public Action Callback;
        public RatObject Owner;
    }

    readonly Dictionary<long, Timer> _timers = new();
    readonly List<Timer> _due = new();
    long _nextId = 1;
    double _time;

    public int Count => _timers.Count;

    /// <summary>Calls <paramref name="callback"/> after <paramref name="rate"/> seconds (then every
    /// <paramref name="rate"/> seconds if <paramref name="loop"/>). <paramref name="firstDelay"/> &gt;= 0 overrides the
    /// first wait.</summary>
    public TimerHandle SetTimer(Action callback, float rate, bool loop = false, float firstDelay = -1f, RatObject owner = null)
    {
        if (callback == null) throw new ArgumentNullException(nameof(callback));
        if (rate <= 0 && !(firstDelay >= 0 && !loop)) rate = 0;
        if (loop && rate <= 0) throw new ArgumentException("a looping timer needs a rate > 0");
        var t = new Timer
        {
            Id = _nextId++,
            Rate = rate,
            Loop = loop,
            Callback = callback,
            Owner = owner,
            Expire = _time + (firstDelay >= 0 ? firstDelay : rate),
        };
        _timers[t.Id] = t;
        return new TimerHandle(t.Id);
    }

    /// <summary>Calls <paramref name="callback"/> on the next world tick.</summary>
    public TimerHandle SetTimerForNextTick(Action callback, RatObject owner = null) => SetTimer(callback, 0, false, 0, owner);

    public void ClearTimer(ref TimerHandle handle)
    {
        _timers.Remove(handle.Id);
        handle = default;
    }

    public void ClearAllTimersFor(RatObject owner)
    {
        if (owner == null) return;
        List<long> remove = null;
        foreach (var (id, t) in _timers)
            if (t.Owner == owner) (remove ??= new()).Add(id);
        if (remove != null)
            foreach (var id in remove) _timers.Remove(id);
    }

    public bool IsTimerActive(TimerHandle h) => _timers.TryGetValue(h.Id, out var t) && !t.Paused;
    public bool TimerExists(TimerHandle h) => _timers.ContainsKey(h.Id);

    public float GetTimerRemaining(TimerHandle h) =>
        !_timers.TryGetValue(h.Id, out var t) ? -1f : (float)(t.Paused ? t.PausedRemaining : Math.Max(0, t.Expire - _time));

    public void PauseTimer(TimerHandle h)
    {
        if (_timers.TryGetValue(h.Id, out var t) && !t.Paused)
        {
            t.Paused = true;
            t.PausedRemaining = Math.Max(0, t.Expire - _time);
        }
    }

    public void UnpauseTimer(TimerHandle h)
    {
        if (_timers.TryGetValue(h.Id, out var t) && t.Paused)
        {
            t.Paused = false;
            t.Expire = _time + t.PausedRemaining;
        }
    }

    internal void Tick(float dt)
    {
        _time += dt;
        _due.Clear();
        foreach (var t in _timers.Values)
            if (!t.Paused && t.Expire <= _time) _due.Add(t);
        if (_due.Count == 0) return;
        _due.Sort((a, b) => a.Expire != b.Expire ? a.Expire.CompareTo(b.Expire) : a.Id.CompareTo(b.Id));

        foreach (var t in _due)
        {
            if (!_timers.ContainsKey(t.Id)) continue;              // cleared by an earlier callback
            if (t.Owner is { IsPendingKill: true })
            {
                _timers.Remove(t.Id);
                continue;
            }
            if (t.Loop)
            {
                // A long frame can cover several periods: call once per period (capped), like Unreal.
                int calls = 0;
                while (t.Expire <= _time && calls < 16 && _timers.ContainsKey(t.Id))
                {
                    t.Expire += t.Rate;
                    calls++;
                    t.Callback();
                }
                if (t.Expire <= _time) t.Expire = _time + t.Rate;
            }
            else
            {
                _timers.Remove(t.Id);
                t.Callback();
            }
        }
        _due.Clear();
    }
}
