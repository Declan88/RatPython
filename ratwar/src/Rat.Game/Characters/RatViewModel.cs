using System.Numerics;
using Rat.Animation;
using Rat.Assets;
using Rat.Framework;
using Rat.Graphics;

namespace Rat.Game;

/// <summary>Loads a weapon's animation files onto a model's skeleton, one clip per (file, rig, name, speed).</summary>
public static class WeaponClips
{
    /// <summary>The clip <paramref name="spec"/> names, merged onto <paramref name="part"/>'s skeleton (null when the
    /// file or clip is missing). <paramref name="timeScale"/> stretches its timeline (a faster draw is below 1).</summary>
    public static AnimationClip Load(SkeletalMeshComponent part, WeaponClip spec, float timeScale = 1f)
    {
        if (part?.Animation == null || spec == null || string.IsNullOrEmpty(spec.Path)) return null;
        if (GltfLoader.FindClip(spec.Path, spec.Skin, spec.Clip) is not { } found) return null;
        string name = $"{spec.Path}|{found.Name}|{timeScale}";
        if (part.Animation.Clip(name) is { } loaded) return loaded;
        part.LoadClips(spec.Path, new Dictionary<string, string> { [found.Name] = name }, timeScale);
        return part.Animation.Clip(name);
    }
}

/// <summary>
/// The local player's first-person arms and gun (viewmodel.py): skinned models on the viewmodel layer, glued to the
/// camera each frame once its view is final (<see cref="PlayerCameraManager.CameraUpdated"/>), drawn with their own
/// field of view and depth so they never clip into walls.
///
/// Each weapon's parts load the first time it's shown and are only hidden after that, so switching back is instant.
/// They play what the weapon is doing (<see cref="RatWeapon.Action"/>): a one-shot state (draw, shoot, reload) plays
/// once and drops back to idle. The gun lags behind fast turns and settles back (sway), pivoting where it's held.
/// </summary>
public partial class RatViewModel : ActorComponent
{
    const float SwayEpsilon = 1e-3f;
    public const string ArmsTintMask = "textures/rat/rat_d_c.png";

    sealed class Parts
    {
        public SkeletalMeshComponent Arms;
        public readonly List<SkeletalMeshComponent> Gun = new();
        /// <summary>Per state, the clip for each of <see cref="All"/>.</summary>
        public readonly Dictionary<string, AnimationClip[]> Clips = new();
        public readonly List<SkeletalMeshComponent> All = new();
    }

    readonly Dictionary<RatWeapon, Parts> _primed = new();
    RatWeapon _weapon;
    Parts _parts;
    int _actionCount = -1;
    bool _oneShot, _shown;
    float _swayYaw, _swayPitch;
    float? _lastYaw, _lastPitch;
    Matrix4x4 _local = Matrix4x4.Identity;
    PlayerCameraManager _camera;
    Vector3? _tint;

    public RatViewModel()
    {
        PrimaryComponentTick.CanEverTick = true;
        PrimaryComponentTick.Group = TickGroup.PrePhysics;
    }

    public RatCharacter Character => Owner as RatCharacter;
    /// <summary>On screen this frame.</summary>
    public bool IsShown => _shown;
    /// <summary>The state playing (idle, draw, shoot...), for tests and debugging.</summary>
    public string State { get; private set; }

    /// <summary>The arms' fur colour (every primed weapon's, so a switch never shows the wrong one).</summary>
    public Vector3? Tint
    {
        get => _tint;
        set
        {
            _tint = value;
            foreach (var p in _primed.Values)
                if (p.Arms != null) p.Arms.Tint = value;
        }
    }

    /// <summary>Follows the camera of whoever controls the rat, if they're local.</summary>
    public override void TickComponent(float deltaSeconds)
    {
        base.TickComponent(deltaSeconds);
        var pcm = (Character?.Controller as PlayerController) is { IsLocalController: true } pc ? pc.PlayerCameraManager : null;
        if (pcm == _camera) return;
        if (_camera != null) _camera.CameraUpdated -= OnCameraUpdated;
        _camera = pcm;
        if (_camera != null) _camera.CameraUpdated += OnCameraUpdated;
        else Show(false);
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (_camera != null) _camera.CameraUpdated -= OnCameraUpdated;
        _camera = null;
        base.EndPlay(reason);
    }

    void OnCameraUpdated(PlayerCameraManager pcm, float dt)
    {
        var rat = Character;
        var weapon = rat?.Weapon;
        bool visible = rat != null && pcm.ViewTarget == rat && !rat.ThirdPerson && !rat.IsDead && weapon is { IsEquipped: true };
        var view = pcm.CameraCache;
        float yaw = MathF.Atan2(view.Forward.X, -view.Forward.Z) * 180f / MathF.PI;
        float pitch = MathF.Asin(Math.Clamp(view.Forward.Y, -1f, 1f)) * 180f / MathF.PI;
        if (!visible)
        {
            Show(false);
            // Keep following the look while hidden, so showing it again doesn't see one huge turn.
            (_lastYaw, _lastPitch) = (yaw, pitch);
            if (weapon != null) _actionCount = weapon.ActionCount;
            return;
        }
        if (weapon != _weapon) SetWeapon(weapon);
        if (_parts == null) return;
        bool appearing = !_shown;
        Show(true);
        if (appearing) PlayState("idle");
        if (weapon.ActionCount != _actionCount)
        {
            _actionCount = weapon.ActionCount;
            PlayState(weapon.Action);
        }
        else if (_oneShot && (_parts.All[0].Animation?.Base.IsFinished ?? true)) PlayState("idle");

        foreach (var part in _parts.All) part.Advance(dt);
        UpdateSway(weapon, yaw, pitch, dt);
        _local = ScopeShift(weapon, LocalMatrix(weapon));
        var world = _local * CameraToWorld(view.Location, view.Rotation);
        // Fully scoped, the overlay is the view: the gun stops drawing but keeps animating (muzzle, scope point).
        bool drawn = !weapon.IsScoped;
        foreach (var part in _parts.All)
        {
            part.SetRenderMatrix(world);
            if (part.Visible != drawn) part.Visible = drawn;
        }

        if (RenderScene.Of(World)?.Scene is { } scene)
        {
            float aspect = Engine.Instance?.Viewport?.Window is { Height: > 0 } w ? w.Width / (float)w.Height : 16f / 9f;
            scene.ViewmodelFov = weapon.ViewmodelFovY(aspect, view.FieldOfView, pcm.DefaultFOV);
        }
    }

    static Matrix4x4 CameraToWorld(Vector3 location, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(location);

    /// <summary>The rig in camera space: authored facing +Z from the eye, turned to face the view (-Z), shifted by the
    /// weapon's offset, then swayed about its pivot.</summary>
    Matrix4x4 LocalMatrix(RatWeapon weapon)
    {
        var local = Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(weapon.ViewmodelOffset);
        if (MathF.Abs(_swayYaw) > SwayEpsilon || MathF.Abs(_swayPitch) > SwayEpsilon)
        {
            const float rad = MathF.PI / 180f;
            local *= Matrix4x4.CreateTranslation(-weapon.SwayPivot)
                * Matrix4x4.CreateRotationY(_swayYaw * rad)
                * Matrix4x4.CreateRotationX(_swayPitch * rad)
                * Matrix4x4.CreateTranslation(weapon.SwayPivot);
        }
        return local;
    }

    /// <summary>Moves the gun so its scope point slides toward the eye as the weapon scopes in (at fully scoped the
    /// point is the eye; the gun is hidden by then).</summary>
    Matrix4x4 ScopeShift(RatWeapon weapon, Matrix4x4 local)
    {
        float amount = weapon.ScopeAmount;
        if (amount <= 0 || string.IsNullOrEmpty(weapon.ViewmodelScopeBone) || _parts.Gun.Count == 0) return local;
        if (_parts.Gun[0].JointModelMatrix(weapon.ViewmodelScopeBone) is not { } bone) return local;
        var point = Vector3.Transform(weapon.ViewmodelScopeOffset, bone * local);
        return local * Matrix4x4.CreateTranslation(-point * amount);
    }

    /// <summary>The lag behind this frame's turn (a right turn leaves the gun behind to the left, looking up leaves
    /// it low), clamped, then a per-frame decay back to centre.</summary>
    void UpdateSway(RatWeapon weapon, float yaw, float pitch, float dt)
    {
        if (_lastYaw is not { } lastYaw || _lastPitch is not { } lastPitch)
        {
            (_lastYaw, _lastPitch) = (yaw, pitch);
            return;
        }
        float dyaw = yaw - lastYaw;
        if (dyaw > 180f) dyaw -= 360f;
        else if (dyaw < -180f) dyaw += 360f;
        float dpitch = pitch - lastPitch;
        (_lastYaw, _lastPitch) = (yaw, pitch);
        _swayYaw = Math.Clamp(_swayYaw + dyaw * weapon.SwayGain.X, -weapon.SwayMax.X, weapon.SwayMax.X);
        _swayPitch = Math.Clamp(_swayPitch - dpitch * weapon.SwayGain.Y, -weapon.SwayMax.Y, weapon.SwayMax.Y);
        float decay = MathF.Max(0f, 1f - weapon.SwayDecay * dt);
        _swayYaw *= decay;
        _swayPitch *= decay;
    }

    // ------------------------------------------------------------------ parts

    void SetWeapon(RatWeapon weapon)
    {
        Show(false);
        _weapon = weapon;
        _parts = null;
        if (weapon == null) return;
        if (!_primed.TryGetValue(weapon, out _parts)) _parts = _primed[weapon] = Prime(weapon);
        _oneShot = false;
        State = null;
    }

    /// <summary>Whether <paramref name="weapon"/>'s parts are loaded.</summary>
    public bool IsPrimed(RatWeapon weapon) => _primed.ContainsKey(weapon);

    /// <summary>Loads a carried weapon's arms, gun and clips now, hidden, so the first switch to it doesn't
    /// (Python's equip_viewmodel(activate=False)).</summary>
    public void PrimeWeapon(RatWeapon weapon)
    {
        if (weapon != null && !_primed.ContainsKey(weapon)) _primed[weapon] = Prime(weapon);
    }

    /// <summary>Loads the weapon's arms and gun and their clips (once per weapon).</summary>
    Parts Prime(RatWeapon weapon)
    {
        var parts = new Parts();
        if (string.IsNullOrEmpty(weapon.ViewmodelModel)) return null;
        parts.Arms = AddPart(weapon.ViewmodelModel, weapon.ViewmodelArmsSkin, null, ArmsTintMask);
        if (parts.Arms != null) parts.Arms.Tint = _tint;
        string gunPath = weapon.ViewmodelGunPath;
        if (gunPath == weapon.ViewmodelModel && weapon.ViewmodelGunSkin == weapon.ViewmodelArmsSkin)
        {
            if (parts.Arms != null) parts.Gun.Add(parts.Arms);   // one rig holds both
        }
        else if (AddPart(gunPath, weapon.ViewmodelGunSkin, weapon.ViewmodelGunNodes, null, weapon) is { } gun) parts.Gun.Add(gun);
        if (parts.Arms != null) parts.All.Add(parts.Arms);
        foreach (var g in parts.Gun)
            if (!parts.All.Contains(g)) parts.All.Add(g);
        if (parts.All.Count == 0) return null;

        // The gun rig's clip plays on the arms too: it's the arms' rig plus the weapon's bones.
        foreach (var (state, spec) in weapon.ViewmodelAnimations)
        {
            float timeScale = state == "draw" ? 1f / weapon.DrawSpeed : 1f;
            parts.Clips[state] = parts.All.Select(p => WeaponClips.Load(p, spec, timeScale)).ToArray();
        }
        return parts;
    }

    SkeletalMeshComponent AddPart(string model, int skin, List<string> nodes, string tintMask, RatWeapon weapon = null)
    {
        var part = Owner.AddComponent<SkeletalMeshComponent>($"Viewmodel_{_primed.Count}_{model}_{skin}_{nodes?[0]}");
        part.Skin = skin;
        part.Nodes = nodes is { Count: > 0 } ? nodes : null;
        part.MaterialAlphaModes = weapon?.ViewmodelAlphaModes;
        part.NodeAlphaModes = weapon?.ViewmodelNodeAlphaModes;
        part.TintMask = tintMask;
        part.CastShadow = false;
        part.SpecularOverride = 0f;   // flat, as the Python game draws first-person models
        part.Visible = false;
        part.Layer = RenderLayer.Viewmodel;
        part.SetComponentTickEnabled(false);   // posed by the camera update, after the weapon has acted
        part.Model = model;
        part.EnsureLoaded();
        if (part.Animation == null)
        {
            part.DestroyComponent();
            return null;
        }
        part.Layer = RenderLayer.Viewmodel;
        return part;
    }

    void Show(bool shown)
    {
        if (_shown == shown) return;
        _shown = shown;
        foreach (var p in _primed.Values)
            if (p != null)
                foreach (var part in p.All) part.Visible = shown && p == _parts;
    }

    /// <summary>Plays <paramref name="state"/> on every part (idle when the weapon has no clip for it). A one-shot
    /// starts from the top with no fade, even if it's already playing (a shot fired mid-recoil).</summary>
    void PlayState(string state)
    {
        if (_parts == null || _weapon == null) return;
        if (!_parts.Clips.ContainsKey(state)) state = "idle";
        bool oneShot = _weapon.ViewmodelOneShotStates.Contains(state);
        _oneShot = oneShot;
        State = state;
        if (!_parts.Clips.TryGetValue(state, out var clips)) return;
        for (int i = 0; i < _parts.All.Count; i++)
        {
            var anim = _parts.All[i].Animation;
            if (clips[i] == null || anim == null) continue;
            if (oneShot) anim.Play(clips[i], blend: 0f, loop: false, restart: true);
            else anim.Play(clips[i]);
        }
    }

    // ------------------------------------------------------------------ muzzle

    /// <summary>Where <paramref name="weapon"/>'s first-person muzzle is for a view from <paramref name="eye"/> along
    /// <paramref name="aim"/>, or null when the first-person gun isn't on screen.</summary>
    public Vector3? MuzzleLocation(RatWeapon weapon, Vector3 eye, Vector3 aim)
    {
        if (!_shown || weapon != _weapon || _parts is not { Gun.Count: > 0 } || string.IsNullOrEmpty(weapon.ViewmodelMuzzleBone)) return null;
        if (_parts.Gun[0].JointModelMatrix(weapon.ViewmodelMuzzleBone) is not { } bone) return null;
        var up = MathF.Abs(aim.Y) < 0.999f ? Vector3.UnitY : Vector3.UnitZ;
        Matrix4x4.Invert(Matrix4x4.CreateLookAt(eye, eye + aim, up), out var cameraToWorld);
        return Vector3.Transform(weapon.ViewmodelMuzzleOffset, bone * _local * cameraToWorld);
    }
}
