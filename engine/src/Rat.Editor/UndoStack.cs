using Rat.Framework;

namespace Rat.Editor;

/// <summary>
/// Undo and redo for every edit (Unreal's transactions). An edit opens a transaction, says which actors it is about
/// to touch (their state is saved as level JSON then), and closes it, when each one's new state is saved too.
/// Undoing puts every actor back to its saved state in place (so references to it stay good), spawns back the ones
/// the edit deleted and deletes the ones it made. Transactions nest: only the outermost one is recorded.
/// </summary>
public sealed class UndoStack
{
    sealed class Transaction
    {
        public string Name;
        public readonly List<Guid> Order = new();
        public readonly Dictionary<Guid, (string before, string after)> States = new();
        public Guid[] SelectionBefore = [], SelectionAfter = [];
    }

    readonly List<Transaction> _undo = new(), _redo = new();
    readonly EditorContext _ctx;
    Transaction _open;
    int _depth;
    int _savedAt;   // _undo.Count when the level was last saved (-1: never matches)

    /// <summary>Raised after any recorded edit, undo or redo.</summary>
    public event Action Changed;

    public UndoStack(EditorContext ctx) => _ctx = ctx;

    public bool CanUndo => _undo.Count > 0 && _open == null;
    public bool CanRedo => _redo.Count > 0 && _open == null;
    public string UndoName => _undo.Count > 0 ? _undo[^1].Name : null;
    public string RedoName => _redo.Count > 0 ? _redo[^1].Name : null;
    public bool IsOpen => _open != null;
    /// <summary>The level differs from the file it was last saved to (or was never saved).</summary>
    public bool Dirty => _undo.Count != _savedAt;

    public void MarkSaved() => _savedAt = _undo.Count;

    public void Reset(bool saved)
    {
        _undo.Clear();
        _redo.Clear();
        _open = null;
        _depth = 0;
        _savedAt = saved ? 0 : -1;
    }

    public void Begin(string name)
    {
        if (_depth++ > 0) return;
        _open = new Transaction { Name = name, SelectionBefore = _ctx.Selection.Ids() };
    }

    /// <summary>Saves <paramref name="actor"/>'s state before the open transaction first changes it (or deletes it).</summary>
    /// <remarks><paramref name="snapshot"/>: its state taken earlier, for an edit that changed it in place before
    /// saying so (a list grown by the Details panel).</remarks>
    public void Modify(Actor actor, string snapshot = null)
    {
        if (_open == null || actor == null || _open.States.ContainsKey(actor.Id)) return;
        _open.States[actor.Id] = (snapshot ?? LevelSerializer.ActorToJson(actor), null);
        _open.Order.Add(actor.Id);
    }

    /// <summary>Records an actor the open transaction made (undo deletes it).</summary>
    public void Created(Actor actor)
    {
        if (_open == null || actor == null || _open.States.ContainsKey(actor.Id)) return;
        _open.States[actor.Id] = (null, null);
        _open.Order.Add(actor.Id);
    }

    public void End()
    {
        if (_depth == 0) return;
        if (--_depth > 0) return;
        var t = _open;
        _open = null;
        foreach (var id in t.Order.ToArray())
        {
            var (before, _) = t.States[id];
            var actor = _ctx.World.FindActor(id);
            string after = actor is { IsPendingKill: false } ? LevelSerializer.ActorToJson(actor) : null;
            if (before == after)
            {
                t.States.Remove(id);
                t.Order.Remove(id);
            }
            else t.States[id] = (before, after);
        }
        if (t.Order.Count == 0) return;
        t.SelectionAfter = _ctx.Selection.Ids();
        _undo.Add(t);
        _redo.Clear();
        if (_savedAt > _undo.Count) _savedAt = -1;   // the saved state can't be reached again
        Changed?.Invoke();
    }

    /// <summary>Runs <paramref name="edit"/> as one transaction touching <paramref name="actors"/>.</summary>
    public void Record(string name, IEnumerable<Actor> actors, Action edit)
    {
        Begin(name);
        try
        {
            foreach (var a in actors) Modify(a);
            edit();
        }
        finally
        {
            End();
        }
    }

    public void Undo()
    {
        if (!CanUndo) return;
        var t = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        for (int i = t.Order.Count - 1; i >= 0; i--) Apply(t.Order[i], t.States[t.Order[i]].before);
        _redo.Add(t);
        _ctx.Selection.SetIds(t.SelectionBefore);
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var t = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var id in t.Order) Apply(id, t.States[id].after);
        _undo.Add(t);
        _ctx.Selection.SetIds(t.SelectionAfter);
        Changed?.Invoke();
    }

    void Apply(Guid id, string json)
    {
        var world = _ctx.World;
        var actor = world.FindActor(id);
        if (json == null)
        {
            if (actor != null) world.DestroyActor(actor);
        }
        else if (actor == null || actor.IsPendingKill) LevelSerializer.SpawnFromJson(world, [json]);
        else LevelSerializer.ApplyJson(actor, json);
    }
}
