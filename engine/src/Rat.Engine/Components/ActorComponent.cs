using Rat.Objects;

namespace Rat.Framework;

/// <summary>How a component came to exist, which decides whether and how it is saved.</summary>
public enum ComponentCreationMethod
{
    /// <summary>Created in the actor's constructor (CreateDefaultSubobject): always exists; only changed values are saved.</summary>
    Native,
    /// <summary>Added to one placed actor (editor or code): saved with its class and attachment.</summary>
    Instance,
    /// <summary>Created by OnConstruction: rebuilt from the actor's properties, never saved.</summary>
    Construction,
}

public enum EndPlayReason
{
    Destroyed,
    LevelTransition,
    EndPlayInEditor,
    Quit,
}

/// <summary>
/// A reusable piece of actor behaviour without a transform (Unreal's UActorComponent).
/// Lifecycle: OnRegister (joins the world: create render/physics state) → InitializeComponent → BeginPlay →
/// TickComponent... → EndPlay → OnUnregister.
/// </summary>
public partial class ActorComponent : RatObject
{
    public readonly TickFunction PrimaryComponentTick = new();

    [Property(Category = "Activation")] public bool AutoActivate = true;
    [Property(Category = "Tags")] public List<string> ComponentTags = new();

    public ComponentCreationMethod CreationMethod { get; internal set; } = ComponentCreationMethod.Instance;
    public bool IsRegistered { get; private set; }
    public bool IsActive { get; private set; }
    public bool HasBeenInitialized { get; private set; }
    public bool HasBegunPlay { get; private set; }

    public Actor Owner => Outer as Actor;
    public World World => Owner?.World;

    public virtual void OnRegister() { }
    public virtual void OnUnregister() { }
    public virtual void InitializeComponent() { }
    public virtual void UninitializeComponent() { }
    public virtual void BeginPlay() { }
    public virtual void EndPlay(EndPlayReason reason) { }
    public virtual void TickComponent(float deltaSeconds) { }
    protected virtual void OnActivated() { }
    protected virtual void OnDeactivated() { }

    public bool ComponentHasTag(string tag) => ComponentTags != null && ComponentTags.Contains(tag);

    public void Activate()
    {
        if (IsActive) return;
        IsActive = true;
        if (HasBegunPlay) PrimaryComponentTick.SetTickEnabled(PrimaryComponentTick.CanEverTick);
        OnActivated();
    }

    public void Deactivate()
    {
        if (!IsActive) return;
        IsActive = false;
        PrimaryComponentTick.SetTickEnabled(false);
        OnDeactivated();
    }

    public void SetComponentTickEnabled(bool enabled) => PrimaryComponentTick.SetTickEnabled(enabled);

    /// <summary>Removes the component from its actor (a root component can only go with its actor).</summary>
    public void DestroyComponent() => Owner?.RemoveComponent(this);

    // ---- driven by Actor ----

    internal void RegisterComponent()
    {
        if (IsRegistered || World == null) return;
        IsRegistered = true;
        OnRegister();
        if (AutoActivate) Activate();
    }

    internal void UnregisterComponent()
    {
        if (!IsRegistered) return;
        OnUnregister();
        IsRegistered = false;
    }

    internal void DoInitialize()
    {
        if (HasBeenInitialized) return;
        HasBeenInitialized = true;
        InitializeComponent();
    }

    internal void DoBeginPlay()
    {
        if (HasBegunPlay) return;
        HasBegunPlay = true;
        if (PrimaryComponentTick.CanEverTick)
        {
            World.Ticks.Register(PrimaryComponentTick, TickComponent, $"{Owner?.Name}.{Name}");
            if (!IsActive) PrimaryComponentTick.SetTickEnabled(false);
        }
        BeginPlay();
    }

    internal void DoEndPlay(EndPlayReason reason)
    {
        if (!HasBegunPlay) return;
        EndPlay(reason);
        World?.Ticks.Unregister(PrimaryComponentTick);
        World?.TimerManager.ClearAllTimersFor(this);
        HasBegunPlay = false;
    }

    internal void DoUninitialize()
    {
        if (!HasBeenInitialized) return;
        UninitializeComponent();
        HasBeenInitialized = false;
    }

    internal void MarkDestroyed() => IsPendingKill = true;
}
