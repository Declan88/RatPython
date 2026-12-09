using System.Numerics;
using Rat.Animation;
using Rat.Framework;
using Rat.Graphics;

namespace Rat.Game;

/// <summary>
/// The rat's body (player_model.py), animated by a small state machine over the shared rat skeleton:
///
/// - Locomotion: a speed x direction blend space (idle, walk in 8 directions, run), phases shared so feet stay in step.
///   Speed is low-passed, sprinting eases between the walk and run rings, and the move direction's angle eases, so
///   key presses sweep the blend instead of popping.
/// - Crouch: its own blend space (the held pose, then the 8-way crouch walk). Jump: the takeoff clip, held while
///   airborne (a fall needs 0.2 s off the ground to count, so a wall-pinned ground trace flicker doesn't pop it).
/// - Emote: a looping full-body clip until the rat moves, jumps, acts with its weapon or dies.
/// - The held weapon's pose layered over the upper body in component space (HL2's walk-aiming weightlist), with the
///   weapon's per-joint corrections; the spine, arms and head bend toward the look pitch, levelled so the head faces
///   straight ahead at pitch 0 whatever the pose does.
///
/// It also places the weapon's world model in the right hand each frame and plays the spawn effect.
/// </summary>
public partial class RatPlayerModel : SkeletalMeshComponent
{
    public const string RatModel = "models/rat.glb";
    public const string TintMaskPath = "textures/rat/rat_d_c.png";
    public const string EmotesFile = "animations/emotes/emotes.glb";
    /// <summary>Most rat clips were exported at 24 fps though authored at 30: their key times are 1.25x too long.</summary>
    public const float AnimTimeScale = 24f / 30f;

    const float SprintEase = 0.15f, DirectionEase = 0.15f, SpeedEase = 0.1f, RootOffsetEase = 0.04f, AimEase = 0.05f;
    const float JumpConfirm = 0.2f, NoInputConfirm = 0.1f;
    const float StateBlend = 0.25f, CrouchBlend = 0.1f, MovingOffsetBlend = 0.25f;
    public const float SpawnSeconds = 1.1f, SpawnHeight = 1.75f;
    public static readonly Vector3 SpawnColor = new(0.25f, 0.65f, 1.8f);

    const string RifleDir = "animations/poses/rifle";
    /// <summary>(file, clip name, needs the 24 to 30 fps fix); each file's pose is its "New" clip.</summary>
    static readonly (string File, string Clip, bool FixFps)[] RiflePoses =
    [
        ("rifleidle.glb", "rifle_idle", true),
        ("riflewalkn.glb", "rifle_walk", false),
        ("riflewalks.glb", "rifle_walk_s", false),
        ("riflewalke.glb", "rifle_walk_e", false),
        ("riflewalkw.glb", "rifle_walk_w", true),
        ("riflewalkne.glb", "rifle_walk_ne", true),
        ("riflewalknw.glb", "rifle_walk_nw", true),
        ("riflewalkse.glb", "rifle_walk_se", true),
        ("riflewalksw.glb", "rifle_walk_sw", true),
        ("riflerunn.glb", "rifle_run", false),
        ("riflejump.glb", "rifle_jump", false),
        ("riflecrouch.glb", "rifle_crouch", false),
    ];
    const string CrouchWalkFile = "animations/poses/crouchdirs.glb";
    static readonly string[] Directions = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    /// <summary>Source's velwalk/velrun (90/220 units a second) as the speed rings.</summary>
    static readonly BlendSpace Locomotion = new(
        [("idle", "rifle_idle", 0f), ("walk", "rifle_walk", 90f * 0.0254f), ("run", "rifle_run", 220f * 0.0254f)],
        new() { ["walk"] = DirectionalClips("rifle_walk") });
    /// <summary>The held crouch pose when still, the crouch walk once moving (crouched top speed is about 1.4 m/s).</summary>
    static readonly BlendSpace Crouching = new(
        [("crouch_idle", "rifle_crouch", 0f), ("crouch_walk", "crouch_walk", 0.4f)],
        new() { ["crouch_walk"] = DirectionalClips("crouch_walk") });
    const string JumpClip = "rifle_jump";

    /// <summary>Metres the body moves while a clip plays (model frame): the crouch pose holds its feet 0.15 m higher
    /// than the rest of the set.</summary>
    static readonly Dictionary<string, Vector3> RootOffsets = new() { ["rifle_crouch"] = new(0, 0.140f - 0.290f, 0) };

    /// <summary>How the look pitch bends the body: {joint: (reach, limit degrees)}, reach being how much of the look
    /// the body has turned by past that joint. The lower spine hardly moves, the chest carries the lean, then the
    /// arms (from the clavicles) and the neck and head finish it on their own.</summary>
    static readonly (string Joint, float Reach, float Limit)[] AimPitchJoints =
    [
        ("ValveBiped.Bip01_Spine", 0.05f, 4f),
        ("ValveBiped.Bip01_Spine1", 0.1f, 4f),
        ("ValveBiped.Bip01_Spine2", 0.15f, 5f),
        ("ValveBiped.Bip01_Spine4", 0.55f, 25f),
        ("ValveBiped.Bip01_R_Clavicle", 1f, 40f),
        ("ValveBiped.Bip01_L_Clavicle", 1f, 40f),
        ("ValveBiped.Bip01_Neck1", 0.75f, 30f),
        ("ValveBiped.Bip01_Head1", 1f, 40f),
    ];
    public const string AimLevelJoint = "ValveBiped.Bip01_Head1";

    /// <summary>How a held weapon's pose layers over the locomotion: HL2's "weights_layer_walk_aiming" (the hips and
    /// spine ease in, chest, arms and head fully, legs not at all; unlisted joints take their nearest listed
    /// ancestor's weight).</summary>
    internal static readonly Dictionary<string, float> WeaponPoseWeights = new()
    {
        ["ValveBiped.Bip01_Pelvis"] = 0.1f,
        ["ValveBiped.Bip01_Spine"] = 0.2f,
        ["ValveBiped.Bip01_Spine1"] = 0.4f,
        ["ValveBiped.Bip01_Spine2"] = 0.6f,
        ["ValveBiped.Bip01_Spine4"] = 1f,
        ["ValveBiped.Bip01_L_Thigh"] = 0f,
        ["ValveBiped.Bip01_R_Thigh"] = 0f,
    };

    static Dictionary<string, string> DirectionalClips(string forward) =>
        Directions.ToDictionary(d => d, d => d == "N" ? forward : $"{forward}_{d.ToLowerInvariant()}");

    enum TopState { Locomotion, Jump, Crouch, Emote }

    TopState _top = TopState.Locomotion;
    string _emote;
    float _sprintBlend, _smoothedSpeed, _airborneFor, _noInputFor, _aimPitch, _movingBlend;
    float? _direction;
    Vector3 _rootOffset;
    bool _justJumped;
    readonly List<(AnimationClip, float)> _weights = new();
    float[] _weaponWeights;
    (int Index, float Reach, float Limit, int Ancestor)[] _aimJoints = [];
    readonly Dictionary<int, float> _aimReached = new();
    (int Index, Vector3 Axis, float RestElevation, int[] Chain)? _aimLevel;
    readonly Dictionary<AnimationClip, Quaternion[]> _clipLevels = new();
    Quaternion _rootRotation = Quaternion.Identity;

    // The held weapon.
    RatWeapon _weapon;
    int _weaponAction = -1;
    AnimationClip _holdPose;
    Dictionary<int, Quaternion> _holdStill = new(), _holdMoving = new();
    readonly Dictionary<RatWeapon, ModelComponent> _worldModels = new();
    ModelComponent _worldModel;
    float _spawnElapsed = -1;

    /// <summary>Emote clip names on the rat skeleton (the emote wheel's catalogue).</summary>
    public IReadOnlyList<string> Emotes { get; private set; } = [];
    public bool IsEmoting => _top == TopState.Emote;
    public RatCharacter Character => Owner as RatCharacter;

    public RatPlayerModel()
    {
        Model = RatModel;
        TintMask = TintMaskPath;
        SpecularOverride = 0f;   // flat shading
    }

    protected override void OnModelLoaded()
    {
        base.OnModelLoaded();
        if (Skeleton is not { } skeleton || Animation == null) return;
        foreach (var (file, clip, fix) in RiflePoses)
            LoadClips($"{RifleDir}/{file}", new Dictionary<string, string> { ["New"] = clip }, fix ? AnimTimeScale : 1f);
        LoadClips(CrouchWalkFile, Directions.ToDictionary(d => $"a_Crouch_walk{d}Action", d => d == "N" ? "crouch_walk" : $"crouch_walk_{d.ToLowerInvariant()}"), AnimTimeScale);
        Emotes = LoadClips(EmotesFile);
        Matrix4x4.Decompose(skeleton.RootTransform, out _, out _rootRotation, out _);

        _weaponWeights = skeleton.SubtreeWeights(WeaponPoseWeights);
        var listed = AimPitchJoints.Select(a => (Index: skeleton.IndexOf(a.Joint), a.Reach, a.Limit)).Where(a => a.Index >= 0)
            .ToDictionary(a => a.Index, a => (a.Reach, a.Limit));
        int ListedAncestor(int i)
        {
            for (int j = skeleton.Joints[i].Parent; j >= 0; j = skeleton.Joints[j].Parent)
                if (listed.ContainsKey(j)) return j;
            return -1;
        }
        // Joints are stored parents first.
        _aimJoints = listed.Keys.Order().Select(i => (i, listed[i].Reach, listed[i].Limit, ListedAncestor(i))).ToArray();
        int level = skeleton.IndexOf(AimLevelJoint);
        if (level >= 0 && _aimJoints.Length > 0)
        {
            var chain = new List<int>();
            for (int j = level; j >= 0; j = skeleton.Joints[j].Parent) chain.Insert(0, j);
            var rest = ChainRotation(skeleton.BindPose(), chain);
            // The joint's own axis that points the model's way (+Z) at rest is its facing.
            Vector3[] axes = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
            var axis = axes.MaxBy(v => Vector3.Transform(v, rest).Z);
            _aimLevel = (level, axis, Elevation(Vector3.Transform(axis, rest)), chain.ToArray());
        }
        Animation.Base.SetBlend(Weights(Locomotion, 0, null), restart: true);
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        if (Character is { } rat) rat.CharacterMovement.Jumped += OnJumped;
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (Character is { } rat) rat.CharacterMovement.Jumped -= OnJumped;
        base.EndPlay(reason);
    }

    void OnJumped(CharacterMovementComponent _) => _justJumped = true;

    public override void TickComponent(float deltaSeconds)
    {
        if (Animation != null && Character is { } rat) Drive(rat, deltaSeconds);
        base.TickComponent(deltaSeconds);   // advances the animation
        PlaceWorldModel();
    }

    // ------------------------------------------------------------------ the state machine

    void Drive(RatCharacter rat, float dt)
    {
        var movement = rat.CharacterMovement;
        var v = movement.Velocity;
        float speed = new Vector2(v.X, v.Z).Length();
        var forward = Vector3.Transform(-Vector3.UnitZ, rat.ActorRotation);
        forward = Vector3.Normalize(new Vector3(forward.X, 0, forward.Z) + new Vector3(0, 0, 1e-6f));
        Vector3? move = rat.IsLocallyControlled ? rat.LastMovementInput : null;
        rat.GetActorEyesViewPoint(out _, out var eyes);
        float pitch = MathF.Asin(Math.Clamp(Vector3.Transform(-Vector3.UnitZ, eyes).Y, -1f, 1f)) * 180f / MathF.PI;
        bool justJumped = _justJumped;
        _justJumped = false;

        ApplyLook(rat);
        UpdateWeapon(rat.IsDead ? null : rat.Weapon, out bool weaponActed);
        if (rat.IsDead) CancelEmote();

        // The root offset eases toward the clips set last frame (moving with their crossfade, not ahead of it).
        _rootOffset += (TargetRootOffset() - _rootOffset) * (1f - MathF.Exp(-dt / RootOffsetEase));
        RelativeRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);   // the rig faces +Z, the rat -Z
        RelativeLocation = new Vector3(0, Lift - movement.CurrentHeight * 0.5f, 0) + Vector3.Transform(_rootOffset, RelativeRotation);
        // Your own body is only a shadow while you look out of its eyes.
        SetBodyVisibleInColor(!(rat.IsLocallyControlled && !rat.ThirdPerson));
        UpdateSpawnEffect(dt, rat.ActorLocation.Y - movement.CurrentHeight * 0.5f);

        _smoothedSpeed += (speed - _smoothedSpeed) * MathF.Min(1f, dt / SpeedEase);
        float effective = EffectiveSpeed(_smoothedSpeed, dt, movement.IsSprinting);
        bool hasInput = move is { } m && ConfirmedInput(m, dt);
        float? angle = SmoothedDirection(move, hasInput, forward, dt);
        UpdateRotationOffsets(pitch, speed, dt);

        bool enteringLocomotion = false;
        float entryBlend = StateBlend;
        if (_top == TopState.Emote)
        {
            if (justJumped || !movement.IsGrounded || weaponActed || hasInput)
            {
                CancelEmote();
                enteringLocomotion = true;
            }
            else return;
        }

        bool airborne = ConfirmedAirborne(movement.IsGrounded, dt);
        if ((justJumped || airborne) && _top != TopState.Jump)
        {
            _top = TopState.Jump;
            var clip = Animation.Clip(JumpClip);
            if (clip != null && Animation.Base.Clip != clip) Animation.Play(clip, StateBlend, loop: false, restart: true);
        }
        else if (movement.IsGrounded && _top == TopState.Jump)
        {
            _top = TopState.Locomotion;
            enteringLocomotion = true;
        }
        if (_top == TopState.Jump) return;

        if (rat.IsCrouched && _top != TopState.Crouch)
        {
            _top = TopState.Crouch;
            Animation.BeginTransition(CrouchBlend);
            Animation.Base.SetBlend(Weights(Crouching, effective, angle), restart: true);
            return;
        }
        if (!rat.IsCrouched && _top == TopState.Crouch)
        {
            _top = TopState.Locomotion;
            enteringLocomotion = true;
            entryBlend = CrouchBlend;
        }
        if (_top == TopState.Crouch)
        {
            Animation.Base.SetBlend(Weights(Crouching, effective, angle));
            return;
        }
        if (enteringLocomotion) Animation.BeginTransition(entryBlend);
        Animation.Base.SetBlend(Weights(Locomotion, effective, angle), restart: enteringLocomotion);
    }

    List<(AnimationClip, float)> Weights(BlendSpace space, float speed, float? angle)
    {
        _weights.Clear();
        space.Compute(speed, angle, (name, w) =>
        {
            if (Animation.Clip(name) is { } c) _weights.Add((c, w));
        });
        return _weights;
    }

    /// <summary>Real speed decides idle versus moving; once moving, the sprint key eases the point along the speed
    /// axis between the walk and run rings.</summary>
    float EffectiveSpeed(float speed, float dt, bool sprinting)
    {
        float step = dt / SprintEase;
        _sprintBlend = sprinting ? MathF.Min(1f, _sprintBlend + step) : MathF.Max(0f, _sprintBlend - step);
        float walk = Locomotion.Thresholds[1], run = Locomotion.Thresholds[^1];
        if (speed <= 0 || speed < walk) return speed;
        return walk + _sprintBlend * (run - walk);
    }

    bool ConfirmedInput(Vector3 move, float dt)
    {
        if (move.LengthSquared() > 1e-8f)
        {
            _noInputFor = 0;
            return true;
        }
        _noInputFor += dt;
        return _noInputFor < NoInputConfirm;
    }

    /// <summary>The move direction's angle from the facing (0 forward, +90 strafing right), eased; held while there's
    /// no input so a walk tier fading out keeps its direction.</summary>
    float? SmoothedDirection(Vector3? move, bool hasInput, Vector3 forward, float dt)
    {
        if (move is not { } m)
        {
            _direction = null;
            return null;
        }
        var flat = new Vector3(m.X, 0, m.Z);
        if (!hasInput || flat.LengthSquared() <= 1e-8f) return _direction;
        var right = Vector3.Cross(forward, Vector3.UnitY);
        float target = MathF.Atan2(Vector3.Dot(flat, right), Vector3.Dot(flat, forward)) * 180f / MathF.PI;
        if (_direction is not { } current) return _direction = target;
        float diff = ((target - current + 540f) % 360f) - 180f;
        return _direction = current + diff * MathF.Min(1f, dt / DirectionEase);
    }

    bool ConfirmedAirborne(bool grounded, float dt)
    {
        if (grounded)
        {
            _airborneFor = 0;
            return false;
        }
        _airborneFor += dt;
        return _airborneFor >= JumpConfirm;
    }

    Vector3 TargetRootOffset()
    {
        var offset = Vector3.Zero;
        foreach (var (clip, w) in Animation.Base.Clips)
            if (RootOffsets.TryGetValue(clip.Name, out var o)) offset += o * w;
        return offset;
    }

    // ------------------------------------------------------------------ look

    string _lookHat;
    Vector3? _lookFur;
    bool _lookApplied;

    /// <summary>Wears the player's hat and fur colour (their player state's, so a change from anywhere shows), the
    /// first-person arms too.</summary>
    void ApplyLook(RatCharacter rat)
    {
        var ps = rat.PlayerState as RatPlayerState;
        var hat = ps?.Hat is { Length: > 0 } h ? h : null;
        var fur = ps?.Fur;
        if (_lookApplied && hat == _lookHat && fur == _lookFur) return;
        (_lookApplied, _lookHat, _lookFur) = (true, hat, fur);
        SetHat(hat);
        Tint = fur;
        if (rat.ViewModel != null) rat.ViewModel.Tint = fur;
    }

    // ------------------------------------------------------------------ emotes

    /// <summary>Plays an emote (a clip from the emote file) full-body, looping until cancelled.</summary>
    public bool PlayEmote(string name)
    {
        if (Animation?.Clip(name) is not { } clip) return false;
        _top = TopState.Emote;
        _emote = name;
        Animation.Play(clip, StateBlend, loop: true, restart: true);
        ApplyHoldPose(StateBlend);
        return true;
    }

    public void CancelEmote()
    {
        if (_top != TopState.Emote) return;
        _top = TopState.Locomotion;
        _emote = null;
        Animation.BeginTransition(StateBlend);
        Animation.Base.SetBlend(Weights(Locomotion, 0, null), restart: true);
        ApplyHoldPose(StateBlend);
        EmoteEnded?.Invoke();
    }

    /// <summary>An emote stopped (the rat moved, jumped, acted with its weapon or died).</summary>
    public event Action EmoteEnded;

    public string Emote => _emote;

    // ------------------------------------------------------------------ the held weapon

    void UpdateWeapon(RatWeapon weapon, out bool acted)
    {
        acted = false;
        if (weapon != _weapon)
        {
            _weapon = weapon;
            _weaponAction = weapon?.ActionCount ?? -1;
            _holdPose = null;
            _holdStill = new();
            _holdMoving = new();
            if (weapon != null && weapon.PlayerAnimations.TryGetValue("idle", out var spec))
            {
                _holdPose = WeaponClips.Load(this, spec);
                _holdStill = Offsets(weapon.PlayerUpperRotation, null);
                _holdMoving = Offsets(weapon.PlayerUpperRotation, weapon.PlayerMovingRotation);
            }
            ApplyHoldPose(StateBlend);
            ShowWorldModel(weapon);
            acted = true;
        }
        else if (weapon != null && weapon.ActionCount != _weaponAction)
        {
            _weaponAction = weapon.ActionCount;
            acted = weapon.Action != "idle";
        }
    }

    Dictionary<int, Quaternion> Offsets(Dictionary<string, Vector3> still, Dictionary<string, Vector3> moving)
    {
        var result = new Dictionary<int, Quaternion>();
        foreach (var name in still.Keys.Union(moving?.Keys ?? Enumerable.Empty<string>()))
        {
            int i = Skeleton.IndexOf(name);
            if (i < 0) continue;
            var degrees = still.GetValueOrDefault(name) + (moving?.GetValueOrDefault(name) ?? Vector3.Zero);
            result[i] = Euler(degrees);
        }
        return result;
    }

    /// <summary>XYZ euler degrees as glm builds them (X applied first, then Y, then Z).</summary>
    static Quaternion Euler(Vector3 degrees)
    {
        const float rad = MathF.PI / 180f;
        return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees.Z * rad)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees.Y * rad)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees.X * rad);
    }

    /// <summary>The weapon's hold pose over the upper body (none while emoting: the emote is full-body).</summary>
    void ApplyHoldPose(float blend)
    {
        if (Animation == null) return;
        Animation.BeginTransition(blend);
        if (_holdPose == null || _top == TopState.Emote)
        {
            Animation.Override.Clear();
            Animation.OverrideWeights = null;
            return;
        }
        Animation.Override.Play(_holdPose, loop: true);
        Animation.OverrideWeights = _weaponWeights;
        Animation.OverrideInComponentSpace = true;
    }

    /// <summary>The weapon's pose corrections (eased toward the moving set while moving) with the aim bend on top.</summary>
    void UpdateRotationOffsets(float pitch, float speed, float dt)
    {
        var offsets = Animation.RotationOffsets;
        offsets.Clear();
        bool emoting = _top == TopState.Emote;
        if (!emoting && _weapon != null)
        {
            float target = speed > _weapon.PlayerMovingSpeed ? 1f : 0f;
            float step = dt / MovingOffsetBlend;
            _movingBlend = target > _movingBlend ? MathF.Min(target, _movingBlend + step) : MathF.Max(target, _movingBlend - step);
            foreach (var (i, still) in _holdStill)
                offsets[i] = _movingBlend <= 0 ? still : Quaternion.Slerp(still, _holdMoving.GetValueOrDefault(i, still), _movingBlend);
        }
        if (_aimJoints.Length == 0) return;
        float aimTarget = emoting ? 0f : pitch + LevelCorrection(offsets);
        _aimPitch += (aimTarget - _aimPitch) * (1f - MathF.Exp(-dt / AimEase));
        if (MathF.Abs(_aimPitch) < 0.01f) return;
        // Each joint turns by what brings its listed ancestors' total up to its reach, within its limit. The model
        // faces +Z with +Y up: tilting +Z up is a negative turn about +X.
        _aimReached.Clear();
        foreach (var (index, reach, limit, ancestor) in _aimJoints)
        {
            float before = ancestor >= 0 ? _aimReached.GetValueOrDefault(ancestor) : 0f;
            float turn = Math.Clamp(_aimPitch * reach - before, -limit, limit);
            _aimReached[index] = before + turn;
            if (turn == 0) continue;
            var aim = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -turn * MathF.PI / 180f);
            offsets[index] = offsets.TryGetValue(index, out var pose) ? aim * pose : aim;
        }
    }

    /// <summary>Degrees to bend up by so the level joint (the head) faces as it does at rest: measured from the hold
    /// pose while one sets the head's facing outright, else from the base clips by weight, each turned by the pose
    /// corrections on the joint's chain.</summary>
    float LevelCorrection(Dictionary<int, Quaternion> corrections)
    {
        if (_aimLevel is not { } level) return 0f;
        var turn = Quaternion.Identity;
        foreach (int j in level.Chain)
            if (corrections.TryGetValue(j, out var q)) turn = q * turn;
        float correction = 0, total = 0;
        if (Animation.OverrideWeights != null && _holdPose != null) Add(_holdPose, 1f);
        else
            foreach (var (clip, w) in Animation.Base.Clips) Add(clip, w);
        return total > 0 ? correction / total : 0f;

        void Add(AnimationClip clip, float weight)
        {
            if (weight <= 0) return;
            var rotations = ClipLevel(clip, level.Chain);
            float sum = 0;
            foreach (var r in rotations) sum += Elevation(Vector3.Transform(level.Axis, turn * r));
            correction += (level.RestElevation - sum / rotations.Length) * weight;
            total += weight;
        }
    }

    /// <summary>The level joint's model-space rotation at eight points through <paramref name="clip"/> (cached).</summary>
    Quaternion[] ClipLevel(AnimationClip clip, int[] chain)
    {
        if (_clipLevels.TryGetValue(clip, out var cached)) return cached;
        var pose = new JointPose[Skeleton.Count];
        var result = new Quaternion[8];
        for (int k = 0; k < 8; k++)
        {
            clip.Sample(Skeleton, clip.Duration * k / 8f, pose);
            result[k] = ChainRotation(pose, chain);
        }
        return _clipLevels[clip] = result;
    }

    Quaternion ChainRotation(ReadOnlySpan<JointPose> pose, IReadOnlyList<int> chain)
    {
        var r = _rootRotation;
        foreach (int j in chain) r *= pose[j].R;
        return r;
    }

    static float Elevation(Vector3 d) => MathF.Atan2(d.Y, MathF.Sqrt(d.X * d.X + d.Z * d.Z)) * 180f / MathF.PI;

    // ------------------------------------------------------------------ world model

    /// <summary>Loads a carried weapon's third-person model now, hidden, so taking it out later doesn't (Python's
    /// equip_player(activate=False)).</summary>
    public void PrimeWorldModel(RatWeapon weapon) => WorldModelFor(weapon);

    /// <summary>The weapon's third-person model, made (hidden) the first time.</summary>
    ModelComponent WorldModelFor(RatWeapon weapon)
    {
        if (weapon == null || string.IsNullOrEmpty(weapon.WorldModel)) return null;
        if (_worldModels.TryGetValue(weapon, out var model)) return model;
        var part = Owner.AddComponent<SkeletalMeshComponent>($"WorldModel_{_worldModels.Count}");
        part.Nodes = weapon.WorldModelNodes;
        part.MaterialAlphaModes = weapon.WorldModelAlphaModes;
        part.NodeAlphaModes = weapon.WorldModelNodeAlphaModes;
        part.SpecularOverride = 0f;
        part.Visible = false;
        part.SetComponentTickEnabled(false);
        part.Model = weapon.WorldModel;
        part.EnsureLoaded();
        part.Animation?.Play(part.Skeleton.Clips.Values.FirstOrDefault(), blend: 0f);
        return _worldModels[weapon] = part;
    }

    void ShowWorldModel(RatWeapon weapon)
    {
        if (_worldModel != null) _worldModel.Visible = false;
        _worldModel = WorldModelFor(weapon);
        if (_worldModel == null) return;
        _worldModel.Visible = true;
        _worldModel.SetVisibleInColor(VisibleInColor);
        _worldModel.Spawn = Spawn;
    }

    /// <summary>Seats the world model in the hand joint's frame (its scale dropped) with the weapon's placement.</summary>
    void PlaceWorldModel()
    {
        if (_worldModel == null || _weapon == null) return;
        if (_worldModel is SkeletalMeshComponent s) s.Advance(World?.DeltaSeconds ?? 0f);
        if (JointFrame(_weapon.WorldModelBone) is not { } hand) return;
        var local = Matrix4x4.CreateScale(_weapon.WorldModelScale)
            * Matrix4x4.CreateFromQuaternion(Euler(_weapon.WorldModelRotation))
            * Matrix4x4.CreateTranslation(_weapon.WorldModelPosition);
        _worldModelMatrix = local * hand * ComponentTransform.ToMatrix();
        _worldModel.SetRenderMatrix(_worldModelMatrix);
    }

    Matrix4x4 _worldModelMatrix = Matrix4x4.Identity;

    /// <summary>The world model's muzzle in the world (null without one in hand).</summary>
    public Vector3? WeaponMuzzle(RatWeapon weapon)
    {
        if (weapon != _weapon || _worldModel is not SkeletalMeshComponent gun || string.IsNullOrEmpty(weapon.WorldModelMuzzleBone)) return null;
        return gun.JointWorldPosition(weapon.WorldModelMuzzleBone, default, _worldModelMatrix);
    }

    /// <summary>Shadow-only (your own body in first person) or drawn, with the gun in hand.</summary>
    public void SetBodyVisibleInColor(bool visible)
    {
        if (VisibleInColor == visible) return;
        SetVisibleInColor(visible);
        _worldModel?.SetVisibleInColor(visible);
    }

    /// <summary>Metres the body floats above where the rat stands (a dissolving body drifts upward).</summary>
    public float Lift;

    // ------------------------------------------------------------------ spawn effect

    /// <summary>Builds the body (and the gun in hand) up from the feet behind a climbing glowing line.</summary>
    public void StartSpawnEffect()
    {
        _spawnElapsed = 0;
        Spawn = new SpawnEffect { Amount = 1f, BaseY = ComponentTransform.Location.Y, Height = SpawnHeight, Color = SpawnColor };
        if (_worldModel != null) _worldModel.Spawn = Spawn;
    }

    void UpdateSpawnEffect(float dt, float feetY)
    {
        if (_spawnElapsed < 0 || Spawn == null) return;
        _spawnElapsed += dt;
        if (_spawnElapsed >= SpawnSeconds)
        {
            _spawnElapsed = -1;
            Spawn = null;
            if (_worldModel != null) _worldModel.Spawn = null;
            return;
        }
        Spawn.Amount = 1f - _spawnElapsed / SpawnSeconds;
        Spawn.BaseY = feetY;
    }

    public bool IsSpawning => _spawnElapsed >= 0;
}

/// <summary>
/// A two-axis blend space (speed rings x facing-relative direction): rings sorted by speed, two adjacent ones blended
/// linearly; a ring with directional clips blends the two bracketing its angle (a missing direction falls back to a
/// 45 degree neighbour), otherwise its single clip.
/// </summary>
sealed class BlendSpace
{
    static readonly string[] Directions = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
    readonly (string Name, string Clip, float MinSpeed)[] _rings;
    readonly Dictionary<string, Dictionary<string, string>> _directional;
    public readonly float[] Thresholds;

    public BlendSpace((string, string, float)[] rings, Dictionary<string, Dictionary<string, string>> directional)
    {
        _rings = rings.OrderBy(r => r.Item3).ToArray();
        _directional = directional;
        Thresholds = _rings.Select(r => r.MinSpeed).ToArray();
    }

    public void Compute(float speed, float? angle, Action<string, float> add)
    {
        int n = _rings.Length;
        if (n == 1 || speed <= Thresholds[0]) Ring(0, 1f);
        else
        {
            for (int i = 1; i < n; i++)
                if (speed < Thresholds[i])
                {
                    float span = Thresholds[i] - Thresholds[i - 1];
                    float t = span <= 0 ? 1f : (speed - Thresholds[i - 1]) / span;
                    Ring(i - 1, 1f - t);
                    Ring(i, t);
                    return;
                }
            Ring(n - 1, 1f);
        }

        void Ring(int index, float weight)
        {
            if (weight <= 0) return;
            var ring = _rings[index];
            if (angle is { } a && _directional.TryGetValue(ring.Name, out var map))
            {
                float raw = a / 45f;
                float floor = MathF.Floor(raw);
                int lo = (((int)floor % 8) + 8) % 8, hi = (lo + 1) % 8;
                float frac = raw - floor;
                string loClip = Nearest(map, lo), hiClip = Nearest(map, hi);
                if (loClip == null && hiClip == null) return;
                if (loClip == null || loClip == hiClip) add(hiClip ?? loClip, weight);
                else if (hiClip == null) add(loClip, weight);
                else
                {
                    add(loClip, weight * (1f - frac));
                    add(hiClip, weight * frac);
                }
            }
            else if (ring.Clip != null) add(ring.Clip, weight);
        }
    }

    static string Nearest(Dictionary<string, string> map, int index)
    {
        foreach (int i in new[] { index, (index + 7) % 8, (index + 1) % 8 })
            if (map.TryGetValue(Directions[i], out var clip)) return clip;
        return null;
    }
}
