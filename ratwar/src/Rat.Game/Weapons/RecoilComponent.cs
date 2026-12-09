using Rat.Framework;

namespace Rat.Game;

/// <summary>
/// The player's camera recoil (recoil.py), on their controller: one per player, not per gun, so a kick keeps
/// settling after a weapon switch. A shot pushes a target displacement out (toward the mode's RecoilMax) that
/// drains back to zero; the applied offset chases the target quickly, so the view snaps up and eases down. Only the
/// change is added to the control rotation each frame, so mouse look keeps working and nothing is left over.
/// </summary>
public partial class RecoilComponent : ActorComponent
{
    float _targetPitch, _targetYaw, _pitch, _yaw, _appliedPitch, _appliedYaw;
    float _recovery = 6f, _kickSpeed = 120f;

    /// <summary>Degrees of kick currently applied (+ pitch is up).</summary>
    public float Pitch => _pitch;
    public float Yaw => _yaw;

    public RecoilComponent()
    {
        PrimaryComponentTick.CanEverTick = true;
    }

    /// <summary>One shot's worth of recoil from the firing mode's settings.</summary>
    public void Kick(WeaponFireMode mode, Random random = null)
    {
        _recovery = mode.RecoilRecovery;
        _kickSpeed = mode.RecoilKickSpeed;
        float limit = mode.RecoilMax;
        _targetPitch = MathF.Min(limit, _targetPitch + mode.RecoilPitch);
        if (mode.RecoilYaw != 0)
        {
            float kick = ((random ?? Random.Shared).NextSingle() * 2f - 1f) * mode.RecoilYaw;
            _targetYaw = Math.Clamp(_targetYaw + kick, -limit, limit);
        }
    }

    /// <summary>Forgets all recoil (a new life: the respawn sets the view outright).</summary>
    public void Reset() => _targetPitch = _targetYaw = _pitch = _yaw = _appliedPitch = _appliedYaw = 0;

    public override void TickComponent(float deltaSeconds)
    {
        base.TickComponent(deltaSeconds);
        float drain = _recovery * deltaSeconds;
        _targetPitch = Toward(_targetPitch, 0, drain);
        _targetYaw = Toward(_targetYaw, 0, drain);
        float chase = _kickSpeed * deltaSeconds;
        _pitch = Toward(_pitch, _targetPitch, chase);
        _yaw = Toward(_yaw, _targetYaw, chase);

        float dPitch = _pitch - _appliedPitch, dYaw = _yaw - _appliedYaw;
        if ((dPitch == 0 && dYaw == 0) || Owner is not Controller controller) return;
        var rotation = controller.ControlRotation;
        float before = rotation.Pitch;
        float min = -89f, max = 89f;
        if (controller is PlayerController pc)
        {
            min = pc.MinPitch;
            max = pc.MaxPitch;
        }
        rotation.Pitch = Math.Clamp(rotation.Pitch + dPitch, min, max);
        rotation.Yaw -= dYaw;   // Python's yaw grows to the right, the engine's to the left
        controller.ControlRotation = rotation;
        _appliedPitch += rotation.Pitch - before;   // what the clamp allowed, so nothing sticks
        _appliedYaw = _yaw;
    }

    static float Toward(float value, float goal, float step) => value < goal ? MathF.Min(goal, value + step) : MathF.Max(goal, value - step);
}
