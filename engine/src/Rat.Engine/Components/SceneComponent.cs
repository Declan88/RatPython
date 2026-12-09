using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// A component with a transform that can be attached to other scene components (Unreal's USceneComponent).
/// The world transform is updated eagerly whenever the relative transform or the parent moves, and
/// <see cref="OnUpdateTransform"/> lets subclasses push it to render/physics state.
/// </summary>
public partial class SceneComponent : ActorComponent
{
    Vector3 _location;
    Quaternion _rotation = Quaternion.Identity;
    Vector3 _scale = Vector3.One;
    bool _visible = true;
    bool _hiddenInGame;
    SceneComponent _parent;
    readonly List<SceneComponent> _children = new();

    [Property(Category = "Transform")]
    public Vector3 RelativeLocation
    {
        get => _location;
        set { _location = value; UpdateComponentToWorld(); }
    }

    [Property(Category = "Transform")]
    public Quaternion RelativeRotation
    {
        get => _rotation;
        set { _rotation = Unit(value); UpdateComponentToWorld(); }
    }

    [Property(Category = "Transform")]
    public Vector3 RelativeScale3D
    {
        get => _scale;
        set { _scale = value; UpdateComponentToWorld(); }
    }

    [Property(Category = "Transform")] public Mobility Mobility { get; set; } = Mobility.Movable;

    [Property(Category = "Rendering")]
    public bool Visible
    {
        get => _visible;
        set { if (_visible != value) { _visible = value; OnVisibilityChanged(); } }
    }

    [Property(Category = "Rendering")]
    public bool HiddenInGame
    {
        get => _hiddenInGame;
        set { if (_hiddenInGame != value) { _hiddenInGame = value; OnVisibilityChanged(); } }
    }

    /// <summary>Socket on the parent this component is attached to (bones, mesh sockets), or null.</summary>
    public string AttachSocketName { get; private set; }
    public SceneComponent AttachParent => _parent;
    public IReadOnlyList<SceneComponent> AttachChildren => _children;

    public Transform ComponentTransform { get; private set; } = Transform.Identity;
    public Transform RelativeTransform => new(_location, _rotation, _scale);

    public Vector3 WorldLocation => ComponentTransform.Location;
    public Quaternion WorldRotation => ComponentTransform.Rotation;
    public Vector3 WorldScale => ComponentTransform.Scale;
    public Vector3 Forward => ComponentTransform.Forward;
    public Vector3 Right => ComponentTransform.Right;
    public Vector3 Up => ComponentTransform.Up;

    /// <summary>Visible to the renderer right now (own flag, hidden-in-game in game worlds, owner hidden).</summary>
    public bool IsVisibleInWorld
    {
        get
        {
            if (!_visible) return false;
            var world = World;
            bool game = world != null && world.IsGameWorld;
            if (game && (_hiddenInGame || (Owner != null && Owner.HiddenInGame))) return false;
            return true;
        }
    }

    // ---- attachment ----

    /// <summary>Constructor-time attachment of a default subobject (no transform change).</summary>
    public void SetupAttachment(SceneComponent parent, string socket = null)
    {
        if (IsRegistered) throw new InvalidOperationException("SetupAttachment is for constructors; use AttachToComponent");
        SetParent(parent, socket);
        UpdateComponentToWorld();
    }

    public bool AttachToComponent(SceneComponent parent, AttachmentRule rule = AttachmentRule.KeepRelative, string socket = null)
    {
        if (parent == null) return false;
        for (var p = parent; p != null; p = p._parent)
        {
            if (p == this)
            {
                Rat.Core.Log.Warn($"cannot attach {this} to {parent}: it would create a cycle");
                return false;
            }
        }
        var world = ComponentTransform;
        SetParent(parent, socket);
        switch (rule)
        {
            case AttachmentRule.KeepWorld:
                SetRelativeTransformSilently(world.GetRelativeTo(parent.GetSocketTransform(socket)));
                break;
            case AttachmentRule.SnapToTarget:
                SetRelativeTransformSilently(Transform.Identity);
                break;
        }
        UpdateComponentToWorld();
        return true;
    }

    public void DetachFromComponent(AttachmentRule rule = AttachmentRule.KeepWorld)
    {
        if (_parent == null) return;
        var world = ComponentTransform;
        SetParent(null, null);
        if (rule == AttachmentRule.KeepWorld) SetRelativeTransformSilently(world);
        UpdateComponentToWorld();
    }

    void SetParent(SceneComponent parent, string socket)
    {
        _parent?._children.Remove(this);
        _parent = parent;
        AttachSocketName = parent == null ? null : socket;
        parent?._children.Add(this);
    }

    public bool IsAttachedTo(SceneComponent other)
    {
        for (var p = _parent; p != null; p = p._parent)
            if (p == other) return true;
        return false;
    }

    /// <summary>World transform of a named socket; components without sockets return their own transform.</summary>
    public virtual Transform GetSocketTransform(string socket) => ComponentTransform;
    public virtual bool HasSocket(string socket) => false;
    public virtual IEnumerable<string> GetSocketNames() => [];

    // ---- moving ----

    public void SetRelativeTransform(Transform t)
    {
        SetRelativeTransformSilently(t);
        UpdateComponentToWorld();
    }

    void SetRelativeTransformSilently(Transform t)
    {
        _location = t.Location;
        _rotation = Unit(t.Rotation);
        _scale = t.Scale;
    }

    public void SetRelativeLocationAndRotation(Vector3 location, Quaternion rotation)
    {
        _location = location;
        _rotation = Unit(rotation);
        UpdateComponentToWorld();
    }

    public void SetWorldTransform(Transform world) =>
        SetRelativeTransform(_parent == null ? world : world.GetRelativeTo(_parent.GetSocketTransform(AttachSocketName)));

    public void SetWorldLocation(Vector3 location) =>
        SetWorldTransform(new Transform(location, ComponentTransform.Rotation, ComponentTransform.Scale));

    public void SetWorldRotation(Quaternion rotation) =>
        SetWorldTransform(new Transform(ComponentTransform.Location, rotation, ComponentTransform.Scale));

    public void SetWorldLocationAndRotation(Vector3 location, Quaternion rotation) =>
        SetWorldTransform(new Transform(location, rotation, ComponentTransform.Scale));

    public void AddWorldOffset(Vector3 delta) => SetWorldLocation(ComponentTransform.Location + delta);
    public void AddLocalOffset(Vector3 delta) => RelativeLocation = _location + Vector3.Transform(delta, _rotation);
    public void AddWorldRotation(Quaternion delta) => SetWorldRotation(Quaternion.Concatenate(ComponentTransform.Rotation, delta));
    public void AddLocalRotation(Quaternion delta) => RelativeRotation = Quaternion.Concatenate(delta, _rotation);

    /// <summary>Normalizes only when needed, so saving and reloading a rotation is bit-exact.</summary>
    static Quaternion Unit(Quaternion q) => MathF.Abs(q.LengthSquared() - 1f) > 1e-5f ? Quaternion.Normalize(q) : q;

    /// <summary>Recomputes this component's world transform and its children's, then notifies subclasses.</summary>
    public void UpdateComponentToWorld()
    {
        var relative = new Transform(_location, _rotation, _scale);
        ComponentTransform = _parent == null ? relative : relative * _parent.GetSocketTransform(AttachSocketName);
        if (IsRegistered) OnUpdateTransform();
        foreach (var child in _children) child.UpdateComponentToWorld();
    }

    /// <summary>The world transform changed (push it to render/physics state here).</summary>
    protected virtual void OnUpdateTransform() { }

    /// <summary>Visible/HiddenInGame (or the owner's hidden flag) changed.</summary>
    protected internal virtual void OnVisibilityChanged() { }

    public override void OnRegister()
    {
        base.OnRegister();
        UpdateComponentToWorld();
    }

    internal void DetachChildrenForDestroy()
    {
        // Children of a destroyed component move to its parent, keeping their world transforms.
        foreach (var child in _children.ToArray())
        {
            if (_parent != null) child.AttachToComponent(_parent, AttachmentRule.KeepWorld);
            else child.DetachFromComponent(AttachmentRule.KeepWorld);
        }
        DetachFromComponent(AttachmentRule.KeepWorld);
    }
}
