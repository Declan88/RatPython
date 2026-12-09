using System.Numerics;
using Rat.Framework;

namespace Rat.Editor;

public enum TransformTool { Select, Move, Rotate, Scale }

/// <summary>Snapping and handle settings shared by the toolbar, the viewport and the tools.</summary>
public sealed class EditorSettings
{
    public TransformTool Tool = TransformTool.Move;
    public bool LocalSpace;
    public bool GridSnap = true;
    public float GridSize = 0.5f;
    public bool AngleSnap = true;
    public float AngleStep = 15f;
    public bool ScaleSnap = true;
    public float ScaleStep = 0.1f;
    public float CameraSpeed = 8f;
    public bool ShowGrid = true;
    public bool ShowIcons = true;
    public bool AutoBake = true;

    public static readonly float[] GridSizes = [0.05f, 0.1f, 0.25f, 0.5f, 1f, 2f, 5f, 10f];
    public static readonly float[] AngleSteps = [1f, 5f, 10f, 15f, 30f, 45f, 90f];

    public float SnapLength(float v) => GridSnap && GridSize > 0 ? MathF.Round(v / GridSize) * GridSize : v;
    public Vector3 SnapPoint(Vector3 v) => new(SnapLength(v.X), SnapLength(v.Y), SnapLength(v.Z));
    public float SnapAngle(float degrees) => AngleSnap && AngleStep > 0 ? MathF.Round(degrees / AngleStep) * AngleStep : degrees;
    public float SnapScale(float v) => ScaleSnap && ScaleStep > 0 ? MathF.Round(v / ScaleStep) * ScaleStep : v;
}

/// <summary>The selected actors, in the order they were picked (the last is the primary one: the gizmo's pivot and
/// the Details panel's subject).</summary>
public sealed class Selection
{
    readonly EditorContext _ctx;
    readonly List<Actor> _actors = new();

    public Selection(EditorContext ctx) => _ctx = ctx;

    public IReadOnlyList<Actor> Actors
    {
        get
        {
            _actors.RemoveAll(a => a.IsPendingKill || a.World != _ctx.World);
            return _actors;
        }
    }

    public Actor Primary => Actors.Count > 0 ? _actors[^1] : null;
    public int Count => Actors.Count;
    public bool Contains(Actor a) => _actors.Contains(a);
    public event Action Changed;

    public void Set(Actor a)
    {
        _actors.Clear();
        if (a != null) _actors.Add(a);
        Changed?.Invoke();
    }

    public void SetMany(IEnumerable<Actor> actors)
    {
        _actors.Clear();
        _actors.AddRange(actors.Distinct());
        Changed?.Invoke();
    }

    public void Add(Actor a)
    {
        if (a == null) return;
        _actors.Remove(a);
        _actors.Add(a);
        Changed?.Invoke();
    }

    public void Toggle(Actor a)
    {
        if (a == null) return;
        if (!_actors.Remove(a)) _actors.Add(a);
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_actors.Count == 0) return;
        _actors.Clear();
        Changed?.Invoke();
    }

    public Guid[] Ids() => Actors.Select(a => a.Id).ToArray();

    public void SetIds(IEnumerable<Guid> ids) =>
        SetMany(ids.Select(id => _ctx.World.FindActor(id)).Where(a => a is { IsPendingKill: false }));
}

/// <summary>What every part of the editor shares: the level being edited, its file, the selection, undo and the
/// settings.</summary>
public sealed class EditorContext
{
    public World World { get; private set; }
    /// <summary>The .ratlevel file on disk (null: never saved).</summary>
    public string LevelPath { get; set; }
    public Selection Selection { get; }
    public UndoStack Undo { get; }
    public EditorSettings Settings { get; } = new();
    /// <summary>Editing a building from the inside (when <see cref="InteriorEditor.Active"/>).</summary>
    public InteriorEditor Interior { get; }
    /// <summary>Messages for the status bar (newest last).</summary>
    public string Status { get; set; } = "";
    public double StatusTime { get; set; }

    public EditorContext()
    {
        Selection = new Selection(this);
        Undo = new UndoStack(this);
        Interior = new InteriorEditor(this);
    }

    public void SetWorld(World world, string path)
    {
        Interior.Forget();
        World?.CleanupWorld(EndPlayReason.LevelTransition);
        World = world;
        LevelPath = path;
        Selection.Clear();
        Undo.Reset(saved: true);   // unchanged until the first edit (a new level's Save asks where)
    }

    public string LevelName => LevelPath != null ? Path.GetFileNameWithoutExtension(LevelPath) : "Untitled";

    public void Notify(string message)
    {
        Status = message;
        StatusTime = Environment.TickCount64 / 1000.0;
        Rat.Core.Log.Info($"[Editor] {message}");
    }
}
