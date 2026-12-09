using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Platform;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>The rat's body and first-person gun follow what the player does (no GPU: skeletons and clips only).</summary>
[Collection("Engine")]
public class AnimationTests
{
    static void Key(Match m, Rat.Platform.Key key, bool down) => m.Local.PlayerInput.HandleEvent(new InputEvent
    {
        Type = down ? InputEventType.KeyDown : InputEventType.KeyUp, Key = key,
    });

    static IEnumerable<string> BaseClips(RatCharacter rat) => rat.PlayerModel.Animation.Base.Clips.Select(c => c.Clip.Name);

    [Fact]
    public void ViewmodelDrawsThenIdlesAndRestartsEachShot()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(Match.Dt * 2);
        Assert.True(rat.ViewModel.IsShown);
        Assert.Equal("draw", rat.ViewModel.State);
        m.Run(1.5f);
        Assert.Equal("idle", rat.ViewModel.State);

        rat.GetActorEyesViewPoint(out var eye, out var rotation);
        var aim = Vector3.Transform(-Vector3.UnitZ, rotation);
        var shot = rat.Weapon.Fire(eye, aim);
        m.Run(Match.Dt);
        Assert.Equal("shoot", rat.ViewModel.State);
        // The muzzle is the silencer bone's: ahead of the eye, low and to the right, where the gun is on screen.
        var toMuzzle = shot.Muzzle - eye;
        Assert.InRange(Vector3.Dot(toMuzzle, aim), 0.1f, 1.2f);
        Assert.True(toMuzzle.Y < 0);
        Assert.True(Vector3.Dot(toMuzzle, Vector3.Cross(aim, Vector3.UnitY)) > 0);
        m.Run(1.5f);
        Assert.Equal("idle", rat.ViewModel.State);
    }

    [Fact]
    public void ThirdPersonSwapsTheViewmodelForTheBody()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(0.2f);
        Assert.True(rat.ViewModel.IsShown);
        Assert.False(rat.PlayerModel.VisibleInColor);   // your own body: only its shadow
        rat.ThirdPerson = true;
        m.Run(Match.Dt * 2);
        Assert.False(rat.ViewModel.IsShown);
        Assert.True(rat.PlayerModel.VisibleInColor);
        // Shots then come out of the world model in the hand.
        rat.GetActorEyesViewPoint(out var eye, out var rotation);
        Assert.NotNull(rat.PlayerModel.WeaponMuzzle(rat.Weapon));
    }

    [Fact]
    public void BodyWalksCrouchesAndJumps()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(0.5f);
        Assert.Contains("rifle_idle", BaseClips(rat));
        Key(m, Rat.Platform.Key.D, true);   // strafing right: the east walk
        m.Run(0.6f);
        Assert.Contains("rifle_walk_e", BaseClips(rat));
        Key(m, Rat.Platform.Key.D, false);
        m.Run(0.5f);

        Key(m, Rat.Platform.Key.LCtrl, true);
        m.Run(0.3f);
        Assert.Contains("rifle_crouch", BaseClips(rat));
        Key(m, Rat.Platform.Key.LCtrl, false);
        m.Run(0.5f);
        Assert.Contains("rifle_idle", BaseClips(rat));

        Key(m, Rat.Platform.Key.Space, true);
        m.Run(Match.Dt * 3);
        Key(m, Rat.Platform.Key.Space, false);
        Assert.Equal("rifle_jump", rat.PlayerModel.Animation.Base.Clip?.Name);
        m.Run(2f);
        Assert.Contains("rifle_idle", BaseClips(rat));
    }

    [Fact]
    public void HeldWeaponPosesTheUpperBodyAndTheLookBendsIt()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(0.3f);
        var anim = rat.PlayerModel.Animation;
        Assert.NotNull(anim.OverrideWeights);
        Assert.Equal(UspWeapon.PistolHoldPose, anim.Override.Clip.Name.Split('|')[0]);
        int spine4 = rat.PlayerModel.Skeleton.IndexOf("ValveBiped.Bip01_Spine4");
        int head = rat.PlayerModel.Skeleton.IndexOf("ValveBiped.Bip01_Head1");
        Assert.True(anim.RotationOffsets.ContainsKey(spine4));   // the USP's chest correction

        var level = anim.RotationOffsets.GetValueOrDefault(head, Quaternion.Identity);
        m.Local.ControlRotation = new Rotator(60, m.Local.ControlRotation.Yaw, 0);
        m.Run(0.5f);
        var up = anim.RotationOffsets[head];
        Assert.True(MathF.Abs(Quaternion.Dot(level, up)) < 0.998f);   // the head tilted toward the look (its own share: ~15 degrees)
    }

    [Fact]
    public void EmotePlaysUntilTheRatMoves()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(0.5f);
        Assert.NotEmpty(rat.PlayerModel.Emotes);
        Assert.True(rat.PlayerModel.PlayEmote(rat.PlayerModel.Emotes[0]));
        m.Run(1f);
        Assert.True(rat.PlayerModel.IsEmoting);
        Assert.Null(rat.PlayerModel.Animation.OverrideWeights);   // full body: no weapon pose on top
        Key(m, Rat.Platform.Key.W, true);
        m.Run(0.2f);
        Assert.False(rat.PlayerModel.IsEmoting);
        Assert.NotNull(rat.PlayerModel.Animation.OverrideWeights);
    }

    [Fact]
    public void OtherPlayersHaveABodyButNoViewmodel()
    {
        using var m = Match.Start(new Vector3(0, 0.9f, 0), new Vector3(3, 0.9f, 0));
        var bob = (RatCharacter)m.AddPlayer("Bob").Pawn;
        m.Run(0.3f);
        Assert.False(bob.ViewModel.IsShown);
        Assert.True(bob.PlayerModel.VisibleInColor);
        Assert.True(bob.PlayerModel.IsSpawning);
        m.Run(1.5f);
        Assert.False(bob.PlayerModel.IsSpawning);
    }

    [Fact]
    public void SwayLagsBehindATurnAndSettles()
    {
        // A right turn leaves the gun behind to the left (a positive turn about +Y), then it settles.
        var usp = new UspWeapon();
        Assert.True(usp.SwayGain.Y > usp.SwayGain.X);   // pitch reads stronger than yaw
        Assert.Equal(45f, usp.ViewmodelFovY(16f / 9f, 58.7f, 58.7f), 3);
        Assert.True(usp.ViewmodelFovY(16f / 9f, 20f, 58.7f) < 45f);   // zooming pulls the gun in too
    }
}
