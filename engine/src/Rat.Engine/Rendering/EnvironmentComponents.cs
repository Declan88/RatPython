using System.Numerics;
using Rat.Graphics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>Base for components that push state into the world's <see cref="RenderScene"/> while registered.</summary>
public abstract partial class RenderStateComponent : SceneComponent
{
    protected RenderScene Scene { get; private set; }

    public override void OnRegister()
    {
        Scene = RenderScene.Of(World);
        base.OnRegister();   // runs OnUpdateTransform
        if (Scene != null) AddToScene(Scene);
    }

    public override void OnUnregister()
    {
        if (Scene != null) RemoveFromScene(Scene);
        Scene = null;
        base.OnUnregister();
    }

    protected abstract void AddToScene(RenderScene scene);
    protected abstract void RemoveFromScene(RenderScene scene);
    /// <summary>A property, the transform or visibility changed while registered.</summary>
    protected virtual void Refresh(RenderScene scene) { }

    protected override void OnUpdateTransform()
    {
        base.OnUpdateTransform();
        if (Scene != null) Refresh(Scene);
    }

    protected internal override void OnVisibilityChanged()
    {
        base.OnVisibilityChanged();
        if (Scene != null) Refresh(Scene);
    }

    public override void PostEditChange(RatProperty property)
    {
        base.PostEditChange(property);
        if (Scene != null) Refresh(Scene);
    }
}

/// <summary>The sun: parallel light along the component's forward (-Z). One per world; the last registered wins.</summary>
public partial class DirectionalLightComponent : RenderStateComponent
{
    [Property(Category = "Light")] public Vector3 LightColor = Vector3.One;
    [Property(Category = "Light", Min = 0)] public float Intensity = 1f;

    public DirectionalLightComponent()
    {
        Mobility = Mobility.Stationary;
    }

    protected override void AddToScene(RenderScene scene) => scene.SetSun(this);
    protected override void RemoveFromScene(RenderScene scene) => scene.ClearSun(this);
    protected override void Refresh(RenderScene scene)
    {
        if (scene.Sun == this) scene.SunChanged();
    }
}

/// <summary>
/// A point light. Static and stationary lights are baked into lightmaps (static geometry reads them from there);
/// every light also lights movable objects in real time (the nearest 16 per object).
/// </summary>
public partial class PointLightComponent : RenderStateComponent
{
    [Property(Category = "Light")] public Vector3 LightColor = Vector3.One;
    [Property(Category = "Light", Min = 0)] public float Intensity = 1f;
    /// <summary>Distance where the light fades to nothing, in meters.</summary>
    [Property(Category = "Light", Min = 0.01)] public float AttenuationRadius = 8f;
    /// <summary>Static geometry blocks this light in the bake (point light shadow maps).</summary>
    [Property(Category = "Light")] public bool CastStaticShadows;

    public PointLightComponent()
    {
        Mobility = Mobility.Stationary;
    }

    protected override void AddToScene(RenderScene scene) => scene.AddLight(this);
    protected override void RemoveFromScene(RenderScene scene) => scene.RemoveLight(this);
    protected override void Refresh(RenderScene scene) => scene.LightsChanged(this);
}

/// <summary>
/// The sky and the ambient light taken from it: an equirectangular image (LDR or .hdr) drawn behind everything,
/// whose hemisphere colours and spherical harmonics light everything not lightmapped.
/// </summary>
public partial class SkyLightComponent : RenderStateComponent
{
    [Property(Category = "Sky")] public string SkyTexture = "";
    [Property(Category = "Sky", Min = 0)] public float Exposure = 1f;
    /// <summary>Scales only the ambient light, not the visible sky.</summary>
    [Property(Category = "Sky", Min = 0)] public float AmbientIntensity = 1f;
    /// <summary>Lays the image flat on the screen as authored, with this many degrees of its height in view (180:
    /// all of it), instead of seeing it through the camera's lens: a wide, unstretched backdrop. 0: off.</summary>
    [Property(Category = "Sky", Min = 0, Max = 180)] public float FlatSpan;
    /// <summary>Turns the sky (and the light it gives) about the vertical, in degrees a second.</summary>
    [Property(Category = "Sky")] public float SpinSpeed;

    EquirectSky _sky;
    string _loaded;
    float _spin;

    public SkyLightComponent()
    {
        PrimaryComponentTick.CanEverTick = true;
    }

    public override void TickComponent(float deltaSeconds)
    {
        base.TickComponent(deltaSeconds);
        if (SpinSpeed == 0 || Scene == null) return;
        _spin = (_spin + SpinSpeed * deltaSeconds) % 360f;
        Scene.Scene.SkyYawDegrees = BaseYaw + _spin;
    }

    float BaseYaw => Rotator.FromQuaternion(WorldRotation).Yaw;

    protected override void AddToScene(RenderScene scene) => Refresh(scene);

    protected override void RemoveFromScene(RenderScene scene)
    {
        var s = scene.Scene;
        if (_sky != null && s.Sky == _sky.Texture) s.Sky = null;
        s.SkyFlatSpan = null;
        _sky?.Texture.Dispose();
        _sky = null;
        _loaded = null;
    }

    protected override void Refresh(RenderScene scene)
    {
        if (_loaded != SkyTexture)
        {
            _sky?.Texture.Dispose();
            _sky = string.IsNullOrEmpty(SkyTexture) ? null : EquirectSky.Load(SkyTexture);
            _loaded = SkyTexture;
        }
        var s = scene.Scene;
        s.AmbientIntensity = AmbientIntensity;
        if (_sky == null)
        {
            s.Sky = null;
            return;
        }
        s.Sky = _sky.Texture;
        s.SkyIsHdr = _sky.IsHdr;
        s.SkyExposure = Exposure;
        s.SkyColor = _sky.SkyColor * Exposure;
        s.GroundColor = _sky.GroundColor * Exposure;
        s.EnvironmentSh = _sky.Sh.Select(c => c * Exposure).ToArray();
        s.SkyYawDegrees = BaseYaw + _spin;
        s.SkyFlatSpan = FlatSpan > 0 ? FlatSpan : null;
    }
}

/// <summary>Source-style linear distance fog.</summary>
public partial class DistanceFogComponent : RenderStateComponent
{
    /// <summary>Display-space colour, 0..1 (values above 1 are read as 0..255).</summary>
    [Property(Category = "Fog")] public Vector3 FogColor = new(0.5f);
    [Property(Category = "Fog", Min = 0)] public float StartDistance = 40f;
    [Property(Category = "Fog", Min = 0)] public float EndDistance = 400f;
    [Property(Category = "Fog", Min = 0, Max = 1)] public float MaxDensity = 1f;
    /// <summary>How much the fog covers the sky.</summary>
    [Property(Category = "Fog", Min = 0, Max = 1)] public float SkyDensity;

    protected override void AddToScene(RenderScene scene) => Refresh(scene);

    protected override void RemoveFromScene(RenderScene scene) => scene.Scene.Fog = null;

    protected override void Refresh(RenderScene scene)
    {
        if (!IsVisibleInWorld)
        {
            scene.Scene.Fog = null;
            return;
        }
        var c = FogColor;
        if (MathF.Max(c.X, MathF.Max(c.Y, c.Z)) > 1f) c /= 255f;
        scene.Scene.Fog = new FogSettings
        {
            Color = c, Start = StartDistance, End = EndDistance,
            MaxDensity = Math.Clamp(MaxDensity, 0f, 1f), SkyDensity = Math.Clamp(SkyDensity, 0f, 1f),
        };
    }
}

// ---------------------------------------------------------------- placeable actors

[RatClass(Placeable = true, Category = "Lights")]
public partial class DirectionalLight : Actor
{
    public DirectionalLightComponent Light { get; }
    public DirectionalLight() => Light = CreateDefaultSubobject<DirectionalLightComponent>("Light");
}

[RatClass(Placeable = true, Category = "Lights")]
public partial class PointLight : Actor
{
    public PointLightComponent Light { get; }
    public PointLight() => Light = CreateDefaultSubobject<PointLightComponent>("Light");
}

[RatClass(Placeable = true, Category = "Lights")]
public partial class SkyLight : Actor
{
    public SkyLightComponent Light { get; }
    public SkyLight() => Light = CreateDefaultSubobject<SkyLightComponent>("Light");
}

[RatClass(Placeable = true, Category = "Visual Effects")]
public partial class DistanceFog : Actor
{
    public DistanceFogComponent Fog { get; }
    public DistanceFog() => Fog = CreateDefaultSubobject<DistanceFogComponent>("Fog");
}
