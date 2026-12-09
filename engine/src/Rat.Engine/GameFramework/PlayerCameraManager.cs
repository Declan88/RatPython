using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// Decides what a local player sees each frame (Unreal's APlayerCameraManager): the view target's active
/// CameraComponent, or its eyes, then camera modifiers (shakes, recoil, zoom) on top. The renderer reads
/// <see cref="CameraCache"/>.
/// </summary>
public partial class PlayerCameraManager : Actor
{
    /// <summary>Vertical field of view used when the view target has no camera component.</summary>
    [Property(Category = "Camera", Min = 5, Max = 170)] public float DefaultFOV = 70f;
    [Property(Category = "Camera", Min = 0.001)] public float DefaultNearClip = 0.05f;

    readonly List<CameraModifier> _modifiers = new();

    public PlayerController PCOwner { get; private set; }
    public Actor ViewTarget { get; private set; }
    public CameraView CameraCache { get; private set; }
    public IReadOnlyList<CameraModifier> Modifiers => _modifiers;

    public PlayerCameraManager()
    {
        PrimaryActorTick.CanEverTick = true;
        PrimaryActorTick.Group = TickGroup.PostUpdateWork;   // after pawns, animation and attachments have moved
    }

    internal void Initialize(PlayerController owner)
    {
        PCOwner = owner;
        CameraCache = new CameraView { Rotation = Quaternion.Identity, FieldOfView = DefaultFOV, NearClip = DefaultNearClip };
    }

    public void SetViewTarget(Actor target)
    {
        ViewTarget = target;
        UpdateCamera(0);
    }

    public T AddModifier<T>() where T : CameraModifier, new()
    {
        var m = new T { Outer = this };
        m.CameraOwner = this;
        _modifiers.Add(m);
        _modifiers.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        return m;
    }

    public void RemoveModifier(CameraModifier m) => _modifiers.Remove(m);

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        UpdateCamera(deltaSeconds);
    }

    public void UpdateCamera(float deltaSeconds)
    {
        var view = CalcViewTarget();
        for (int i = 0; i < _modifiers.Count; i++)
        {
            var m = _modifiers[i];
            if (!m.Disabled && m.ModifyCamera(deltaSeconds, ref view)) break;   // true = stop further modifiers
        }
        CameraCache = view;
        CameraUpdated?.Invoke(this, deltaSeconds);
    }

    /// <summary>The final view for this frame is set (<see cref="CameraCache"/>): for things drawn glued to the camera,
    /// such as a first-person gun.</summary>
    public event Action<PlayerCameraManager, float> CameraUpdated;

    protected virtual CameraView CalcViewTarget()
    {
        var target = ViewTarget is { IsPendingKill: false } t ? t : PCOwner;
        if (target == null) return CameraCache;
        foreach (var cam in target.GetComponents<CameraComponent>())
            if (cam.IsActive) return cam.GetCameraView();

        target.GetActorEyesViewPoint(out var location, out var rotation);
        return new CameraView { Location = location, Rotation = rotation, FieldOfView = DefaultFOV, NearClip = DefaultNearClip };
    }
}

/// <summary>Adjusts the final camera view (Unreal's UCameraModifier): shakes, recoil kick, scope zoom...</summary>
public abstract partial class CameraModifier : RatObject
{
    /// <summary>Lower runs first.</summary>
    public int Priority;
    public bool Disabled;
    public PlayerCameraManager CameraOwner { get; internal set; }

    /// <summary>Modify <paramref name="view"/>; return true to stop lower-priority modifiers from running.</summary>
    public abstract bool ModifyCamera(float deltaSeconds, ref CameraView view);
}
