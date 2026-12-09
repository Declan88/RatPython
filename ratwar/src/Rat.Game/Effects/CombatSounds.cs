using Rat.Audio;
using Rat.Framework;

namespace Rat.Game;

/// <summary>
/// The sounds of fighting, driven by <see cref="ShotEvents"/> and the game state's kills (weapons and modes never
/// play sounds themselves): gunshots from the muzzle, gun-handling sounds on their animation frames, and for the local
/// player a hitmarker and a kill sound, flat in both ears (feedback for us, not sounds in the world).
/// </summary>
public partial class CombatSounds : WorldSubsystem
{
    public string HitmarkerSound = "audio/player/hitmarker.wav";
    public float HitmarkerGain = 10f;
    /// <summary>A headshot's hitmarker plays this much faster (higher).</summary>
    public float HeadshotPitch = 1.45f;
    public string KillSound = "audio/player/kill.wav";
    public float KillGain = 4f;

    ShotEvents _events;
    RatGameState _state;
    Shot _lastHitShot;
    readonly Dictionary<RatWeapon, List<TimerHandle>> _handling = new();

    public static CombatSounds Of(World world) => world?.GetSubsystem<CombatSounds>();

    public override void OnWorldBeginPlay()
    {
        _events = ShotEvents.Of(World);
        if (_events != null)
        {
            _events.ShotFired += OnShot;
            _events.Hit += OnHit;
            _events.Equipped += w => StartHandling(w, "draw");
            _events.ReloadStarted += w => StartHandling(w, "reload");
            _events.Unequipped += StopHandling;
        }
        World.GameStateChanged += WatchState;   // a client's arrives from the host
        WatchState(World.GameState);
    }

    void WatchState(GameState state)
    {
        if (_state != null) _state.KillOccurred -= OnKill;
        _state = state as RatGameState;
        if (_state != null) _state.KillOccurred += OnKill;
    }

    public override void Deinitialize()
    {
        if (World != null) World.GameStateChanged -= WatchState;
        WatchState(null);
        _events = null;
        _handling.Clear();
    }

    static bool IsLocal(Controller c) => c is PlayerController { IsLocalController: true };

    void OnShot(Shot shot)
    {
        var mode = shot.Mode;
        if (string.IsNullOrEmpty(mode.FireSound)) return;
        GameplayStatics.PlaySoundAtLocation(World, mode.FireSound, shot.Muzzle, new SoundParams
        {
            Volume = mode.FireVolume, Gain = mode.FireGain,
            Attenuation = new SoundAttenuation(mode.FireMinDistance, mode.FireMaxDistance, SoundFalloff.Inverse, muffle: true),
            Follow = shot.Weapon.Owner?.RootComponent,
            // Each shot cuts the last one off rather than stacking voices.
            Concurrency = shot.Weapon,
        });
    }

    /// <summary>One hitmarker per trigger pull, however many pellets or victims it struck; higher for a headshot.</summary>
    void OnHit(ShotHit hit)
    {
        var shot = hit.Shot;
        if (shot == _lastHitShot || !IsLocal(shot.Weapon.OwnerCharacter?.Controller)) return;
        _lastHitShot = shot;
        bool headshot = shot.Pellets.Exists(p => p.Victim != null && p.Headshot);
        GameplayStatics.PlaySound2D(World, HitmarkerSound, new SoundParams
        {
            Gain = HitmarkerGain, Pitch = headshot ? HeadshotPitch : 1f, Concurrency = HitmarkerSound,
        });
    }

    void OnKill(KillInfo kill)
    {
        if (kill.IsSuicide || !IsLocal(kill.Killer?.Owner as Controller)) return;
        if (kill.DamageType is SmiteDamage) return;   // the strike's thunder is the sound of that kill
        GameplayStatics.PlaySound2D(World, KillSound, new SoundParams { Gain = KillGain, Concurrency = KillSound });
    }

    /// <summary>Schedules the weapon's handling sounds for <paramref name="state"/> on their frames (the draw is sped
    /// up by the weapon's draw speed, so its frames come sooner).</summary>
    void StartHandling(RatWeapon weapon, string state)
    {
        StopHandling(weapon);
        float scale = state == "draw" ? 1f / weapon.DrawSpeed : 1f;
        List<TimerHandle> timers = null;
        foreach (var h in weapon.HandlingSounds)
        {
            if (h.State != state || string.IsNullOrEmpty(h.Sound)) continue;
            var sound = h.Sound;
            float delay = h.Frame / weapon.HandlingFps * scale;
            (timers ??= new()).Add(World.TimerManager.SetTimer(() => PlayHandling(weapon, sound), delay, firstDelay: delay, owner: weapon));
        }
        if (timers != null) _handling[weapon] = timers;
    }

    /// <summary>Put away mid-reload: the rest of its sounds don't play.</summary>
    void StopHandling(RatWeapon weapon)
    {
        if (!_handling.Remove(weapon, out var timers)) return;
        for (int i = 0; i < timers.Count; i++)
        {
            var t = timers[i];
            World.TimerManager.ClearTimer(ref t);
        }
    }

    void PlayHandling(RatWeapon weapon, string sound)
    {
        if (weapon.IsPendingKill || !weapon.IsEquipped) return;
        var follow = weapon.Owner?.RootComponent;
        GameplayStatics.PlaySoundAtLocation(World, sound, follow?.WorldLocation ?? weapon.ActorLocation, new SoundParams
        {
            Volume = weapon.HandlingVolume, Attenuation = weapon.HandlingAttenuation, Follow = follow,
        });
    }
}
