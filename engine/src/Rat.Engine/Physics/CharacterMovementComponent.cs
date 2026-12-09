using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>What made a footstep event.</summary>
public enum FootstepKind : byte
{
    /// <summary>Walking pace (quieter).</summary>
    Walk,
    /// <summary>Running pace.</summary>
    Run,
    /// <summary>Landing from a fall or jump.</summary>
    Land,
    /// <summary>A custom movement mode's own step (ladder rungs...).</summary>
    Custom,
}

/// <summary>
/// Source-style character movement (a port of the Python game's CharacterController, itself a port of Source's
/// CGameMovement): one velocity for everything, an axis-aligned box hull swept through the world with
/// slide-along-walls clipping, step-up/step-down by trying the move flat and stepped and keeping the better, ground
/// friction and acceleration, air control, jumping, crouching (feet stay planted on the ground, eyes stay put in
/// the air), Source's footstep cadence, and a vertical eye smoothing filter. Runs at the physics scene's fixed
/// 120 Hz tick; the owner's root is moved to an interpolated position every frame.
/// Hull size comes from the owner's <see cref="Character.Capsule"/> (radius = half the box's width, half height).
/// Subclasses add custom modes (ladders) through <see cref="UpdateCustomMovement"/>.
/// </summary>
public partial class CharacterMovementComponent : PawnMovementComponent, IPhysicsTickable
{
    // Source's constants, converted from inches.
    const float GroundTraceDistance = 2f * 0.0254f;
    const float StepMinSpeedStand = 90f * 0.0254f, StepRunSpeedStand = 220f * 0.0254f;
    const float StepMinSpeedCrouch = 60f * 0.0254f, StepRunSpeedCrouch = 80f * 0.0254f;
    const float StepIntervalWalk = 0.4f, StepIntervalRun = 0.3f, StepIntervalCrouchExtra = 0.1f;
    const float MinLandingFallSpeed = 1f;
    const int MaxBumps = 4;
    /// <summary>Gap kept between the hull and anything it stops against, so the next sweep never starts touching.</summary>
    protected const float Skin = 0.004f;
    /// <summary>Flat-vs-stepped tie tolerance (squared meters): keeps last tick's choice inside it, so sweep noise
    /// can't flip the winner every tick (visible as stutter against walls and climbing slopes diagonally).</summary>
    const float StepTieEpsilonSq = 1e-4f;
    const float EyeSmoothTau = 0.05f;

    [Property(Category = "Movement", Min = 0)] public float WalkSpeed = 4f;
    [Property(Category = "Movement", Min = 0)] public float SprintSpeed = 7f;
    [Property(Category = "Movement", Min = 0)] public float GroundAcceleration = 10f;
    [Property(Category = "Movement", Min = 0)] public float AirAcceleration = 10f;
    [Property(Category = "Movement", Min = 0)] public float Friction = 4f;
    [Property(Category = "Movement", Min = 0)] public float StopSpeed = 1f;
    /// <summary>Source's AirAccelerate add-speed cap (30 units/s): how fast strafing may push speed past run speed.</summary>
    [Property(Category = "Movement", Min = 0)] public float AirSpeedCap = 30f * 0.0254f;
    /// <summary>Air steering as a fraction of air acceleration (1 = as snappy as on the ground).</summary>
    [Property(Category = "Movement", Min = 0, Max = 1)] public float AirControl = 0.6f;
    [Property(Category = "Movement", Min = 0)] public float JumpSpeed = 6f;
    [Property(Category = "Movement", Min = 0)] public float StepHeight = 0.5f;
    /// <summary>Ground steeper than this is a wall.</summary>
    [Property(Category = "Movement", Min = 0, Max = 89)] public float MaxSlopeDegrees = 75f;
    [Property(Category = "Movement")] public float GravityScale = 1f;

    [Property(Category = "Crouch", Min = 0.1, Max = 1)] public float CrouchHeightRatio = 0.5f;
    [Property(Category = "Crouch", Min = 0)] public float CrouchSpeedMultiplier = 0.34f;
    [Property(Category = "Crouch", Min = 0)] public float CrouchTransitionTime = 0.25f;
    /// <summary>Eye height above the hull's center when standing / crouched; negative = 0.7/1.8 of the hull height
    /// (the Python game's default).</summary>
    [Property(Category = "Crouch")] public float EyeHeight = -1f, CrouchEyeHeight = -1f;

    // ---- input (set by the character every frame) ----
    public bool WantsToSprint;
    public bool WantsToCrouch;
    /// <summary>Jump held: jumps on the next grounded tick (holding it hops on landing, like Source).</summary>
    public bool WantsToJump;

    // ---- state ----
    Vector3 _position;              // hull center, simulated
    Vector3 _prevPosition, _smoothed;
    Vector3 _lastWritten = new(float.NaN);
    Vector3 _moveInput;
    float _radius = 0.4f, _height = 1.8f, _currentHeight = 1.8f, _crouchAmount;
    bool _grounded, _jumping, _crouched, _lastStepWasFlat, _touchedGround, _wasGrounded, _initialized;
    Vector3 _groundNormal = Vector3.UnitY;
    float _stepTimer, _fallSpeedOnTouch;
    PhysicsScene _physics;

    /// <summary>Held still (gravity included) until the next teleport: dead players.</summary>
    public bool Frozen { get; private set; }
    public bool IsGrounded => _grounded;
    public bool IsCrouched => _crouched;
    public bool IsSprinting => WantsToSprint;
    /// <summary>Not falling: on the ground or held by a custom mode (ladder).</summary>
    public virtual bool IsSupported => _grounded;
    public string GroundMaterial { get; private set; }
    public Vector3 GroundNormal => _groundNormal;
    public float HullRadius => _radius;
    public float CurrentHeight => _currentHeight;
    /// <summary>Hull center as simulated (the actor's location is the interpolated one).</summary>
    public Vector3 SimulatedPosition => _position;
    public uint CollisionMask = CollisionChannels.Movement;

    /// <summary>A footstep should sound: surface type (null = default) and what kind of step.</summary>
    public event Action<CharacterMovementComponent, string, FootstepKind> Footstep;
    /// <summary>A jump actually started this tick (drive the jump animation from this).</summary>
    public event Action<CharacterMovementComponent> Jumped;

    float StandEye => EyeHeight >= 0 ? EyeHeight : _height * (0.7f / 1.8f);
    float CrouchHeight => _height * CrouchHeightRatio;
    float CrouchEye => CrouchEyeHeight >= 0 ? CrouchEyeHeight : CrouchHeight * (0.7f / 1.8f);
    float MaxSlopeCos => MathF.Cos(MaxSlopeDegrees * MathF.PI / 180f);
    float MaxSlopeTan => MathF.Tan(MaxSlopeDegrees * MathF.PI / 180f);
    protected Vector3 HullHalf => new(_radius, _currentHeight * 0.5f, _radius);

    public override float MaxSpeed => WantsToSprint ? SprintSpeed : WalkSpeed;

    public CharacterMovementComponent()
    {
        PrimaryComponentTick.Group = TickGroup.PrePhysics;
        InitNet();
    }

    // ---------------------------------------------------------------- lifecycle

    public override void BeginPlay()
    {
        base.BeginPlay();
        _physics = PhysicsScene.Of(World);
        _physics?.AddTickable(this);
        SyncHullSize();
        Teleport(UpdatedComponent?.WorldLocation ?? Vector3.Zero);
    }

    public override void EndPlay(EndPlayReason reason)
    {
        _physics?.RemoveTickable(this);
        _physics = null;
        base.EndPlay(reason);
    }

    void SyncHullSize()
    {
        if (Owner is Character c && c.Capsule != null)
        {
            _radius = c.Capsule.CapsuleRadius;
            _height = c.Capsule.CapsuleHalfHeight * 2f;
        }
        _currentHeight = _crouched ? CrouchHeight : _height;
    }

    /// <summary>Per frame: picks up this frame's movement input (the fixed ticks reuse it).</summary>
    public override void TickComponent(float dt)
    {
        var input = ConsumeInputVector();
        input.Y = 0;
        _moveInput = input;
        if (IsNetProxy) TickNetProxy();
    }

    /// <summary>Puts the hull center at <paramref name="position"/>, no velocity, no interpolation smear (respawns;
    /// also releases <see cref="Halt"/>).</summary>
    public void Teleport(Vector3 position)
    {
        _position = _prevPosition = _smoothed = position;
        Velocity = Vector3.Zero;
        Frozen = false;
        _grounded = _jumping = false;
        _initialized = true;
        OnTeleported();
        WriteLocation(position);
    }

    /// <summary>Stops dead where it is drawn now and stays there, gravity included, until the next teleport.</summary>
    public void Halt()
    {
        Velocity = Vector3.Zero;
        _moveInput = Vector3.Zero;
        WantsToJump = WantsToSprint = false;
        var shown = UpdatedComponent?.WorldLocation ?? _position;
        _position = _prevPosition = _smoothed = shown;
        Frozen = true;
        OnTeleported();
    }

    /// <summary>Adds a velocity change at once (knockback, launch pads). Anything upward lifts off the ground.</summary>
    public void AddImpulse(Vector3 deltaVelocity)
    {
        if (Frozen) return;
        Velocity += deltaVelocity;
        if (deltaVelocity.Y > 0)
        {
            OnLaunched();
            _grounded = false;
            _jumping = true;
        }
    }

    /// <summary>Custom modes reset here (teleport, halt).</summary>
    protected virtual void OnTeleported() { }
    /// <summary>Something launched the character upward (leave ladders etc.).</summary>
    protected virtual void OnLaunched() { }

    void WriteLocation(Vector3 p)
    {
        if (UpdatedComponent == null) return;
        UpdatedComponent.SetWorldLocation(p);
        _lastWritten = p;
    }

    // ---------------------------------------------------------------- fixed tick

    void IPhysicsTickable.PhysicsSubstep(float dt)
    {
        if (!_initialized || IsNetProxy) return;
        // Moved by something else (spawn, editor, a teleporting game rule): adopt it.
        if (UpdatedComponent != null && !float.IsNaN(_lastWritten.X) && Vector3.DistanceSquared(UpdatedComponent.WorldLocation, _lastWritten) > 1e-8f)
            Teleport(UpdatedComponent.WorldLocation);
        if (Frozen)
        {
            Velocity = Vector3.Zero;
            _prevPosition = _smoothed;
            return;
        }
        Substep(dt);
    }

    void IPhysicsTickable.PhysicsFrameDone(float alpha)
    {
        if (!_initialized || IsNetProxy) return;
        WriteLocation(Vector3.Lerp(_prevPosition, _smoothed, alpha));
    }

    /// <summary>One fixed tick, in Source's PlayerMove order: categorize ground, jump/gravity, friction and
    /// acceleration, then the actual move.</summary>
    protected virtual void Substep(float dt)
    {
        // The eye-height filter: grounded only (airborne motion is already smooth, and the filter's lag would trail
        // the whole arc of a jump).
        float a = _grounded ? 1f - MathF.Exp(-dt / EyeSmoothTau) : 1f;
        _prevPosition = _smoothed;
        _smoothed = new Vector3(_position.X, _smoothed.Y + (_position.Y - _smoothed.Y) * a, _position.Z);

        Unstick();
        UpdateCrouch(dt);
        CategorizePosition(dt);
        _touchedGround = _grounded;
        _fallSpeedOnTouch = Velocity.Y < 0 ? -Velocity.Y : 0;
        if (_grounded && Velocity.Y < 0) Velocity = Velocity with { Y = 0 };

        if (!UpdateCustomMovement(dt))
        {
            if (WantsToJump && _grounded)
            {
                Velocity = Velocity with { Y = JumpSpeed };
                _grounded = false;
                _jumping = true;
                Jumped?.Invoke(this);
            }
            var (wishDir, wishSpeed) = Wish();
            if (_grounded)
            {
                ApplyFriction(dt);
                Accelerate(wishDir, wishSpeed, GroundAcceleration, dt);
            }
            else
            {
                Velocity += (_physics?.Gravity ?? new Vector3(0, -9.81f, 0)) * (GravityScale * dt);
                AirAccelerate(wishDir, wishSpeed, AirAcceleration, dt);
            }
        }
        StepSlideMove(dt);
        UpdateFootsteps(dt);
    }

    /// <summary>A custom movement mode (ladders): return true to replace this tick's jump, gravity and
    /// acceleration with velocity set here (the move itself still sweeps, so walls stay solid).</summary>
    protected virtual bool UpdateCustomMovement(float dt) => false;

    /// <summary>A custom mode that moves along a surface (ladders): while it rises, the ground below is not snapped to.</summary>
    protected virtual bool IsClimbing => false;

    // ---------------------------------------------------------------- queries for subclasses

    protected Vector3 Position => _position;
    protected bool Jumping { get => _jumping; set => _jumping = value; }
    protected void SetGrounded(bool grounded)
    {
        _grounded = grounded;
        if (!grounded) _groundNormal = Vector3.UnitY;
    }
    protected void RaiseJumped() => Jumped?.Invoke(this);
    protected void RaiseFootstep(string surface, FootstepKind kind) => Footstep?.Invoke(this, surface, kind);
    protected float StepTimer { get => _stepTimer; set => _stepTimer = value; }

    /// <summary>Movement direction (unit, horizontal) and target speed from this frame's input.</summary>
    protected (Vector3 Dir, float Speed) Wish()
    {
        float length = _moveInput.Length();
        if (length <= 1e-6f) return (Vector3.Zero, 0f);
        float speed = (WantsToSprint ? SprintSpeed : WalkSpeed) * MathF.Min(1f, length);
        if (_crouched) speed *= CrouchSpeedMultiplier;
        return (_moveInput / length, speed);
    }

    // ---------------------------------------------------------------- Source movement math

    void ApplyFriction(float dt)
    {
        var v = Velocity;
        float speed = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
        if (speed < 1e-6f)
        {
            Velocity = v with { X = 0, Z = 0 };
            return;
        }
        float control = MathF.Max(speed, StopSpeed);
        float scale = MathF.Max(speed - control * Friction * dt, 0f) / speed;
        Velocity = v with { X = v.X * scale, Z = v.Z * scale };
    }

    void Accelerate(Vector3 wishDir, float wishSpeed, float accel, float dt)
    {
        var v = Velocity;
        float current = v.X * wishDir.X + v.Z * wishDir.Z;
        float add = wishSpeed - current;
        if (add <= 0) return;
        float step = MathF.Min(accel * dt * wishSpeed, add);
        Velocity = v with { X = v.X + step * wishDir.X, Z = v.Z + step * wishDir.Z };
    }

    void AirAccelerate(Vector3 wishDir, float wishSpeed, float accel, float dt)
    {
        // Air control: steer, stop and reach run speed in mid-air at AirControl of the acceleration (never less
        // than Source's own capped step, so strafing is unchanged); speed above run speed grows only as fast as
        // Source's capped strafing allows, so it doesn't become a faster bunny hop.
        var v = Velocity;
        var horiz = new Vector3(v.X, 0, v.Z);
        float current = Vector3.Dot(horiz, wishDir);
        float step = accel * dt * wishSpeed;
        float add = wishSpeed - current;
        if (add <= 0) return;
        float sourceAdd = MathF.Min(step, MathF.Max(AirSpeedCap - current, 0f));
        float limit = MathF.Max((horiz + wishDir * sourceAdd).Length(), wishSpeed);
        var next = horiz + wishDir * MathF.Max(MathF.Min(step * AirControl, add), sourceAdd);
        float nextSpeed = next.Length();
        if (nextSpeed > limit) next *= limit / nextSpeed;
        Velocity = v with { X = next.X, Z = next.Z };
    }

    /// <summary>
    /// Sweeps the hull down up to <paramref name="distance"/> for walkable ground. A box resting on the edge of a step
    /// or triangle can report a tilted edge normal there; then a ray straight down from the hull center decides
    /// whether the ground below is walkable (the Python port narrowed the hull instead, which Bullet's tolerance for
    /// overlap made workable).
    /// </summary>
    bool FindGround(Vector3 from, float distance, out PhysicsHit hit)
    {
        if (!Sweep(HullHalf, from, from - new Vector3(0, distance, 0), out hit) || hit.StartedInside) return false;
        float slopeCos = MaxSlopeCos;
        if (hit.Normal.Y >= slopeCos) return true;
        // The ray must find walkable ground at about the height the hull touched, not lower ground behind (a box
        // whose front rests on a steep slope while its center is still over the floor).
        float contact = from.Y - _currentHeight * 0.5f - hit.Distance;
        if (_physics.LineTrace(from, new Vector3(from.X, contact - 0.05f, from.Z), out var ray, CollisionMask) && ray.Normal.Y >= slopeCos)
        {
            hit.Normal = ray.Normal;
            return true;
        }
        return false;
    }

    static Vector3 ClipVelocity(Vector3 v, Vector3 normal) => v - normal * Vector3.Dot(v, normal);

    bool Sweep(Vector3 half, Vector3 from, Vector3 to, out PhysicsHit hit)
    {
        hit = default;
        return _physics != null && _physics.SweepBox(half, from, to, out hit, CollisionMask);
    }

    /// <summary>Source's CategorizePosition: a short sweep down from last tick's position for ground contact. It
    /// reaches at least this tick's fall distance, so landings are caught here (and land cleanly) rather than by
    /// the move's wall clipping (which would turn fall speed into a slide on any slope). Skipped while a real
    /// jump is still rising.</summary>
    void CategorizePosition(float dt)
    {
        if (_jumping && Velocity.Y <= 0) _jumping = false;
        // Source: rising on a climb mode (a ladder) isn't standing on what's below.
        if (_jumping || (Velocity.Y > 0 && IsClimbing))
        {
            SetGrounded(false);
            GroundMaterial = null;
            return;
        }
        float reach = MathF.Max(GroundTraceDistance, -Velocity.Y * dt) + Skin;
        if (FindGround(_position, reach, out var hit))
        {
            _grounded = true;
            _groundNormal = hit.Normal;
            GroundMaterial = hit.PhysicalMaterial;
            _position.Y -= MathF.Max(hit.Distance - Skin, 0f);   // stand on it (a landing found here lands now)
            return;
        }
        SetGrounded(false);
        GroundMaterial = null;
    }

    /// <summary>Source's TryPlayerMove: sweep along the velocity, clip against what is hit (sliding along walls,
    /// and along the crease where two hit planes meet) for up to 4 planes. Returns the walkable ground it touched,
    /// if any.</summary>
    (Vector3 Pos, Vector3 Vel, Vector3? Ground) TryMove(Vector3 half, Vector3 start, Vector3 vel, float dt)
    {
        var pos = start;
        float timeLeft = dt;
        Span<Vector3> planes = stackalloc Vector3[MaxBumps];
        int planeCount = 0;
        Vector3? ground = null;
        float slopeCos = MaxSlopeCos;
        for (int bump = 0; bump < MaxBumps; bump++)
        {
            if (timeLeft <= 1e-9f || vel.LengthSquared() < 1e-12f) break;
            var target = pos + vel * timeLeft;
            if (!Sweep(half, pos, target, out var hit))
            {
                pos = target;
                break;
            }
            pos += vel * timeLeft * hit.Fraction;
            timeLeft *= 1f - hit.Fraction;
            var n = hit.Normal;
            pos += n * Skin;
            planes[planeCount++] = n;
            if (n.Y >= slopeCos) ground = n;

            Vector3 next;
            if (n.Y >= slopeCos && vel.Y < 0)
                // Landing on walkable ground: drop the fall speed, keep following the surface with the horizontal
                // part (clipping the full fall vector would turn it into a downhill slide).
                next = ClipVelocity(vel with { Y = 0 }, n);
            else
                next = ClipVelocity(vel, n);
            for (int i = 0; i < planeCount - 1; i++)
            {
                if (Vector3.Dot(next, planes[i]) >= 0) continue;
                // This clip would push back into an earlier plane: slide along their crease.
                var crease = Vector3.Cross(n, planes[i]);
                float lenSq = crease.LengthSquared();
                next = lenSq > 1e-9f ? crease * (Vector3.Dot(vel, crease) / lenSq) : Vector3.Zero;
                break;
            }
            vel = next;
        }
        return (pos, vel, ground);
    }

    /// <summary>Source's StepMove: grounded, try the move flat and stepped (up by StepHeight, across, settle down
    /// onto walkable ground) and keep whichever covers more ground; airborne, just the flat move.</summary>
    void StepSlideMove(float dt)
    {
        var start = _position;
        var half = HullHalf;
        var (flatPos, flatVel, flatGround) = TryMove(half, start, Velocity, dt);
        var (finalPos, finalVel, ground) = (flatPos, flatVel, flatGround);

        if (_grounded)
        {
            var upTarget = start + new Vector3(0, StepHeight, 0);
            var raised = upTarget;
            // Only a real ceiling (facing down) limits the step; a near-zero hit grazing a wall we're pressed
            // against must not.
            if (Sweep(half, start, upTarget, out var up) && up.Normal.Y < -0.1f)
                raised = start + new Vector3(0, MathF.Max(up.Distance - Skin, 0f), 0);

            var (stepPos, stepVel, stepGround) = TryMove(half, raised, Velocity, dt);
            float hx = stepPos.X - raised.X, hz = stepPos.Z - raised.Z;
            // Reach far enough down to find a steep walkable ramp after a fast tick's stride.
            float settle = (raised.Y - start.Y) + MathF.Sqrt(hx * hx + hz * hz) * MaxSlopeTan + 0.05f;
            if (FindGround(stepPos, settle, out var down))
            {
                var settled = stepPos - new Vector3(0, MathF.Max(down.Distance - Skin, 0f), 0);
                float flatSq = Sq(flatPos.X - start.X) + Sq(flatPos.Z - start.Z);
                float stepSq = Sq(settled.X - start.X) + Sq(settled.Z - start.Z);
                bool flatWins = flatSq > stepSq + StepTieEpsilonSq || (!(stepSq > flatSq + StepTieEpsilonSq) && _lastStepWasFlat);
                _lastStepWasFlat = flatWins;
                if (!flatWins) (finalPos, finalVel, ground) = (settled, stepVel, stepGround ?? down.Normal);
            }
        }

        _position = finalPos;
        Velocity = finalVel;
        if (ground is { } g)
        {
            // Trust ground the move itself touched (the narrow probe can miss a slope we are sliding on).
            _grounded = true;
            _groundNormal = g;
        }
        // Grounded movement never carries vertical speed between ticks (the settle conforms to slopes).
        if (_grounded) Velocity = Velocity with { Y = 0 };
    }

    static float Sq(float x) => x * x;

    /// <summary>If the hull starts a tick inside geometry (spawned overlapping, squeezed by something), nudge it
    /// out (Source's CheckStuck): try small offsets, up first.</summary>
    void Unstick()
    {
        if (_physics == null || !IsInside(_position)) return;
        ReadOnlySpan<Vector3> dirs = [Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitY];
        ReadOnlySpan<float> dists = [0.02f, 0.05f, 0.1f, 0.2f, 0.35f, 0.5f];
        foreach (var d in dists)
            foreach (var dir in dirs)
            {
                var p = _position + dir * d;
                if (IsInside(p)) continue;
                _position = p;
                _smoothed = _prevPosition = p;
                return;
            }
    }

    bool IsInside(Vector3 p) =>
        Sweep(HullHalf, p + new Vector3(0, 0.001f, 0), p, out var h) && h.StartedInside;

    // ---------------------------------------------------------------- crouching

    void UpdateCrouch(float dt)
    {
        if (WantsToCrouch)
        {
            if (!_crouched)
            {
                SwapHull(CrouchHeight, 1f);
                _crouched = true;
            }
        }
        else if (_crouched && _grounded && CanStand())
        {
            // Standing up only ever happens on the ground (feet planted, growing upward).
            SwapHull(_height, 0f);
            _crouched = false;
        }

        float target = _crouched ? 1f : 0f;
        if (_grounded)
        {
            float rate = dt / MathF.Max(CrouchTransitionTime, 1e-6f);
            _crouchAmount = _crouchAmount < target ? MathF.Min(_crouchAmount + rate, target) : MathF.Max(_crouchAmount - rate, target);
        }
        else _crouchAmount = target;   // airborne the view doesn't ease on top of the fall
    }

    /// <summary>Room above the crouched hull for the standing one: sweep the crouched hull up by the difference.</summary>
    bool CanStand()
    {
        float headroom = _height - _currentHeight;
        if (headroom <= 0) return true;
        return !Sweep(HullHalf, _position, _position + new Vector3(0, headroom, 0), out var hit) || hit.Distance >= headroom - Skin;
    }

    void SwapHull(float newHeight, float targetCrouch)
    {
        Vector3 p = _position;
        if (_grounded) p.Y += (newHeight - _currentHeight) * 0.5f;   // feet stay planted
        else p.Y += EyeOffsetFor(_currentHeight, _crouchAmount) - EyeOffsetFor(newHeight, targetCrouch);   // eyes stay put
        _currentHeight = newHeight;
        _position = _prevPosition = _smoothed = p;   // an intentional jump: no smoothing or interpolation smear
    }

    float EyeOffsetFor(float currentHeight, float crouchAmount)
    {
        float stand = _height * 0.5f + StandEye;
        float crouch = CrouchHeight * 0.5f + CrouchEye;
        return -currentHeight * 0.5f + stand + (crouch - stand) * crouchAmount;
    }

    /// <summary>Camera height above the hull center (eases while crouching on the ground).</summary>
    public float EyeOffset => EyeOffsetFor(_currentHeight, _crouchAmount);
    /// <summary>Bottom of the hull (where a model's feet go), from the drawn position.</summary>
    public Vector3 FeetLocation => (UpdatedComponent?.WorldLocation ?? _position) - new Vector3(0, _currentHeight * 0.5f, 0);

    // ---------------------------------------------------------------- footsteps

    /// <summary>Source's UpdateStepSound: a fixed-interval countdown (walk 0.4 s / run 0.3 s, +0.1 s crouched)
    /// while moving fast enough on the ground, plus a landing step after a real fall.</summary>
    protected virtual void UpdateFootsteps(float dt)
    {
        bool justLanded = _touchedGround && !_wasGrounded && _fallSpeedOnTouch >= MinLandingFallSpeed;
        _wasGrounded = _touchedGround;
        if (_stepTimer > 0) _stepTimer = MathF.Max(_stepTimer - dt, 0);
        if (justLanded)
        {
            _stepTimer = StepIntervalRun;
            RaiseFootstep(GroundMaterial, FootstepKind.Land);
            return;
        }
        if (!_grounded) return;
        float speed = MathF.Sqrt(Velocity.X * Velocity.X + Velocity.Z * Velocity.Z);
        float min = _crouched ? StepMinSpeedCrouch : StepMinSpeedStand;
        float run = _crouched ? StepRunSpeedCrouch : StepRunSpeedStand;
        if (_stepTimer > 0 || speed < min) return;
        bool walking = speed < run;
        _stepTimer = (walking ? StepIntervalWalk : StepIntervalRun) + (_crouched ? StepIntervalCrouchExtra : 0f);
        RaiseFootstep(GroundMaterial, walking ? FootstepKind.Walk : FootstepKind.Run);
    }

    /// <summary>Marks the ground state as already settled for the landing check (custom modes that end on the ground).</summary>
    protected void MarkWasGrounded() => _wasGrounded = true;
}
