using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Platform;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>The USP and the weapon base: clip timings, traces against hitboxes, damage, ammo, recoil, input.</summary>
[Collection("Engine")]
public class WeaponTests(ITestOutputHelper log)
{
    /// <summary>The local rat at the origin looking down -Z at Bob, 5 m away and facing it.</summary>
    static (Match m, PlayerController bob) Duel(Action<PhysicsScene> build = null)
    {
        var m = Match.StartWith(build, new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));
        var bob = m.AddPlayer("Bob");
        m.Run(0.2f);
        m.LocalRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
        m.Local.ControlRotation = Rotator.Zero;
        bob.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -5);
        bob.ControlRotation = new Rotator(0, 180, 0);   // facing +Z, back at us
        m.Run(1f);                                      // settle, and let the draw finish
        m.LocalRat.Weapon.Random = new Random(1);
        return (m, bob);
    }

    static Shot FireAt(Match m, Vector3 target)
    {
        m.LocalRat.GetActorEyesViewPoint(out var eye, out _);
        return m.LocalRat.Weapon.Fire(eye, Vector3.Normalize(target - eye));
    }

    [Fact]
    public void UspTimingsComeFromItsClips()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var usp = Assert.IsType<UspWeapon>(m.LocalRat.Weapon);
        float draw = usp.ClipTime("draw"), reload = usp.ClipTime("reload"), shoot = usp.ClipTime("shoot");
        log.WriteLine($"draw {draw:F3}s reload {reload:F3}s shoot {shoot:F3}s");
        Assert.InRange(draw, 0.05f, 2f);
        Assert.InRange(reload, 0.5f, 5f);
        Assert.InRange(shoot, 0.05f, 2f);
        Assert.True(usp.IsEquipped);
        Assert.Equal(15, usp.Ammo);
    }

    [Fact]
    public void BodyAndHeadShotsDamageTheTarget()
    {
        var (m, bob) = Duel();
        using var _ = m;
        var hits = new List<ShotHit>();
        ShotEvents.Of(m.World).Hit += hits.Add;
        var bobRat = (RatCharacter)bob.Pawn;

        var shot = FireAt(m, new Vector3(0, 0.7f, -5));
        Assert.NotNull(shot);
        Assert.Same(bobRat, shot.Pellets[0].Victim);
        Assert.False(shot.Pellets[0].Headshot);
        Assert.Equal(85f, bobRat.Health);

        m.Run(0.3f);
        shot = FireAt(m, new Vector3(0, 1.3f, -5 + RatCharacter.HeadForward));   // through the body box's top and the head
        Assert.True(shot.Pellets[0].Headshot);
        Assert.Equal(55f, bobRat.Health);
        Assert.Equal(2, hits.Count);
        Assert.True(hits[1].Headshot);
        Assert.Equal(30f, hits[1].Damage);

        m.Run(0.3f);
        shot = FireAt(m, new Vector3(3, 0.7f, -5));                             // wide: nothing to hit
        Assert.Null(shot.Pellets[0].Victim);
        Assert.Equal(55f, bobRat.Health);
        Assert.Equal(12, m.LocalRat.Weapon.Ammo);
    }

    [Fact]
    public void KillsCreditTheWeaponAndShotsPassThroughTheDead()
    {
        // A wall behind Bob, so a shot through his body (once dead) is seen to reach it.
        var (m, bob) = Duel(p => p.AddStaticBox(new(0, 1, -8), Quaternion.Identity, new(5, 2, 0.5f)));
        using var _ = m;
        var bobRat = (RatCharacter)bob.Pawn;
        for (int i = 0; i < 7; i++)
        {
            Assert.NotNull(FireAt(m, new Vector3(0, 0.7f, -5)));
            m.Run(0.25f);
        }
        Assert.True(bobRat.IsDead);
        Assert.Equal("USP", m.Kills[0].WeaponName);
        Assert.Equal("Bob", m.Kills[0].VictimName);
        Assert.Equal(1, ((RatPlayerState)m.Local.PlayerState).Kills);

        var shot = FireAt(m, new Vector3(0, 0.7f, -5));
        Assert.Null(shot.Pellets[0].Victim);
        Assert.True(shot.Pellets[0].HasHit);
        Assert.InRange(shot.Pellets[0].End.Z, -7.6f, -7.4f);                     // the wall's face
    }

    [Fact]
    public void EmptyMagazineReloadsItself()
    {
        var (m, _) = Duel();
        using var __ = m;
        var usp = m.LocalRat.Weapon;
        int fired = 0;
        for (int i = 0; i < 40 && usp.Ammo > 0; i++)
        {
            if (FireAt(m, new Vector3(10, 1, -5)) != null) fired++;
            m.Run(0.12f);
        }
        Assert.Equal(15, fired);
        m.Run(usp.ClipTime("shoot"));                     // the reload waits for the last shot's animation
        Assert.True(usp.IsReloading);
        Assert.Null(FireAt(m, new Vector3(10, 1, -5)));
        m.Run(usp.ClipTime("reload") + 0.1f);
        Assert.False(usp.IsReloading);
        Assert.Equal(15, usp.Ammo);

        // A manual reload of a part-empty magazine; nothing to do with a full one.
        Assert.False(usp.StartReload());
        Assert.NotNull(FireAt(m, new Vector3(10, 1, -5)));
        m.Run(usp.ClipTime("shoot") + 0.05f);
        Assert.True(usp.StartReload());
    }

    [Fact]
    public void RecoilKicksTheViewAndSettles()
    {
        var (m, _) = Duel();
        using var __ = m;
        float before = m.Local.ControlRotation.Pitch;
        FireAt(m, new Vector3(10, 1, -5));
        m.Run(0.05f);
        float kicked = m.Local.ControlRotation.Pitch;
        log.WriteLine($"pitch {before} -> {kicked}");
        Assert.True(kicked > before + 0.5f);
        m.Run(1.5f);
        Assert.Equal(before, m.Local.ControlRotation.Pitch, 2);
    }

    [Fact]
    public void TheMouseFiresThroughInputBindings()
    {
        var (m, bob) = Duel();
        using var match = m;
        var input = m.Instance.LocalPlayers[0].Input;
        m.LocalRat.Weapon.Random = new Random(2);
        // Look straight at Bob's chest: down a little from the eyes.
        m.LocalRat.GetActorEyesViewPoint(out var eye, out _);
        var to = Vector3.Normalize(new Vector3(0, 0.7f, -5) - eye);
        m.Local.ControlRotation = new Rotator(MathF.Asin(to.Y) * 180f / MathF.PI, 0, 0);

        input.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1 });
        m.Run(0.5f);                                      // held: a semi-auto fires once
        input.HandleEvent(new InputEvent { Type = InputEventType.MouseUp, Button = 1 });
        m.Run(0.1f);
        Assert.Equal(14, m.LocalRat.Weapon.Ammo);
        Assert.Equal(85f, ((RatCharacter)bob.Pawn).Health);

        input.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.R });
        m.Run(m.LocalRat.Weapon.ClipTime("shoot") + 0.05f);   // queued if the shot's animation is still on
        Assert.True(m.LocalRat.Weapon.IsReloading);
    }

    [Fact]
    public void InventoryHoldsEachWeaponOnce()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var inv = m.LocalRat.Inventory;
        Assert.Equal(5, inv.Count);   // app.py's STARTING_LOADOUT
        Assert.IsType<UspWeapon>(inv.Current);
        Assert.Null(inv.Add(UspWeapon.StaticClass));
        Assert.Null(inv.Add(RatCharacter.StaticClass));
        Assert.IsType<GoudaGunWeapon>(inv.Step(1));
        Assert.IsType<FarmSweeperWeapon>(inv.Step(-2));   // wraps
        var usp = inv.Weapons[0];
        inv.Select(0);
        Assert.True(inv.Remove(usp));
        Assert.IsType<GoudaGunWeapon>(inv.Current);   // the next one along comes out
        m.Run(0.1f);
        Assert.True(usp.IsPendingKill);
        var again = inv.Add(UspWeapon.StaticClass);
        Assert.Same(again, inv.Weapons[^1]);
        Assert.True(inv.Current.IsDrawing);
    }
}
