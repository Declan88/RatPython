using System.Numerics;
using Rat.Particles;

namespace Rat.Game;

/// <summary>
/// RatWar's particle content, set up once on the shared <see cref="ParticleLibrary"/>: the Source files (muzzle
/// flashes, bullet impacts, the Gouda Gun's raygun effects), how their materials map to the exported images, the
/// sizes they're brought down to, and the blood built in code (blood.py).
/// </summary>
public static class RatParticles
{
    public const string MuzzleFile = "particles/muzzle/muzzleflashes.pcf";
    public const string ImpactFile = "particles/impact/impact_fx.pcf";
    public const string RaygunFile = "particles/blast/bo3_raygun.pcf";

    /// <summary>Impact effects alive at once (a burst of shots can't pile up unlimited systems).</summary>
    public const string ImpactGroup = "impact";
    public const int MaxImpactEffects = 12;
    public const string SpiralGroup = "tracer_spiral";
    public const int MaxSpirals = 8;

    /// <summary>The impact file is authored in inches for a much bigger player: everything about an impact is scaled
    /// by this, and smoke further by <see cref="SmokeRadiusScale"/> and <see cref="SmokeLifetimeScale"/>.</summary>
    public const float ImpactSize = 0.6f;
    public const float SmokeRadiusScale = 0.5f;
    public const float SmokeLifetimeScale = 0.35f;
    public const string DefaultImpact = "impact_concrete";

    /// <summary>Surface type → impact system (null: none, water).</summary>
    public static readonly Dictionary<string, string> SurfaceImpacts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["concrete"] = "impact_concrete", ["tile"] = "impact_concrete",
        ["wood"] = "impact_wood", ["woodpanel"] = "impact_wood", ["ladder"] = "impact_wood",
        ["metal"] = "impact_metal", ["metalgrate"] = "impact_metal", ["chainlink"] = "impact_metal", ["duct"] = "impact_metal",
        ["dirt"] = "impact_dirt", ["grass"] = "impact_dirt", ["gravel"] = "impact_dirt", ["mud"] = "impact_dirt",
        ["sand"] = "impact_dirt", ["snow"] = "impact_dirt",
        ["wade"] = null, ["slosh"] = null,
    };

    /// <summary>The image each impact material uses (no .vmt files to say): guesses from the names, and stand-ins for
    /// two that weren't exported.</summary>
    static readonly Dictionary<string, string> MaterialAliases = new()
    {
        ["particle/smoke1/smoke1_fade"] = "particle/smoke1/smoke1",
        ["particle/particle_glow_04_additive"] = "particle/particle_glow_04",
        ["particle/particle_debris_burst/particle_debris_burst_001"] = "particle/particle_debris_01",
        ["particle/particle_debris_burst/particle_debris_burst_002"] = "particle/particle_debris_02",
        ["particle/vistasmokev1_min_depth_nearcull"] = "particle/vistasmokev1/vistasmokev1",
        ["particle/water_splash/water_splash"] = "particle/splash01/splash01",
        ["particle/impact/fleks"] = "fleck_wood1",
        ["particle/star"] = "particle/particle_glow_04",
    };

    static readonly string[] SmokeMaterials =
    [
        "particle/smoke1/smoke1", "particle/smoke1/smoke1_fade", "particle/particle_smokegrenade",
        "particle/vistasmokev1/vistasmokev1", "particle/vistasmokev1_min_depth_nearcull", "particle/water_splash/water_splash",
    ];

    static readonly object Gate = new();
    static bool _ready;

    /// <summary>The impact system for a surface type (null: none for that surface; unknown or unset: concrete).</summary>
    public static string ImpactFor(string surface) =>
        surface == null ? DefaultImpact : SurfaceImpacts.TryGetValue(surface, out var name) ? name : DefaultImpact;

    /// <summary>Loads and registers everything (once).</summary>
    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_ready) return;
            _ready = true;
            var lib = ParticleLibrary.Shared;
            lib.SetAliases(MaterialAliases);
            foreach (var m in SmokeMaterials) lib.RadiusScales[m] = SmokeRadiusScale;
            // Smoke hangs 2-4 s in the file; its fades and growth are relative to the lifetime, so this plays them faster.
            foreach (var m in new[] { "particle/smoke1/smoke1", "particle/smoke1/smoke1_fade", "particle/vistasmokev1/vistasmokev1", "particle/vistasmokev1_min_depth_nearcull" })
                lib.LifetimeScales[m] = SmokeLifetimeScale;
            // vistasmokev1's sheet runs from smoke into fire frames: impacts only want the smoke.
            lib.FrameFilter = (key, rgb) => !key.Contains("vistasmoke") || rgb.X - rgb.Z < 30;
            lib.Load(MuzzleFile);
            lib.Load(ImpactFile);
            lib.Load(RaygunFile, ["bo3_raygun_impact", "bo3_raygun_muzzleflash"]);
            // The Gouda flash's ring is the one part the source leaves free: it would drift ahead of the gun.
            lib.LockToControlPoint("bo3_raygun_muzzleflash_ring");
            Blood.Register(lib);
            Dissolve.Register(lib);
            Lightning.Register(lib);
        }
    }

    /// <summary>A code-built system's shell (sizes in Source units, as the files' are: 0.0254 m each).</summary>
    static ParticleSystemDef Def(string name, int max, string material, float radius)
    {
        var d = new ParticleSystemDef { Name = name };
        d.Params["max_particles"] = max;
        d.Params["material"] = material;
        d.Params["radius"] = radius;
        d.Params["color"] = new Vector4(255);
        return d;
    }

    static ParticleFunction FadeOut(float min, float max) =>
        new("Alpha Fade Out Random", ("fade out time min", min), ("fade out time max", max), ("proportional 0/1", true));

    static ParticleFunction Trail(float minLength, float maxLength) =>
        new("render_sprite_trail", ("min length", minLength), ("max length", maxLength), ("length fade in time", 0f), ("animation rate", 0f));

    static ParticleFunction Sprites() => new("render_animated_sprites", new ParticleParams());

    /// <summary>
    /// The crackle around a Zap-dissolving body (dissolve_sparks.py, after Source's C_EntityDissolve): small bright
    /// sparks kicked mostly upward and soft glow blobs, a few at a time from points all over the body, and the tesla
    /// arcs, short bright streaks jumping off it.
    /// </summary>
    public static class Dissolve
    {
        public const string Spark = "dissolve_spark", Glow = "dissolve_glow", Arc = "dissolve_arc";
        const string ArcMaterial = "particle/lgtning.vmt";

        public static void Register(ParticleLibrary lib)
        {
            var spark = Def(Spark, 250, "particle/sparkles.vmt", 0.05f);
            spark.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)3)));
            spark.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 2f), ("speed_min", 0f), ("speed_max", 0f)),
                new("Velocity Random", ("speed_in_local_coordinate_system_min", new Vector3(-4, -4, 16)),
                    ("speed_in_local_coordinate_system_max", new Vector3(4, 4, 63))),
                new("Lifetime Random", ("lifetime_min", 0.4f), ("lifetime_max", 0.5f)),
                new("Radius Random", ("radius_min", 1.5f), ("radius_max", 3f)),
                new("Color Random", ("color1", new Vector4(220, 235, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 230f), ("alpha_max", 255f)),
            ]);
            spark.Operators.AddRange([new("Movement Basic", ("gravity", new Vector3(0, 0, -250)), ("drag", 0.1f)), FadeOut(0.15f, 0.25f)]);
            spark.Renderers.Add(Sprites());

            var glow = Def(Glow, 48, "particle/particle_glow_02.vmt", 0.1f);
            glow.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)2)));
            glow.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 2f), ("speed_min", 0f), ("speed_max", 0f)),
                new("Velocity Random", ("speed_in_local_coordinate_system_min", new Vector3(-4, -4, -63)),
                    ("speed_in_local_coordinate_system_max", new Vector3(4, 4, 126))),
                new("Lifetime Random", ("lifetime_min", 0.1f), ("lifetime_max", 0.1f)),
                new("Radius Random", ("radius_min", 12f), ("radius_max", 24f)),
                new("Color Random", ("color1", new Vector4(200, 225, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 220f), ("alpha_max", 255f)),
            ]);
            glow.Operators.Add(FadeOut(0.05f, 0.1f));
            glow.Renderers.Add(Sprites());

            var arc = Def(Arc, 60, ArcMaterial, 1f);
            arc.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)3)));
            arc.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 6f), ("speed_min", 250f), ("speed_max", 500f),
                    ("speed_random_exponent", 0.7f)),
                new("Lifetime Random", ("lifetime_min", 0.06f), ("lifetime_max", 0.12f)),
                new("Radius Random", ("radius_min", 1.5f), ("radius_max", 3f)),
                new("Sequence Random", ("sequence_min", 0), ("sequence_max", 0)),
                new("Trail Length Random", ("length_min", 0.05f), ("length_max", 0.12f)),
                new("Color Random", ("color1", new Vector4(150, 200, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 220f), ("alpha_max", 255f)),
            ]);
            arc.Operators.Add(FadeOut(0.04f, 0.08f));
            arc.Renderers.Add(Trail(6f, 32f));

            foreach (var def in new[] { spark, glow, arc }) lib.Definitions[def.Name] = def;
        }
    }

    /// <summary>
    /// The /smite lightning strike (lightning.py): a flash at the feet, a column of fast-falling bright trails (dense
    /// for the lowest 18 m so it always visibly reaches the victim, sparse on up to 90 m) and a crackle of arcs
    /// thrown out where it lands.
    /// </summary>
    public static class Lightning
    {
        public const string Flash = "smite_flash", Bolt = "smite_bolt", BoltSky = "smite_bolt_sky", Crackle = "smite_crackle";
        public static readonly string[] Strike = [Flash, Bolt, BoltSky, Crackle];
        const string BoltMaterial = "particle/lgtning.vmt";

        public static void Register(ParticleLibrary lib)
        {
            var flash = Def(Flash, 3, "particle/particle_glow_04.vmt", 60f);
            flash.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)3)));
            flash.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 0.4f), ("speed_min", 0f), ("speed_max", 0f)),
                new("Lifetime Random", ("lifetime_min", 0.12f), ("lifetime_max", 0.2f)),
                new("Radius Random", ("radius_min", 16f), ("radius_max", 26f)),
                new("Color Random", ("color1", new Vector4(210, 225, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 230f), ("alpha_max", 255f)),
            ]);
            flash.Operators.AddRange(
            [
                new("Radius Scale", ("start_time", 0f), ("end_time", 1f), ("radius_start_scale", 0.3f), ("radius_end_scale", 1.4f)),
                FadeOut(0.03f, 0.08f),
            ]);
            flash.Renderers.Add(Sprites());

            var crackle = Def(Crackle, 40, BoltMaterial, 1f);
            crackle.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)28)));
            crackle.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 3f), ("speed_min", 400f), ("speed_max", 900f),
                    ("speed_random_exponent", 0.6f)),
                new("Velocity Random", ("speed_in_local_coordinate_system_min", new Vector3(0, 0, 250)),
                    ("speed_in_local_coordinate_system_max", new Vector3(0, 0, 650))),
                new("Lifetime Random", ("lifetime_min", 0.12f), ("lifetime_max", 0.28f)),
                new("Radius Random", ("radius_min", 2f), ("radius_max", 4f)),
                new("Sequence Random", ("sequence_min", 0), ("sequence_max", 0)),
                new("Trail Length Random", ("length_min", 0.03f), ("length_max", 0.08f)),
                new("Color Random", ("color1", new Vector4(180, 210, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 220f), ("alpha_max", 255f)),
            ]);
            crackle.Operators.AddRange([new("Movement Basic", ("gravity", new Vector3(0, 0, -300)), ("drag", 0.05f)), FadeOut(0.4f, 0.7f)]);
            crackle.Renderers.Add(Trail(4f, 52f));

            foreach (var def in new[] { flash, BoltSegment(Bolt, 90, 70, 3f, 700f), BoltSegment(BoltSky, 50, 40, 700f, 3543f), crackle })
                lib.Definitions[def.Name] = def;
        }

        /// <summary>One stretch of the falling column, <paramref name="low"/>..<paramref name="high"/> up: each trail
        /// only falls a few metres in its life, so how far down the bolt reaches is where they start.</summary>
        static ParticleSystemDef BoltSegment(string name, int max, int count, float low, float high)
        {
            var d = Def(name, max, BoltMaterial, 1f);
            d.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)count)));
            d.Initializers.AddRange(
            [
                new("Position Modify Offset Random", ("offset min", new Vector3(-3, -3, low)), ("offset max", new Vector3(3, 3, high)),
                    ("offset in local space 0/1", true)),
                new("Velocity Random", ("speed_in_local_coordinate_system_min", new Vector3(-3, -3, -2600)),
                    ("speed_in_local_coordinate_system_max", new Vector3(3, 3, -1400))),
                new("Lifetime Random", ("lifetime_min", 0.14f), ("lifetime_max", 0.18f)),
                new("Radius Random", ("radius_min", 9f), ("radius_max", 18f)),
                new("Sequence Random", ("sequence_min", 0), ("sequence_max", 0)),
                new("Trail Length Random", ("length_min", 0.15f), ("length_max", 0.35f)),
                new("Color Random", ("color1", new Vector4(180, 210, 255, 255)), ("color2", new Vector4(255))),
                new("Alpha Random", ("alpha_min", 230f), ("alpha_max", 255f)),
            ]);
            d.Operators.Add(FadeOut(0.06f, 0.08f));
            d.Renderers.Add(Trail(55f, 320f));
            return d;
        }
    }

    /// <summary>Blood for gibs and deaths (blood.py): a pulsing spurt for a gib to pump out as it tumbles, a burst of
    /// streaks and a few red puffs where someone died.</summary>
    public static class Blood
    {
        public const string Spurt = "gore_blood_spurt", Burst = "gore_blood_burst", Cloud = "gore_blood_cloud";
        const string StreakMaterial = "particle/blood_mist/blood_mist.vmt";
        const string PuffMaterial = "particle/particle_smokegrenade.vmt";

        public static void Register(ParticleLibrary lib)
        {
            lib.Modules.Emitters["emit_spurt"] = EmitSpurt;
            foreach (var def in new[]
            {
                Streaks(Spurt, 0, (30, 150), (0.35f, 0.8f), (0.02f, 0.05f), (0.5f, 1.1f),
                    new ParticleFunction("emit_spurt", ("duration", 1.8f), ("peak_rate", 140f), ("beat_hz", 3.2f), ("decay", 1.4f))),
                Streaks(Burst, 90, (80, 380), (0.4f, 1f), (0.03f, 0.08f), (0.6f, 1.4f)),
                Puffs(),
            })
                lib.Definitions[def.Name] = def;
        }

        /// <summary>A heartbeat: rate = peak × fading envelope × pulse, for its duration (per anchor when it has several).</summary>
        static void EmitSpurt(ParticleEffect fx, ParticleParams p, EmitState state, float t, float dt)
        {
            float duration = p.F("duration", 2f);
            if (t >= duration)
            {
                state.Done = true;
                return;
            }
            float envelope = MathF.Pow(1f - t / duration, p.F("decay", 1.5f));
            float beat = MathF.Pow(MathF.Max(0f, MathF.Sin(2f * MathF.PI * p.F("beat_hz", 3f) * t)), 2f);
            int sources = fx.AnchorPoints?.Length ?? 1;
            state.Emitted += p.F("peak_rate", 100f) * sources * envelope * (0.12f + 0.88f * beat) * dt;
            int whole = (int)state.Emitted;
            state.Emitted -= whole;
            fx.Emit(whole);
        }

        static ParticleSystemDef Streaks(string name, int count, (float Min, float Max) speed, (float, float) life,
            (float, float) length, (float, float) radius, ParticleFunction emitter = null)
        {
            var d = Def(name, emitter == null ? count : 1200, StreakMaterial, 1f);
            d.Emitters.Add(emitter ?? new ParticleFunction("emit_instantaneously", ("num_to_emit", (object)count)));
            d.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 1.5f),
                    ("speed_min", speed.Min), ("speed_max", speed.Max), ("speed_random_exponent", 0.8f)),
                new("Velocity Random", ("speed_in_local_coordinate_system_min", new Vector3(0, 0, speed.Min * 0.3f)),
                    ("speed_in_local_coordinate_system_max", new Vector3(0, 0, speed.Max * 0.5f))),
                new("Lifetime Random", ("lifetime_min", life.Item1), ("lifetime_max", life.Item2)),
                new("Radius Random", ("radius_min", radius.Item1), ("radius_max", radius.Item2)),
                new("Sequence Random", ("sequence_min", 0), ("sequence_max", 31)),
                new("Trail Length Random", ("length_min", length.Item1), ("length_max", length.Item2)),
                // Past 255: brightens the dark blood texture.
                new("Color Random", ("color1", new Vector4(700, 110, 95, 255)), ("color2", new Vector4(980, 170, 140, 255))),
                new("Alpha Random", ("alpha_min", 210f), ("alpha_max", 255f)),
            ]);
            d.Operators.AddRange([new("Movement Basic", ("gravity", new Vector3(0, 0, -700)), ("drag", 0.015f)), FadeOut(0.25f, 0.45f)]);
            d.Renderers.Add(Trail(1f, 45f));
            return d;
        }

        static ParticleSystemDef Puffs()
        {
            var d = Def(Cloud, 12, PuffMaterial, 12f);
            d.Emitters.Add(new("emit_instantaneously", ("num_to_emit", (object)9)));
            d.Initializers.AddRange(
            [
                new("Position Within Sphere Random", ("distance_min", 0f), ("distance_max", 6f), ("speed_min", 15f), ("speed_max", 70f)),
                new("Lifetime Random", ("lifetime_min", 0.5f), ("lifetime_max", 1f)),
                new("Radius Random", ("radius_min", 9f), ("radius_max", 16f)),
                new("Rotation Random", ("rotation_offset_min", 0f), ("rotation_offset_max", 360f)),
                new("Alpha Random", ("alpha_min", 110f), ("alpha_max", 170f)),
                new("Color Random", ("color1", new Vector4(190, 8, 8, 255)), ("color2", new Vector4(110, 0, 0, 255))),
            ]);
            d.Operators.AddRange(
            [
                new("Movement Basic", ("gravity", new Vector3(0, 0, -80)), ("drag", 0.08f)),
                new("Radius Scale", ("start_time", 0f), ("end_time", 1f), ("radius_start_scale", 0.4f), ("radius_end_scale", 1.6f)),
                FadeOut(0.6f, 0.8f),
            ]);
            d.Renderers.Add(Sprites());
            return d;
        }
    }
}
