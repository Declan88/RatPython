using System.Numerics;
using Rat.Assets;
using Rat.Core;
using Rat.Framework;
using Rat.Game;
using Rat.Platform;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>The starting loadout beyond the USP: every weapon's files, the Gouda Gun's explosion, the Farm Sweeper's
/// double-barrel alt fire and the Pencil's scope.</summary>
[Collection("Engine")]
public class LoadoutTests(ITestOutputHelper log)
{
    /// <summary>The local rat looking down -Z at Bob 5 m away, holding the weapon of <typeparamref name="T"/>, drawn.</summary>
    static (Match m, RatCharacter bob, T weapon) Duel<T>() where T : RatWeapon
    {
        var m = Match.StartWith(null, new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));
        var bob = m.AddPlayer("Bob");
        m.Run(0.2f);
        m.LocalRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
        m.Local.ControlRotation = Rotator.Zero;
        bob.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -5);
        bob.ControlRotation = new Rotator(0, 180, 0);
        var inv = m.LocalRat.Inventory;
        inv.Select(inv.Weapons.ToList().FindIndex(w => w is T));
        var weapon = Assert.IsType<T>(m.LocalRat.Weapon);
        m.Run(weapon.ClipTime("draw") + 0.2f);
        weapon.Random = new Random(1);
        return (m, (RatCharacter)bob.Pawn, weapon);
    }

    static Vector3 Eye(Match m)
    {
        m.LocalRat.GetActorEyesViewPoint(out var eye, out _);
        return eye;
    }

    [Fact]
    public void EveryWeaponsFilesLoad()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        foreach (var weapon in m.LocalRat.Inventory.Weapons)
        {
            foreach (var (state, clip) in weapon.ViewmodelAnimations)
            {
                Assert.True(GltfLoader.FindClip(clip.Path, clip.Skin, clip.Clip) != null, $"{weapon.DisplayName} {state}: {clip.Path} {clip.Clip}");
                Assert.True(weapon.ClipTime(state) > 0.01f, $"{weapon.DisplayName} {state}");
            }
            var gun = ModelAsset.Get(weapon.ViewmodelGunPath, weapon.ViewmodelGunSkin, weapon.ViewmodelGunNodes);
            Assert.NotNull(gun);
            if (weapon.ViewmodelGunNodes != null)
                Assert.Equal(weapon.ViewmodelGunNodes.Order(), gun.Parts.Select(p => p.Node).Distinct().Order());
            Assert.True(gun.Skeleton.IndexOf(weapon.ViewmodelMuzzleBone) >= 0, $"{weapon.DisplayName} muzzle bone");
            if (weapon.HasScope) Assert.True(gun.Skeleton.IndexOf(weapon.ViewmodelScopeBone) >= 0, $"{weapon.DisplayName} scope bone");
            Assert.NotNull(ModelAsset.Get(weapon.WorldModel, -1, weapon.WorldModelNodes));
            Assert.True(Vfs.Exists(weapon.Icon), weapon.Icon);
            foreach (var mode in new[] { weapon.Primary, weapon.AltFire })
                if (mode != null) Assert.True(Vfs.Exists(mode.FireSound), mode.FireSound);
            foreach (var h in weapon.HandlingSounds) Assert.True(Vfs.Exists(h.Sound), h.Sound);
            log.WriteLine($"{weapon.DisplayName}: draw {weapon.ClipTime("draw"):F2}s reload {weapon.ClipTime("reload"):F2}s");
        }
    }

    [Fact]
    public void GoudaShotsSplashWhereTheyLand()
    {
        var (m, bob, gouda) = Duel<GoudaGunWeapon>();
        using var _ = m;
        var hits = new List<ShotHit>();
        ShotEvents.Of(m.World).Hit += hits.Add;

        // A chest hit: 5 direct plus most of the 19 splash.
        var eye = Eye(m);
        Assert.NotNull(gouda.Fire(eye, Vector3.Normalize(new Vector3(0, 0.9f, -5) - eye)));
        var hit = Assert.Single(hits);
        log.WriteLine($"direct {hit.Damage} splash {hit.Splash}, Bob {bob.Health}");
        Assert.Equal(5f, hit.Damage, 3);
        Assert.InRange(hit.Splash, 12f, 19f);
        Assert.Equal(100f - hit.Total, bob.Health, 3);

        // At the floor a metre ahead: Bob is out of reach, the shooter takes half of theirs.
        m.Run(0.3f);
        hits.Clear();
        float before = m.LocalRat.Health;
        eye = Eye(m);
        Assert.NotNull(gouda.Fire(eye, Vector3.Normalize(new Vector3(0, 0, -1) - eye)));
        Assert.Empty(hits);
        log.WriteLine($"self {before - m.LocalRat.Health}");
        Assert.InRange(before - m.LocalRat.Health, 1f, 9.5f);
    }

    [Fact]
    public void FarmSweeperAltFiresBothBarrelsAndLaunches()
    {
        var (m, bob, farm) = Duel<FarmSweeperWeapon>();
        using var _ = m;
        var eye = Eye(m);
        var shot = farm.Fire(eye, new Vector3(0, 0, 1), alt: true);   // away from Bob
        Assert.NotNull(shot);
        Assert.True(shot.Alt);
        Assert.Equal(18, shot.Pellets.Count);
        Assert.Equal(0, farm.Ammo);
        m.Run(0.05f);
        log.WriteLine($"velocity after the blast {m.LocalRat.CharacterMovement.Velocity}");
        Assert.True(m.LocalRat.CharacterMovement.Velocity.Z < -3f);   // thrown back along -aim

        // Reloaded, one shell gone: the alt fire falls back to an ordinary one-barrel shot.
        m.Run(farm.ClipTime("reload") + 1f);
        Assert.Equal(2, farm.Ammo);
        Assert.NotNull(farm.Fire(Eye(m), new Vector3(0, 0, 1)));
        m.Run(0.4f);
        var single = farm.Fire(Eye(m), new Vector3(0, 0, 1), alt: true);
        Assert.NotNull(single);
        Assert.False(single.Alt);
        Assert.Equal(9, single.Pellets.Count);
        Assert.Equal(100f, bob.Health);
    }

    [Fact]
    public void PencilScopesInWithTheAimButton()
    {
        var (m, _, pencil) = Duel<PencilWeapon>();
        using var __ = m;
        var input = m.Instance.LocalPlayers[0].Input;
        var pcm = m.Local.PlayerCameraManager;
        Assert.True(pencil.SpreadDegrees() >= 6f);
        Assert.Equal(58.7f, pcm.CameraCache.FieldOfView, 2);

        input.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 3 });   // right mouse
        m.Run(pencil.ScopeTime + 0.1f);
        Assert.True(pencil.IsScoped);
        Assert.Equal(0f, pencil.SpreadDegrees(), 4);
        Assert.Equal(10f, pcm.CameraCache.FieldOfView, 2);

        // The bolt is worked after the shot, out of the scope, even with the button still held.
        Assert.NotNull(pencil.Fire(Eye(m), new Vector3(0, 0, 1)));
        m.Run(pencil.ClipTime("shoot") + pencil.ScopeTime + 0.1f);
        Assert.True(pencil.IsRacking);
        Assert.False(pencil.IsScoped);
        m.Run(pencil.ClipTime("rack") + pencil.ScopeTime + 0.1f);
        Assert.True(pencil.IsScoped);

        input.HandleEvent(new InputEvent { Type = InputEventType.MouseUp, Button = 3 });
        m.Run(pencil.ScopeTime + 0.1f);
        Assert.Equal(0f, pencil.ScopeAmount);
        Assert.Equal(58.7f, pcm.CameraCache.FieldOfView, 2);
    }

    [Fact]
    public void CorroderFiresWhileHeldAndZaps()
    {
        var (m, bob, corroder) = Duel<CorroderWeapon>();
        using var _ = m;
        var input = m.Instance.LocalPlayers[0].Input;
        var eye = Eye(m);
        var to = Vector3.Normalize(new Vector3(0, 0.7f, -5) - eye);
        m.Local.ControlRotation = new Rotator(MathF.Asin(to.Y) * 180f / MathF.PI, 0, 0);
        input.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1 });
        m.Run(0.55f);
        input.HandleEvent(new InputEvent { Type = InputEventType.MouseUp, Button = 1 });
        log.WriteLine($"ammo {corroder.Ammo}, Bob {bob.Health}");
        Assert.InRange(corroder.Ammo, 23, 25);   // 10 a second
        Assert.True(bob.Health < 100f);
        Assert.Equal(ZapDamage.StaticClass, corroder.Primary.Projectiles[0].DamageType.Class);
    }
}
