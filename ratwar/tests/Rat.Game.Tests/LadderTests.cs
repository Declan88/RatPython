using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

public class LadderTests(ITestOutputHelper log)
{
    const float Dt = 1f / 60f;

    [Fact]
    public void ClimbsLadderAndHopsOntoTheTop()
    {
        _ = RatCharacter.StaticClass;   // load the game module (registers its subsystems) before making the world
        var w = World.CreateEmpty(WorldType.Game);
        var ps = PhysicsScene.Of(w);
        ps.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(50, 0.5f, 50));
        ps.AddStaticBox(new(0, 2, -7), Quaternion.Identity, new(3, 2, 5));          // a 4 m high block, face at z = -2
        w.BeginPlay();
        var ladder = w.SpawnActor<LadderVolume>(new Transform(new Vector3(0, 2.15f, -1.95f)));
        ladder.Box.BoxExtent = new(0.5f, 2.15f, 0.05f);   // sticks 0.3 m above the ledge, as map ladders do
        ladder.UpdateShape();
        var rat = w.SpawnActor<RatCharacter>(new Transform(new Vector3(0, 1, 0)));
        float Feet() => rat.ActorLocation.Y - rat.CharacterMovement.CurrentHeight / 2;

        for (int i = 0; i < 30; i++) w.Tick(Dt);
        bool climbed = false;
        for (int i = 0; i < 180; i++)
        {
            rat.AddMovementInput(-Vector3.UnitZ);
            w.Tick(Dt);
            climbed |= rat.RatMovement.IsOnLadder;
        }
        log.WriteLine($"feet {Feet()} z {rat.ActorLocation.Z} grounded {rat.CharacterMovement.IsGrounded} on ladder {rat.RatMovement.IsOnLadder}");
        Assert.True(climbed);
        Assert.InRange(Feet(), 3.95f, 4.05f);      // standing on top of the wall
        Assert.True(rat.ActorLocation.Z < -2f);
        Assert.False(rat.RatMovement.IsOnLadder);
    }

    (World, RatCharacter) Make(Vector3 spawn)
    {
        _ = RatCharacter.StaticClass;
        var w = World.CreateEmpty(WorldType.Game);
        var ps = PhysicsScene.Of(w);
        ps.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(50, 0.5f, 50));
        ps.AddStaticBox(new(0, 2, -7), Quaternion.Identity, new(3, 2, 5));
        w.BeginPlay();
        var ladder = w.SpawnActor<LadderVolume>(new Transform(new Vector3(0, 2.15f, -1.95f)));
        ladder.Box.BoxExtent = new(0.5f, 2.15f, 0.05f);   // sticks 0.3 m above the ledge, as map ladders do
        ladder.UpdateShape();
        return (w, w.SpawnActor<RatCharacter>(new Transform(spawn)));
    }

    [Fact]
    public void JumpLeapsOffAndHangingHolds()
    {
        var (w, rat) = Make(new Vector3(0, 1, 0));
        for (int i = 0; i < 30; i++) w.Tick(Dt);
        for (int i = 0; i < 40; i++) { rat.AddMovementInput(-Vector3.UnitZ); w.Tick(Dt); }   // grab, climb a bit
        Assert.True(rat.RatMovement.IsOnLadder);
        w.Tick(Dt);
        float y = rat.CharacterMovement.SimulatedPosition.Y;
        for (int i = 0; i < 30; i++) w.Tick(Dt);                                              // no keys: hang
        Assert.True(rat.RatMovement.IsOnLadder);
        Assert.Equal(y, rat.CharacterMovement.SimulatedPosition.Y, 2);
        rat.Jump();
        w.Tick(Dt);
        rat.StopJumping();
        Assert.False(rat.RatMovement.IsOnLadder);
        Assert.True(rat.CharacterMovement.Velocity.Z > 6f);                                   // away from the wall at 270 in/s
        for (int i = 0; i < 120; i++) w.Tick(Dt);
        Assert.True(rat.CharacterMovement.IsGrounded);
        Assert.True(rat.ActorLocation.Z > 0f);
    }

    [Fact]
    public void ClimbsDownFromTheTop()
    {
        var (w, rat) = Make(new Vector3(0, 5, -3));                                           // on the block, behind the ladder
        for (int i = 0; i < 30; i++) w.Tick(Dt);
        Assert.True(rat.CharacterMovement.IsGrounded);
        // Walk off the edge, press back toward the wall as you drop past the ladder (grabs it), then hold away to climb down.
        for (int i = 0; i < 60 && rat.CharacterMovement.IsGrounded; i++) { rat.AddMovementInput(Vector3.UnitZ); w.Tick(Dt); }
        for (int i = 0; i < 10 && !rat.RatMovement.IsOnLadder; i++) { rat.AddMovementInput(-Vector3.UnitZ); w.Tick(Dt); }
        bool climbed = rat.RatMovement.IsOnLadder;
        float top = rat.ActorLocation.Y;
        for (int i = 0; i < 150 && !rat.CharacterMovement.IsGrounded; i++) { rat.AddMovementInput(Vector3.UnitZ); w.Tick(Dt); }
        log.WriteLine($"grabbed at y {top}");
        log.WriteLine($"down: y {rat.ActorLocation.Y} z {rat.ActorLocation.Z} grounded {rat.CharacterMovement.IsGrounded}");
        Assert.True(climbed);
        Assert.True(rat.CharacterMovement.IsGrounded);
        Assert.False(rat.RatMovement.IsOnLadder);
    }
}