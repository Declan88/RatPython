using System.Numerics;
using Rat.Audio;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// Aiming down a scope (weapons_base.py's ADS): holding the aim button eases the first-person gun toward its scope
/// point and narrows the camera's field of view to <see cref="ScopeFov"/>; once fully in, the gun is hidden and the
/// scope overlay replaces the crosshair. Spread scales by <see cref="ScopeAccuracyMultiplier"/> along the way.
/// Working the bolt kicks you back out of the scope.
/// </summary>
public partial class RatWeapon
{
    [Property(Category = "Scope")] public bool HasScope;
    /// <summary>The first-person gun bone the eye moves to, and the point in its frame (bone units).</summary>
    [Property(Category = "Scope")] public string ViewmodelScopeBone;
    [Property(Category = "Scope")] public Vector3 ViewmodelScopeOffset;
    /// <summary>Seconds to ease fully in or out.</summary>
    [Property(Category = "Scope", Min = 0.001)] public float ScopeTime = 0.2f;
    /// <summary>Vertical field of view once fully scoped.</summary>
    [Property(Category = "Scope", Min = 1, Max = 170)] public float ScopeFov = 20f;
    /// <summary>Spread multiplier once fully scoped (0: perfectly accurate).</summary>
    [Property(Category = "Scope", Min = 0)] public float ScopeAccuracyMultiplier = 1f;
    [Property(Category = "Scope")] public string ScopeZoomInSound;
    [Property(Category = "Scope")] public string ScopeZoomOutSound;

    float _scopeBlend;
    bool _wasAiming;

    /// <summary>How far into the scope (0 hip fire .. 1 fully scoped), eased.</summary>
    public float ScopeAmount => _scopeBlend * _scopeBlend * (3f - 2f * _scopeBlend);
    /// <summary>Fully in: the gun is hidden and the overlay shows.</summary>
    public bool IsScoped => HasScope && _scopeBlend >= 0.999f;

    /// <summary>Eases toward scoped while <paramref name="aiming"/> (never while racking), playing the zoom sound when
    /// aiming starts or stops. Returns <see cref="ScopeAmount"/>.</summary>
    public float UpdateScope(bool aiming, float deltaSeconds)
    {
        if (!HasScope)
        {
            _scopeBlend = 0;
            return 0;
        }
        if (IsRacking) aiming = false;
        if (aiming != _wasAiming)
        {
            _wasAiming = aiming;
            string sound = aiming ? ScopeZoomInSound : ScopeZoomOutSound;
            // Feedback for the one looking through it: flat, in both ears.
            if (!string.IsNullOrEmpty(sound) && OwnerCharacter?.IsLocallyControlled == true)
                GameplayStatics.PlaySound2D(World, sound, new SoundParams());
        }
        float step = deltaSeconds / ScopeTime;
        _scopeBlend = aiming ? MathF.Min(1f, _scopeBlend + step) : MathF.Max(0f, _scopeBlend - step);
        return ScopeAmount;
    }

    /// <summary>Out of the scope at once (put away, died).</summary>
    void ResetScope()
    {
        _scopeBlend = 0;
        _wasAiming = false;
    }

    /// <summary>The spread multiplier for how far into the scope the shooter is.</summary>
    float ScopeSpreadScale => HasScope ? 1f + (ScopeAccuracyMultiplier - 1f) * ScopeAmount : 1f;
}

/// <summary>Narrows the field of view as the pawn's weapon scopes in (app.py's camera.fov easing).</summary>
public partial class ScopeZoomModifier : CameraModifier
{
    public override bool ModifyCamera(float deltaSeconds, ref CameraView view)
    {
        if (CameraOwner?.PCOwner?.Pawn is RatCharacter { Weapon: { HasScope: true } weapon } rat && CameraOwner.ViewTarget == rat)
            view.FieldOfView += (weapon.ScopeFov - view.FieldOfView) * weapon.ScopeAmount;
        return false;
    }
}
