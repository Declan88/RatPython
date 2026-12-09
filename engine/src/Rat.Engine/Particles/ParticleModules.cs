using System.Numerics;

namespace Rat.Particles;

/// <summary>
/// The Source particle functions this engine runs, by the name a .pcf uses (particle_system.py's _EMITTERS,
/// _INITIALIZERS, _OPERATORS and _CONSTRAINTS). A game adds its own (a pulsing emitter) to the tables; a function no
/// table knows is skipped with one warning. Positions and speeds come from the file in Source units (inches) and
/// are scaled by the effect's <see cref="ParticleEffect.Scale"/>.
/// </summary>
public sealed class ParticleModules
{
    public delegate void Emitter(ParticleEffect fx, ParticleParams p, EmitState state, float time, float dt);
    public delegate void Initializer(ParticleEffect fx, ParticleParams p, int start, int count);
    public delegate void Operator(ParticleEffect fx, ParticleParams p, int count, float dt);
    public delegate void Constraint(ParticleEffect fx, ParticleParams p, Vector3[] before, int count);

    public readonly Dictionary<string, Emitter> Emitters = new()
    {
        ["emit_instantaneously"] = EmitInstantaneously,
        ["emit_continuously"] = EmitContinuously,
    };

    public readonly Dictionary<string, Initializer> Initializers = new()
    {
        ["Position Within Sphere Random"] = PositionWithinSphere,
        ["Position Modify Offset Random"] = OffsetRandom,
        ["Rotation Random"] = RotationRandom,
        ["Rotation Speed Random"] = RotationSpeedRandom,
        ["Lifetime Random"] = LifetimeRandom,
        ["Radius Random"] = RadiusRandom,
        ["Color Random"] = ColorRandom,
        ["Alpha Random"] = AlphaRandom,
        ["Velocity Random"] = VelocityRandom,
        ["Sequence Random"] = SequenceRandom,
        ["Sequence Two Random"] = Nothing,      // a second sprite layer: not drawn
        ["Rotation Yaw Random"] = Nothing,      // yaw only matters for oriented (non-camera-facing) sprites
        ["Rotation Yaw Flip Random"] = Nothing,
        ["Trail Length Random"] = TrailLengthRandom,
        ["Velocity Noise"] = VelocityNoise,
        ["remap initial scalar"] = RemapInitialScalar,
        ["Lifetime Pre-Age Noise"] = PreAge,
    };

    public readonly Dictionary<string, Operator> Operators = new()
    {
        ["Movement Basic"] = MovementBasic,
        ["Movement Lock to Control Point"] = LockToControlPoint,
        ["Alpha Fade and Decay"] = AlphaFadeAndDecay,
        ["Rotation Basic"] = RotationBasic,
        ["Radius Scale"] = RadiusScale,
        ["Alpha Fade Out Random"] = AlphaFadeOutRandom,
        ["Alpha Fade In Random"] = AlphaFadeInRandom,
        ["Rotation Spin Roll"] = RotationSpinRoll,
        ["Oscillate Scalar"] = OscillateScalar,
        ["Oscillate Vector"] = OscillateVector,
        ["Lifespan Decay"] = (_, _, _, _) => { },   // every particle already dies at its lifetime
        ["Decay"] = (_, _, _, _) => { },
    };

    public readonly Dictionary<string, Constraint> Constraints = new()
    {
        ["Collision via traces"] = CollisionViaTraces,
    };

    public bool IsKnown(string name) =>
        Emitters.ContainsKey(name) || Initializers.ContainsKey(name) || Operators.ContainsKey(name) || Constraints.ContainsKey(name);

    static float Clamp01(float x) => x < 0 ? 0 : x > 1 ? 1 : x;

    static float Rand(Random rng, float low, float high, float exponent = 1f)
    {
        float u = rng.NextSingle();
        if (exponent != 1f) u = MathF.Pow(u, exponent);
        return low + (high - low) * u;
    }

    static Vector3 RandVector(Random rng, Vector3 low, Vector3 high) =>
        low + (high - low) * new Vector3(rng.NextSingle(), rng.NextSingle(), rng.NextSingle());

    static Vector3 RandomDirection(Random rng)
    {
        while (true)
        {
            var v = new Vector3(rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1);
            float l = v.LengthSquared();
            if (l > 1e-6f && l <= 1f) return v / MathF.Sqrt(l);
        }
    }

    // ---------------------------------------------------------------- emitters

    public static void EmitInstantaneously(ParticleEffect fx, ParticleParams p, EmitState s, float t, float dt)
    {
        if (t < p.F("emission_start_time")) return;
        // "maximum emission per frame" (-1/0: unlimited) spreads a burst over frames.
        int total = p.I("num_to_emit", 100), perFrame = p.I("maximum emission per frame", -1);
        int amount = total - s.Total;
        if (perFrame > 0) amount = Math.Min(amount, perFrame);
        s.Total += amount;
        if (s.Total >= total) s.Done = true;
        fx.Emit(amount);
    }

    public static void EmitContinuously(ParticleEffect fx, ParticleParams p, EmitState s, float t, float dt)
    {
        float start = p.F("emission_start_time"), duration = p.F("emission_duration");
        if (t < start) return;
        if (duration > 0 && t >= start + duration)
        {
            s.Done = true;
            return;
        }
        s.Emitted += p.F("emission_rate", 100f) * dt;
        int whole = (int)s.Emitted;
        s.Emitted -= whole;
        fx.Emit(whole);
    }

    // ---------------------------------------------------------------- initializers

    static void PositionWithinSphere(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        var rng = fx.Rng;
        float dmin = p.F("distance_min"), dmax = p.F("distance_max");
        var bias = p.V3("distance_bias", Vector3.One);
        var frame = fx.Frame(p.B("bias in local system"));
        float smin = p.F("speed_min"), smax = p.F("speed_max"), sexp = p.F("speed_random_exponent", 1f);
        var lmin = p.V3("speed_in_local_coordinate_system_min");
        var lmax = p.V3("speed_in_local_coordinate_system_max");
        bool local = lmin != Vector3.Zero || lmax != Vector3.Zero;
        float scale = fx.Scale;
        for (int i = start; i < start + k; i++)
        {
            var dir = RandomDirection(rng);
            fx.Pos[i] += frame.Apply(dir * Rand(rng, dmin, dmax) * bias) * scale;
            fx.Vel[i] += ParticleBasis.SourceWorld.Apply(dir) * (Rand(rng, smin, smax, sexp) * scale);
            if (local) fx.Vel[i] += fx.Basis.Apply(RandVector(rng, lmin, lmax)) * scale;
        }
    }

    static void OffsetRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        var low = p.V3("offset min");
        var high = p.V3("offset max");
        var frame = fx.Frame(p.B("offset in local space 0/1"));
        bool proportional = p.B("offset proportional to radius 0/1");
        for (int i = start; i < start + k; i++)
        {
            var offset = frame.Apply(RandVector(fx.Rng, low, high) * fx.Options.OffsetScale) * fx.Scale;
            if (proportional) offset *= fx.Radius[i] / fx.Scale;
            fx.Pos[i] += offset;
        }
    }

    static void RotationRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float initial = p.F("rotation_initial"), min = p.F("rotation_offset_min"), max = p.F("rotation_offset_max", 360f);
        float exp = p.F("rotation_random_exponent", 1f);
        for (int i = start; i < start + k; i++) fx.Rotation[i] = initial + Rand(fx.Rng, min, max, exp);
    }

    static void RotationSpeedRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float constant = p.F("rotation_speed_constant"), min = p.F("rotation_speed_random_min"), max = p.F("rotation_speed_random_max");
        float exp = p.F("rotation_speed_random_exponent", 1f);
        for (int i = start; i < start + k; i++) fx.RotationSpeed[i] = constant + Rand(fx.Rng, min, max, exp);
    }

    static void LifetimeRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float min = p.F("lifetime_min"), max = p.F("lifetime_max"), exp = p.F("lifetime_random_exponent", 1f);
        for (int i = start; i < start + k; i++) fx.Life[i] = MathF.Max(1e-4f, Rand(fx.Rng, min, max, exp) * fx.LifetimeScale);
    }

    static void RadiusRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float min = p.F("radius_min", 1f), max = p.F("radius_max", 1f), exp = p.F("radius_random_exponent", 1f);
        float scale = fx.Scale * fx.RadiusScale;
        for (int i = start; i < start + k; i++) fx.Radius[i] = Rand(fx.Rng, min, max, exp) * scale;
    }

    static void ColorRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        Vector3 c1, c2;
        if (fx.Options.Colors is { } colors) (c1, c2) = colors;
        else
        {
            var a = p.Color("color1", new Vector4(255));
            var b = p.Color("color2", new Vector4(255));
            (c1, c2) = (new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z));
        }
        c1 /= 255f;
        c2 /= 255f;
        for (int i = start; i < start + k; i++) fx.Color[i] = c1 + (c2 - c1) * fx.Rng.NextSingle();
    }

    static void AlphaRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float min = p.F("alpha_min", 255f), max = p.F("alpha_max", 255f), exp = p.F("alpha_random_exponent", 1f);
        for (int i = start; i < start + k; i++) fx.Alpha0[i] = Rand(fx.Rng, min, max, exp) / 255f;
    }

    static void VelocityRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        var low = p.V3("speed_in_local_coordinate_system_min");
        var high = p.V3("speed_in_local_coordinate_system_max");
        for (int i = start; i < start + k; i++) fx.Vel[i] += fx.Basis.Apply(RandVector(fx.Rng, low, high)) * fx.Scale;
    }

    static void SequenceRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        int a = p.I("sequence_min"), b = p.I("sequence_max");
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        for (int i = start; i < start + k; i++) fx.Sequence[i] = fx.Rng.Next(lo, hi + 1);
    }

    static void TrailLengthRandom(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float min = p.F("length_min", 0.1f), max = p.F("length_max", 0.1f), exp = p.F("length_random_exponent", 1f);
        for (int i = start; i < start + k; i++) fx.TrailTime[i] = Rand(fx.Rng, min, max, exp);
    }

    /// <summary>Source samples a noise field; a random velocity in the same range looks the same for a burst.</summary>
    static void VelocityNoise(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        var low = p.V3("output minimum");
        var high = p.V3("output maximum");
        var frame = fx.Frame(p.B("Apply Velocity in Local Space (0/1)"));
        for (int i = start; i < start + k; i++) fx.Vel[i] += frame.Apply(RandVector(fx.Rng, low, high)) * fx.Scale;
    }

    /// <summary>Only the "effect time → alpha / radius" mapping (what the impact files use).</summary>
    static void RemapInitialScalar(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        if (p.I("input field", -1) != 8) return;
        float lo = p.F("input minimum"), hi = p.F("input maximum", 1f);
        float f = Clamp01((fx.LocalTime - lo) / MathF.Max(hi - lo, 1e-6f));
        float omin = p.F("output minimum"), omax = p.F("output maximum", 1f);
        float value = omin + (omax - omin) * f;
        int field = p.I("output field", -1);
        for (int i = start; i < start + k; i++)
        {
            if (field == 7) fx.Alpha0[i] = value;
            else if (field == 3) fx.Radius[i] = value * fx.Scale * fx.RadiusScale;
        }
    }

    static void PreAge(ParticleEffect fx, ParticleParams p, int start, int k)
    {
        float min = p.F("start age minimum"), max = p.F("start age maximum");
        for (int i = start; i < start + k; i++) fx.Age[i] = MathF.Min(Rand(fx.Rng, min, max), fx.Life[i] * 0.9f);
    }

    static void Nothing(ParticleEffect fx, ParticleParams p, int start, int k) { }

    // ---------------------------------------------------------------- operators

    sealed record MovementCache(Vector3 Gravity, float Drag);

    static void MovementBasic(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        // Cached per effect and function: the gravity in world units depends on the effect's scale.
        var c = p.Cached as Dictionary<ParticleEffect, MovementCache>;
        if (c == null) p.Cached = c = new();
        if (!c.TryGetValue(fx, out var m))
        {
            if (c.Count > 256) c.Clear();
            c[fx] = m = new MovementCache(fx.World(p.V3("gravity")), p.F("drag"));
        }
        float damp = m.Drag != 0 ? MathF.Max(0f, 1f - m.Drag * dt * 30f) : 1f;   // Source applies drag per 1/30 s tick
        for (int i = 0; i < n; i++)
        {
            if (fx.Frozen[i])
            {
                fx.Vel[i] = Vector3.Zero;   // come to rest on a surface: stays put
                continue;
            }
            var v = (fx.Vel[i] + m.Gravity * dt) * damp;
            fx.Vel[i] = v;
            fx.Pos[i] += v * dt;
        }
    }

    /// <summary>Pins a particle where it was born relative to the effect's origin (a muzzle flash riding the gun):
    /// undoes this step's movement; following the anchor carries it.</summary>
    static void LockToControlPoint(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        for (int i = 0; i < n; i++) fx.Pos[i] -= fx.Vel[i] * dt;
    }

    static void AlphaFadeAndDecay(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float startA = p.F("start_alpha", 1f), endA = p.F("end_alpha");
        float in0 = p.F("start_fade_in_time"), in1 = p.F("end_fade_in_time", 0.5f);
        float out0 = p.F("start_fade_out_time", 0.5f), out1 = p.F("end_fade_out_time", 1f);
        for (int i = 0; i < n; i++)
        {
            float t = fx.Age[i] / fx.Life[i];
            float fadeIn = Clamp01((t - in0) / MathF.Max(in1 - in0, 1e-6f));
            float fadeOut = Clamp01((t - out0) / MathF.Max(out1 - out0, 1e-6f));
            fx.Alpha[i] *= (startA + (1f - startA) * fadeIn) * (1f + (endA - 1f) * fadeOut);
        }
    }

    static void RotationBasic(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float rate = p.F("rotation_rate") * dt;
        for (int i = 0; i < n; i++) fx.Rotation[i] += rate;
    }

    static void RadiusScale(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float t0 = p.F("start_time"), t1 = p.F("end_time", 1f);
        float s0 = p.F("radius_start_scale", 1f), s1 = p.F("radius_end_scale", 1f);
        for (int i = 0; i < n; i++)
        {
            float f = Clamp01((fx.Age[i] / fx.Life[i] - t0) / MathF.Max(t1 - t0, 1e-6f));
            fx.Radius[i] = fx.Radius0[i] * (s0 + (s1 - s0) * f);
        }
    }

    static void AlphaFadeOutRandom(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float low = p.F("fade out time min"), high = p.F("fade out time max"), exp = p.F("fade out time exponent", 1f);
        bool proportional = p.B("proportional 0/1", true);
        for (int i = 0; i < n; i++)
        {
            float seed = fx.Seed[i].X;
            float fade = MathF.Max(low + (high - low) * (exp == 1f ? seed : MathF.Pow(seed, exp)), 1e-4f);
            float remaining = proportional ? 1f - fx.Age[i] / fx.Life[i] : fx.Life[i] - fx.Age[i];
            fx.Alpha[i] *= Clamp01(remaining / fade);
        }
    }

    static void AlphaFadeInRandom(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float low = p.F("fade in time min"), high = p.F("fade in time max"), exp = p.F("fade in time exponent", 1f);
        bool proportional = p.B("proportional 0/1", true);
        for (int i = 0; i < n; i++)
        {
            float fade = MathF.Max(low + (high - low) * MathF.Pow(fx.Seed[i].Y, exp), 1e-4f);
            float elapsed = proportional ? fx.Age[i] / fx.Life[i] : fx.Age[i];
            fx.Alpha[i] *= Clamp01(elapsed / fade);
        }
    }

    static void RotationSpinRoll(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        float rate = p.F("spin_rate_degrees") * dt;
        for (int i = 0; i < n; i++) fx.Rotation[i] += rate;
    }

    /// <summary>This step's change of a per-particle sine wave (rate and frequency picked per particle between the
    /// file's min and max), so an oscillated field never drifts. Zero outside the active window.</summary>
    static float Oscillation(ParticleEffect fx, ParticleParams p, int i, float dt, float freq)
    {
        float phase = p.F("oscillation start phase");
        float age = fx.Age[i];
        float half = MathF.PI * freq * dt;
        float delta = 2f * MathF.Sin(half) * MathF.Cos(2f * MathF.PI * (freq * age + phase) - half);
        float start = p.F("start time min"), end = p.F("end time max", 1f);
        bool proportional = p.B("start/end proportional", true);
        if (proportional && start <= 0 && end >= 1) return delta;
        float clock = proportional ? age / fx.Life[i] : age;
        return clock >= start && clock <= end ? delta : 0f;
    }

    static void OscillateScalar(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        int field = p.I("oscillation field", -1);
        float rmin = p.F("oscillation rate min"), rmax = p.F("oscillation rate max");
        float fmin = p.F("oscillation frequency min", 1f), fmax = p.F("oscillation frequency max", 1f);
        bool proportional = p.B("proportional 0/1");
        for (int i = 0; i < n; i++)
        {
            var s = fx.Seed[i];
            float delta = Oscillation(fx, p, i, dt, fmin + (fmax - fmin) * s.Y) * (rmin + (rmax - rmin) * s.X);
            switch (field)
            {
                case 3: fx.Radius[i] += delta * (proportional ? fx.Radius0[i] : fx.Scale); break;
                case 4: fx.Rotation[i] += delta * (proportional ? MathF.Max(MathF.Abs(fx.Rotation[i]), 1f) : 1f); break;
                case 7: fx.Alpha[i] = Math.Clamp(fx.Alpha[i] + delta, 0f, 1f); break;
            }
        }
    }

    /// <summary>Position only.</summary>
    static void OscillateVector(ParticleEffect fx, ParticleParams p, int n, float dt)
    {
        if (p.I("oscillation field", -1) != 0) return;
        var rmin = p.V3("oscillation rate min");
        var rmax = p.V3("oscillation rate max");
        var fmin = p.V3("oscillation frequency min", Vector3.One);
        var fmax = p.V3("oscillation frequency max", Vector3.One);
        for (int i = 0; i < n; i++)
        {
            var s = fx.Seed[i];
            var freq = fmin + (fmax - fmin) * s.Y;
            var rate = rmin + (rmax - rmin) * s.X;
            var delta = new Vector3(Oscillation(fx, p, i, dt, freq.X), Oscillation(fx, p, i, dt, freq.Y), Oscillation(fx, p, i, dt, freq.Z)) * rate;
            fx.Pos[i] += ParticleBasis.SourceWorld.Apply(delta) * fx.Scale;
        }
    }

    // ---------------------------------------------------------------- constraints

    /// <summary>Metres a collision trace starts above, and behind, the particle: a ray starting within the physics
    /// contact margin of a surface reports no hit, so a slow particle sinking through a floor would never be caught.</summary>
    const float TraceLift = 0.05f, TraceBackup = 0.03f;

    /// <summary>Keeps particles out of the world: a trace from each one's last position to its new one; on a hit it's
    /// put on the surface and bounces or slides along it, and one that slid to a stop on a floor freezes there.</summary>
    static void CollisionViaTraces(ParticleEffect fx, ParticleParams p, Vector3[] before, int n)
    {
        var raycast = fx.Manager.Raycast;
        float bounce = p.F("amount of bounce"), slide = p.F("amount of slide");
        for (int i = 0; i < n; i++)
        {
            if (fx.Frozen[i]) continue;
            var move = fx.Pos[i] - before[i];
            float dist2 = move.LengthSquared();
            if (dist2 <= 1e-12f) continue;
            float dist = MathF.Sqrt(dist2);
            // Look a little past the new position, so one resting on a floor is still touching it.
            var end = fx.Pos[i] + move * (MathF.Min(fx.Radius[i] * 0.1f, 0.05f) / dist);
            var from = before[i] - move * (TraceBackup / dist) + new Vector3(0, TraceLift, 0);
            if (raycast(from, end) is not { } hit) continue;
            fx.Pos[i] = hit.Position + hit.Normal * 0.003f;
            var v = fx.Vel[i];
            float along = Vector3.Dot(v, hit.Normal);
            if (along >= 0) continue;
            v = (v - along * hit.Normal) * (1f - slide) - along * bounce * hit.Normal;
            fx.Vel[i] = v;
            if (hit.Normal.Y > 0.7f && v.LengthSquared() < 0.0225f)
            {
                fx.Frozen[i] = true;
                fx.HasFrozen = true;
                fx.Vel[i] = Vector3.Zero;
            }
        }
    }
}
