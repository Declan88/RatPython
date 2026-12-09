using System.Numerics;
using Rat.Audio;
using Rat.Framework;
using Rat.Net;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// The player rat: the Python game's hull (0.4 m radius, 1.566 m tall), speeds (walk 4, sprint 8 m/s) and 47 degree
/// walkable slope, with ladders, and 100 health. Dying freezes the body where it fell and drops the view to the
/// floor in third person until the game mode respawns the player (app.py's begin_death/end_death). Meshes and
/// weapons arrive with the animation and weapon ports.
/// </summary>
public partial class RatCharacter : Character
{
    public const float Height = 1.39225f * 9f / 8f;
    /// <summary>Seconds the view takes to sink after dying, and how far above the hull's center it stops (app.py).</summary>
    const float DeathViewDropTime = 0.5f, DeathViewHeight = 0.25f;

    /// <summary>Played at the feet on every spawn.</summary>
    [Property(Category = "Sound")] public string SpawnSound = "audio/player/noisy-multimedia-fx-chippy-hit.wav";
    /// <summary>The file is quiet (peaks at half scale): about +9 dB, soft-clipped.</summary>
    [Property(Category = "Sound", Min = 0)] public float SpawnSoundGain = 3f;
    [Property(Category = "Sound")] public SoundAttenuation SpawnSoundAttenuation = new(4f, 15f);

    [Property(Category = "Health", Min = 1)] public float MaxHealth = 100f;
    [Property(Category = "Health", Replicated = true, Transient = true)] public float Health = 100f;
    /// <summary>Health at or below this share of the maximum shows as low (the health bar turns red).</summary>
    [Property(Category = "Health", Min = 0, Max = 1)] public float LowHealthFraction = 0.3f;
    /// <summary>The name over a rat no player owns (the test dummy's); players show their own.</summary>
    [Property(Replicated = true, Transient = true)] public string NameTag = "";

    // The hitboxes shots test against (remote_player.py): the body from the feet to the eyes, and the head where
    // the rat's head mesh sits (a little generous), turned with the rat. Off while dead.
    public static readonly Vector3 BodyHalfExtents = new(0.4f, 1.39225f / 2f, 0.4f);
    public static readonly Vector3 HeadHalfExtents = new(0.20f, 0.22f, 0.34f);
    /// <summary>Head box center above the feet, and forward.</summary>
    public const float HeadHeight = 1.42f, HeadForward = 0.09f;

    public RatCharacterMovement RatMovement => (RatCharacterMovement)CharacterMovement;
    public SpringArmComponent CameraBoom { get; }
    public BoxComponent BodyHitbox { get; }
    public BoxComponent HeadHitbox { get; }
    public WeaponInventoryComponent Inventory { get; }
    /// <summary>The body, animated, with the gun in hand (a shadow only, for your own in first person).</summary>
    public RatPlayerModel PlayerModel { get; }
    /// <summary>The first-person arms and gun (only shown for a locally controlled rat).</summary>
    public RatViewModel ViewModel { get; }
    public RatWeapon Weapon => Inventory.Current;

    int _firePresses, _altPresses;
    bool _fireHeld, _altHeld;

    /// <summary>Viewing from behind (dead players watch their body, emotes are watched from outside; V toggles it for
    /// checking animation).</summary>
    public bool ThirdPerson;
    public bool IsDead { get; private set; }
    public bool IsLowHealth => Health <= MaxHealth * LowHealthFraction;
    /// <summary>The hit that killed this rat (its damage type picks gibs or a dissolve).</summary>
    public DamageEvent DeathEvent { get; private set; }
    double _deathTime;

    /// <summary>Health changed (amount: negative for damage, positive for healing).</summary>
    public event Action<RatCharacter, float> HealthChanged;
    public event Action<RatCharacter> Died;
    /// <summary>How fast it was moving when it died (its gibs carry some of it).</summary>
    public Vector3 DeathVelocity { get; private set; }
    /// <summary>A hit that cost health: how much, and where it came from (the shooter, or back along the blast; null:
    /// nowhere in particular), for the damage direction indicator. Raised on the rat's own machine.</summary>
    public event Action<RatCharacter, float, Vector3?> Damaged;

    public RatCharacter()
    {
        Capsule.SetCapsuleSize(0.4f, Height / 2f);
        CameraBoom = CreateDefaultSubobject<SpringArmComponent>("CameraBoom");
        CameraBoom.SetupAttachment(Capsule);
        BodyHitbox = CreateDefaultSubobject<BoxComponent>("BodyHitbox");
        BodyHitbox.SetupAttachment(Capsule);
        BodyHitbox.BoxExtent = BodyHalfExtents;
        BodyHitbox.RelativeLocation = new Vector3(0, BodyHalfExtents.Y - Height / 2f, 0);
        BodyHitbox.CollisionProfile = RatCollision.HitboxProfile;
        HeadHitbox = CreateDefaultSubobject<BoxComponent>("HeadHitbox");
        HeadHitbox.SetupAttachment(Capsule);
        HeadHitbox.BoxExtent = HeadHalfExtents;
        HeadHitbox.RelativeLocation = new Vector3(0, HeadHeight - Height / 2f, -HeadForward);   // the rat faces -Z
        HeadHitbox.CollisionProfile = RatCollision.HeadProfile;
        Inventory = CreateDefaultSubobject<WeaponInventoryComponent>("Inventory");
        PlayerModel = CreateDefaultSubobject<RatPlayerModel>("Mesh");
        PlayerModel.SetupAttachment(Capsule);
        ViewModel = CreateDefaultSubobject<RatViewModel>("ViewModel");
        var m = CharacterMovement;
        m.WalkSpeed = 4f;
        m.SprintSpeed = 8f;
        m.MaxSlopeDegrees = 47f;   // a hair past Source's 45.57: the torus scene's stair ramp is ~46.3
    }

    protected override CharacterMovementComponent CreateMovementComponent() =>
        CreateDefaultSubobject<RatCharacterMovement>("CharacterMovement");

    /// <summary>
    /// RatWar's controls (bindings.py): Move* axes (WASD, left stick), Look axes (mouse, right stick), and
    /// held Jump (Space, A), Crouch (Ctrl / Cmd on a Mac, B) and Sprint (Shift, left stick click).
    /// </summary>
    public override void SetupPlayerInputComponent(InputComponent input, PlayerInput mappings)
    {
        if (mappings != null) RatInputMappings.AddDefaults(mappings);
        input.BindAxis("MoveForward", v => { if (!IsDead) AddMovementInput(ControlRotation.YawOnly.Forward, v); });
        input.BindAxis("MoveRight", v => { if (!IsDead) AddMovementInput(Vector3.Transform(Vector3.UnitX, ControlRotation.YawOnly.ToQuaternion()), v); });
        input.BindAxis("Turn", v => AddControllerYawInput(-v * LookScale));
        input.BindAxis("LookUp", v => AddControllerPitchInput(v * LookScale));
        input.BindAxis("TurnRate", v => AddControllerYawInput(-v * LookScale * (World?.DeltaSeconds ?? 0)));
        input.BindAxis("LookUpRate", v => AddControllerPitchInput(v * LookScale * (World?.DeltaSeconds ?? 0)));
        input.BindAction("Jump", InputEventKind.Pressed, () => { if (!IsDead) Jump(); });
        input.BindAction("Jump", InputEventKind.Released, StopJumping);
        input.BindAction("Crouch", InputEventKind.Pressed, () => { if (!IsDead) Crouch(true); });
        input.BindAction("Crouch", InputEventKind.Released, () => Crouch(false));
        input.BindAction("Sprint", InputEventKind.Pressed, () => { if (!IsDead) Sprint(true); });
        input.BindAction("Sprint", InputEventKind.Released, () => Sprint(false));
        input.BindAction("ToggleThirdPerson", InputEventKind.Pressed, () => ThirdPerson = !ThirdPerson);
        input.BindAction("Fire", InputEventKind.Pressed, () => { _firePresses++; _fireHeld = true; });
        input.BindAction("Fire", InputEventKind.Released, () => _fireHeld = false);
        input.BindAction("AltFire", InputEventKind.Pressed, () => { _altPresses++; _altHeld = true; });
        input.BindAction("AltFire", InputEventKind.Released, () => _altHeld = false);
        input.BindAction("Reload", InputEventKind.Pressed, () => { if (!IsDead) Weapon?.StartReload(); });
        input.BindAction("NextWeapon", InputEventKind.Pressed, () => SwitchWeapon(+1));
        input.BindAction("PrevWeapon", InputEventKind.Pressed, () => SwitchWeapon(-1));
        for (int slot = 0; slot < 9; slot++)
        {
            int index = slot;
            input.BindAction($"Slot{slot + 1}", InputEventKind.Pressed, () => { if (!IsDead && index < Inventory.Count) SelectWeapon(index); });
        }
        // Development keys from app.py: H hurts, J heals (10 health).
        input.BindAction("DebugHurt", InputEventKind.Pressed, () => GameplayStatics.ApplyDamage(this, 10f, new DamageEvent(BulletDamage.StaticClass), Controller, this));
        input.BindAction("DebugHeal", InputEventKind.Pressed, () => Heal(10f));
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        if (HasAuthority) Health = MaxHealth;   // a client's copy has the host's
        PlayerModel.EmoteEnded += OnEmoteEnded;
        Inventory.WeaponAdded += OnWeaponAdded;
        CharacterMovement.Footstep += FootstepSounds.Play;   // ours, and (replayed by movement) everyone else's
        PlayerModel.StartSpawnEffect();
        GameplayStatics.PlaySoundAtLocation(World, SpawnSound, ActorLocation + new Vector3(0, 0.5f - Height / 2, 0),
            new SoundParams { Gain = SpawnSoundGain, Attenuation = SpawnSoundAttenuation });
    }

    /// <summary>Holding the aim button (the alt fire's, on a weapon without an alt fire) in first person while alive.</summary>
    public bool WantsToAim => _altHeld && !IsDead && !ThirdPerson && Weapon is { AltFire: null };

    /// <summary>Look speed scales with the field of view, so a zoomed scope turns as finely as it sees.</summary>
    float LookScale => (Controller as PlayerController)?.PlayerCameraManager is { } pcm && pcm.DefaultFOV > 0
        ? pcm.CameraCache.FieldOfView / pcm.DefaultFOV : 1f;

    /// <summary>Trigger presses since the weapon last asked, and whether it is held now (the weapon fires them).</summary>
    public (int Presses, bool Held) ConsumeTrigger(bool alt)
    {
        if (alt)
        {
            var a = (_altPresses, _altHeld);
            _altPresses = 0;
            return a;
        }
        var p = (_firePresses, _fireHeld);
        _firePresses = 0;
        return p;
    }

    /// <summary>The next (+1) or previous (-1) weapon, wrapping.</summary>
    public void SwitchWeapon(int direction)
    {
        if (!IsDead && Inventory.Count > 1) SelectWeapon(Inventory.CurrentIndex + direction);
    }

    static readonly Rpc<RatCharacter, int> ServerSelectWeaponRpc = new(nameof(ServerSelectWeaponRpc), RpcKind.Server, (rat, index) =>
    {
        if (!rat.IsDead) rat.Inventory.Select(index);
    });

    /// <summary>Takes out the weapon in slot <paramref name="index"/> (wrapping): at once here, and on the host,
    /// which shows everyone else.</summary>
    public void SelectWeapon(int index)
    {
        if (Inventory.Count == 0) return;
        Inventory.Select(index);
        if (!HasAuthority) ServerSelectWeaponRpc.Call(this, Inventory.CurrentIndex);
    }

    /// <summary>Loses health; at zero the rat dies, credited to <paramref name="instigator"/>. Authority only.</summary>
    public override float TakeDamage(float amount, DamageEvent damageEvent, Controller instigator, Actor causer)
    {
        if (!HasAuthority || IsDead || amount <= 0) return 0;
        amount = base.TakeDamage(amount, damageEvent, instigator, causer);
        if (amount <= 0) return 0;
        float before = Health;
        Health = MathF.Max(0f, Health - amount);
        HealthChanged?.Invoke(this, Health - before);
        // Where it came from, worked out here: a client doesn't have the other players' controllers.
        Vector3? source = instigator?.Pawn is { } p && p != this ? p.ActorLocation
            : damageEvent.Direction != Vector3.Zero ? ActorLocation - damageEvent.Direction : null;
        ClientDamagedRpc.Call(this, before - Health, source ?? Vector3.Zero, source.HasValue);
        if (Health <= 0f) Die(instigator, damageEvent, causer);
        return before - Health;
    }

    static readonly Rpc<RatCharacter, float, Vector3, bool> ClientDamagedRpc = new(nameof(ClientDamagedRpc), RpcKind.Client,
        (rat, amount, source, hasSource) => rat.Damaged?.Invoke(rat, amount, hasSource ? source : null));

    /// <summary>Restores health up to the maximum (not once dead). Authority only.</summary>
    public void Heal(float amount)
    {
        if (!HasAuthority || IsDead || amount <= 0) return;
        float before = Health;
        Health = MathF.Min(MaxHealth, Health + amount);
        if (Health != before) HealthChanged?.Invoke(this, Health - before);
    }

    /// <summary>
    /// Dies (authority): <see cref="PlayDeath"/> here and on every client, then the game mode scores it and
    /// schedules the respawn.
    /// </summary>
    public virtual void Die(Controller killer, in DamageEvent damageEvent, Actor causer)
    {
        if (IsDead || !HasAuthority) return;
        var velocity = CharacterMovement.Velocity;
        PlayDeath(damageEvent, velocity);
        MulticastDiedRpc.Call(this, new NetDeath(damageEvent, velocity));
        (World?.AuthGameMode as RatGameMode)?.Killed(killer, Controller, this, damageEvent, causer);
    }

    static readonly Rpc<RatCharacter, NetDeath> MulticastDiedRpc = new(nameof(MulticastDiedRpc), RpcKind.Multicast, (rat, death) =>
    {
        if (!rat.IsDead) rat.PlayDeath(death.ToDamageEvent(), death.Velocity);
    });

    /// <summary>A death as it travels: what killed the rat (its damage type picks gibs or a dissolve, the direction
    /// throws the gibs) and how fast it was going.</summary>
    struct NetDeath : INetSerializable
    {
        string _type, _bone;
        Vector3 _location, _direction;
        bool _hasLocation;
        public Vector3 Velocity;

        public NetDeath(in DamageEvent e, Vector3 velocity)
        {
            _type = e.DamageTypeClass.Class?.Name ?? "";
            _bone = e.HitBone ?? "";
            _hasLocation = e.HitLocation.HasValue;
            _location = e.HitLocation ?? Vector3.Zero;
            _direction = e.Direction;
            Velocity = velocity;
        }

        public readonly DamageEvent ToDamageEvent() =>
            new(RatClasses.Find(_type ?? "") is { } c && c.IsChildOf(DamageType.StaticClass) ? c : null)
            {
                HitLocation = _hasLocation ? _location : null,
                Direction = _direction,
                HitBone = string.IsNullOrEmpty(_bone) ? null : _bone,
            };

        public readonly void NetWrite(NetWriter w)
        {
            w.WriteString(_type);
            w.WriteString(_bone);
            w.WriteBool(_hasLocation);
            w.WriteVector3(_location);
            w.WriteVector3(_direction);
            w.WriteVector3(Velocity);
        }

        public void NetRead(NetReader r)
        {
            _type = r.ReadString();
            _bone = r.ReadString();
            _hasLocation = r.ReadBool();
            _location = r.ReadVector3();
            _direction = r.ReadVector3();
            Velocity = r.ReadVector3();
        }
    }

    /// <summary>
    /// The death as everyone sees it: the body stops where it is (no sliding on with the momentum it died with), takes
    /// no more damage, and the view drops to the floor in third person; <see cref="Died"/> brings the gibs or dissolve.
    /// </summary>
    void PlayDeath(in DamageEvent damageEvent, Vector3 velocity)
    {
        IsDead = true;
        Health = 0f;
        DeathEvent = damageEvent;
        _deathTime = World?.TimeSeconds ?? 0;
        CanBeDamaged = false;
        DeathVelocity = velocity;
        StopJumping();
        Crouch(false);
        Sprint(false);
        CharacterMovement.Halt();
        _fireHeld = _altHeld = false;
        Weapon?.ResetState();
        // Shots pass through the dead (Python parks their hitboxes under the map).
        foreach (var box in new[] { BodyHitbox, HeadHitbox })
        {
            box.CollisionProfile = "NoCollision";
            box.RecreatePhysicsState();
        }
        PlayerModel.CancelEmote();
        ThirdPerson = true;   // watch the gibs (or the body dissolve) instead of the inside of a hidden head
        Died?.Invoke(this);
        RatEvents.Of(World)?.RaiseDied(this);
    }

    /// <summary>
    /// The eyes: first person at the movement's eye height. Once dead the view sinks toward the floor over half a
    /// second (eased), and third person pulls it back on the camera boom.
    /// </summary>
    public override void GetActorEyesViewPoint(out Vector3 location, out Quaternion rotation)
    {
        base.GetActorEyesViewPoint(out location, out rotation);
        if (IsDead)
        {
            float t = Math.Clamp((float)((World?.TimeSeconds ?? _deathTime) - _deathTime) / DeathViewDropTime, 0f, 1f);
            float ease = t * t * (3f - 2f * t);
            location.Y -= (CharacterMovement.EyeOffset - DeathViewHeight) * ease;
        }
        if (ThirdPerson) location = CameraBoom.GetArmEnd(location, rotation);
    }

    // ------------------------------------------------------------------ emotes

    bool _emoteView;

    /// <summary>Whether the rat could start an emote now: alive and standing still on the ground (momentum would
    /// cancel it a frame or two in).</summary>
    public bool CanEmote
    {
        get
        {
            var v = CharacterMovement.Velocity;
            return !IsDead && CharacterMovement.IsGrounded && v.X * v.X + v.Z * v.Z < 0.01f;
        }
    }

    /// <summary>Plays an emote, watched from behind until it ends (then back to the eyes, unless dying), and shows
    /// it to everyone else.</summary>
    public bool TryEmote(string name)
    {
        if (!CanEmote || !PlayerModel.PlayEmote(name)) return false;
        if (!ThirdPerson) _emoteView = ThirdPerson = true;
        if (!HasAuthority) ServerEmoteRpc.Call(this, name);
        else MulticastEmoteRpc.Call(this, name);
        return true;
    }

    static readonly Rpc<RatCharacter, string> ServerEmoteRpc = new(nameof(ServerEmoteRpc), RpcKind.Server, (rat, name) =>
    {
        if (rat.IsDead || !rat.PlayerModel.PlayEmote(name)) return;
        MulticastEmoteRpc.Call(rat, name);
    });

    /// <summary>Everyone else's copy (the player doing it started it already, and the host in ServerEmote).</summary>
    static readonly Rpc<RatCharacter, string> MulticastEmoteRpc = new(nameof(MulticastEmoteRpc), RpcKind.Multicast, (rat, name) =>
    {
        if (!rat.HasAuthority && !rat.IsLocallyControlled && !rat.IsDead) rat.PlayerModel.PlayEmote(name);
    }) { SkipOwner = true };

    // ------------------------------------------------------------------ replication

    /// <summary>Dead or not (for a late joiner: the death itself came as an RPC), the weapons carried (the host
    /// spawns them) and which one is out.</summary>
    public override void NetSerializeState(NetWriter w)
    {
        base.NetSerializeState(w);
        w.WriteBool(IsDead);
        w.WriteVarUInt((ulong)Inventory.Count);
        foreach (var weapon in Inventory.Weapons) w.WriteActor(weapon);
        w.WriteVarInt(Inventory.CurrentIndex);
    }

    readonly List<RatWeapon> _netWeapons = new();

    public override void NetReceiveState(NetReader r)
    {
        base.NetReceiveState(r);
        bool dead = r.ReadBool();
        _netWeapons.Clear();
        bool complete = true;
        for (int i = 0, n = r.ReadCount(); i < n; i++)
            if (r.TryReadActor(out var a) && a is RatWeapon weapon) _netWeapons.Add(weapon);
            else complete = false;
        int current = (int)r.ReadVarInt();
        if (dead && !IsDead) PlayDeath(DeathEvent, Vector3.Zero);
        if (!complete) return;   // the rest of the weapons haven't arrived: wait for the next state
        // Our own rat picks its weapon itself (the host follows); everyone else's shows the host's pick.
        bool ours = Role == NetRole.AutonomousProxy && Inventory.Count > 0;
        Inventory.Replace(_netWeapons, ours ? Inventory.CurrentIndex : current);
    }

    /// <summary>Loads every carried weapon's first-person and third-person models now, hidden, so the first switch
    /// to one doesn't hitch (the controller calls this on possessing the rat, under the match's loading screen).</summary>
    public void PrimeLoadout()
    {
        foreach (var weapon in Inventory.Weapons) PrimeWeapon(weapon);
    }

    void PrimeWeapon(RatWeapon weapon)
    {
        ViewModel.PrimeWeapon(weapon);
        PlayerModel.PrimeWorldModel(weapon);
    }

    /// <summary>A weapon given mid-match (/give) loads at once, not at its first use.</summary>
    void OnWeaponAdded(RatWeapon weapon)
    {
        if (IsLocallyControlled) PrimeWeapon(weapon);
    }

    void OnEmoteEnded()
    {
        if (_emoteView && !IsDead) ThirdPerson = false;
        _emoteView = false;
    }

    /// <summary>Fell below the level (the Python game's min_height): the same death as /kill, credited to nobody.</summary>
    public override void FellOutOfWorld()
    {
        if (!IsDead && HasAuthority) Die(null, new DamageEvent(OutOfWorldDamage.StaticClass), null);
    }
}

/// <summary>RatWar's default key and pad mappings (Modules/Input/bindings.py).</summary>
public static class RatInputMappings
{
    public static void AddDefaults(PlayerInput m)
    {
        if (m.HasAxis("MoveForward")) return;
        m.AddAxisMapping("MoveForward", "W", 1);
        m.AddAxisMapping("MoveForward", "S", -1);
        m.AddAxisMapping("MoveForward", "Gamepad_LeftY", -1);
        m.AddAxisMapping("MoveRight", "D", 1);
        m.AddAxisMapping("MoveRight", "A", -1);
        m.AddAxisMapping("MoveRight", "Gamepad_LeftX", 1);
        m.AddAxisMapping("Turn", "MouseX", 0.1f);
        m.AddAxisMapping("LookUp", "MouseY", -0.1f);
        m.AddAxisMapping("TurnRate", "Gamepad_RightX", 150f);
        m.AddAxisMapping("LookUpRate", "Gamepad_RightY", -150f);
        m.AddActionMapping("Jump", "Space");
        m.AddActionMapping("Jump", "Gamepad_A");
        if (OperatingSystem.IsMacOS())
        {
            m.AddActionMapping("Crouch", "LGui");
            m.AddActionMapping("Crouch", "RGui");
        }
        else
        {
            m.AddActionMapping("Crouch", "LCtrl");
            m.AddActionMapping("Crouch", "RCtrl");
        }
        m.AddActionMapping("Crouch", "Gamepad_B");
        m.AddActionMapping("Sprint", "LShift");
        m.AddActionMapping("Sprint", "RShift");
        m.AddActionMapping("Sprint", "Gamepad_LeftStick");
        m.AddActionMapping("ToggleThirdPerson", "V");
        m.AddActionMapping("Fire", "MouseLeft");
        m.AddActionMapping("Fire", "Gamepad_RightTrigger");
        m.AddActionMapping("AltFire", "MouseRight");
        m.AddActionMapping("AltFire", "Q");   // for a laptop's touchpad
        m.AddActionMapping("AltFire", "Gamepad_LeftTrigger");
        m.AddActionMapping("Reload", "R");
        m.AddActionMapping("Reload", "Gamepad_X");
        m.AddActionMapping("NextWeapon", "MouseWheelDown");
        m.AddActionMapping("NextWeapon", "Gamepad_Y");
        m.AddActionMapping("NextWeapon", "Gamepad_RightShoulder");
        m.AddActionMapping("NextWeapon", "Gamepad_DpadRight");
        m.AddActionMapping("PrevWeapon", "MouseWheelUp");
        m.AddActionMapping("PrevWeapon", "Gamepad_LeftShoulder");
        m.AddActionMapping("PrevWeapon", "Gamepad_DpadLeft");
        for (int slot = 1; slot <= 9; slot++) m.AddActionMapping($"Slot{slot}", $"D{slot}");
        m.AddActionMapping("EmoteWheel", "B");
        m.AddActionMapping("EmoteWheel", "Gamepad_DpadDown");
        m.AddActionMapping("Chat", "Return");
        m.AddActionMapping("Chat", "KpEnter");
        m.AddActionMapping("ChatCommand", "Slash");
        m.AddActionMapping("ChatCommand", "KpDivide");
        m.AddActionMapping("Pause", "Escape");
        m.AddActionMapping("Pause", "Gamepad_Start");
        m.AddActionMapping("Scoreboard", "Tab");
        m.AddActionMapping("Scoreboard", "Gamepad_Back");
        m.AddActionMapping("DebugHurt", "H");
        m.AddActionMapping("DebugHeal", "J");
    }
}
