using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>Name tags: over others' heads in view, not over your own, the dead, the far, what's behind you or
/// behind a wall.</summary>
[Collection("Engine")]
public class NameTagTests
{
    [Fact]
    public void OthersInViewGetTagsAndNothingElseDoes()
    {
        // A wall off to the right (x 6..7, z -10..-4) for Carol to stand behind.
        using var m = Match.StartWith(p => p.AddStaticBox(new(6.5f, 2f, -7f), Quaternion.Identity, new(0.5f, 2f, 3f)),
            new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -8), new Vector3(10, 0.9f, -7), new Vector3(0, 0.9f, 8));
        var hud = (RatHUD)m.Local.MyHUD;
        var bob = m.AddPlayer("Bob");
        var carol = m.AddPlayer("Carol");
        var dave = m.AddPlayer("Dave");
        m.Run(0.3f);
        // Put everyone where the test wants them (spawns are picked away from the action).
        m.LocalRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
        bob.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -8);       // straight ahead
        carol.Pawn.ActorLocation = new Vector3(10, RatCharacter.Height / 2, -7);    // ahead, behind the wall
        dave.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 8);       // behind us
        m.Local.ControlRotation = new Rotator(0, 0, 0);                             // looking down -Z
        m.Run(0.1f);
        Assert.Equal(["Bob"], hud.NameTags.Shown.Select(t => t.Name));
        Assert.Equal(bob.Pawn.ActorLocation.Y - RatCharacter.Height / 2 + NameTags.HeadHeight, hud.NameTags.Shown[0].Head.Y, 3);

        // Turned round: Dave instead.
        m.Local.ControlRotation = new Rotator(0, 180, 0);
        m.Run(0.1f);
        Assert.Equal(["Dave"], hud.NameTags.Shown.Select(t => t.Name));

        // Too far, or dead: none.
        dave.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, NameTags.MaxDistance + 5);
        m.Run(0.1f);
        Assert.Empty(hud.NameTags.Shown);
        m.Local.ControlRotation = new Rotator(0, 0, 0);
        ChatCommands.Run(m.Local, "/kill bob");
        m.Run(0.1f);
        Assert.Empty(hud.NameTags.Shown);
    }

    [Fact]
    public void TheDummyWearsItsName()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        m.Run(0.3f);
        ChatCommands.Run(m.Local, "/adddummy");
        var dummy = (RatCharacter)TestDummyController.Find(m.World).Pawn;
        var to = dummy.ActorLocation - m.LocalRat.ActorLocation;
        m.Local.ControlRotation = new Rotator(0, MathF.Atan2(-to.X, -to.Z) * 180f / MathF.PI, 0);
        m.Run(0.2f);
        Assert.Equal([TestDummyController.DummyName], hud.NameTags.Shown.Select(t => t.Name));
    }
}
