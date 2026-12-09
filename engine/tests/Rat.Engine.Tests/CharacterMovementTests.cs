using System.Numerics;
using Rat.Framework;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Engine.Tests;

/// <summary>Physics-only checks of the Source-style movement port (no GPU, no window).</summary>
public class CharacterMovementTests(ITestOutputHelper log)
{
    const float Dt = 1f / 60f;

    sealed class Rig
    {
        public World World;
        public PhysicsScene Physics;
        public Character Pawn;
        public CharacterMovementComponent Move => Pawn.CharacterMovement;

        public void Run(float seconds, Vector3 input = default, float dt = Dt)
        {
            int frames = (int)MathF.Round(seconds / dt);
            for (int i = 0; i < frames; i++)
            {
                if (input != Vector3.Zero) Pawn.AddMovementInput(input);
                World.Tick(dt);
            }
        }

        public float Feet => Pawn.ActorLocation.Y - Move.CurrentHeight / 2;
    }

    static Rig Make(Vector3 spawn, Action<PhysicsScene> build = null)
    {
        var w = World.CreateEmpty(WorldType.Game);
        var ps = PhysicsScene.Of(w);
        ps.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(50, 0.5f, 50));   // floor, top at y = 0
        build?.Invoke(ps);
        w.BeginPlay();
        var pawn = w.SpawnActor<Character>(new Transform(spawn));
        return new Rig { World = w, Physics = ps, Pawn = pawn };
    }

    [Fact]
    public void FallsAndLands()
    {
        var r = Make(new(0, 3, 0));
        r.Run(1.5f);
        log.WriteLine($"feet {r.Feet} grounded {r.Move.IsGrounded} vel {r.Move.Velocity}");
        Assert.True(r.Move.IsGrounded);
        Assert.InRange(r.Feet, 0f, 0.02f);
        Assert.Equal(0f, r.Move.Velocity.Y, 3);
    }

    [Fact]
    public void WalksAtWalkSpeedAndStops()
    {
        var r = Make(new(0, 1, 0));
        r.Run(0.5f);
        r.Run(1.5f, -Vector3.UnitZ);
        var v = r.Move.Velocity;
        log.WriteLine($"vel {v} pos {r.Pawn.ActorLocation}");
        Assert.Equal(4f, -v.Z, 1);
        Assert.True(MathF.Abs(v.X) < 1e-3f);
        r.Run(1f);
        Assert.True(r.Move.Velocity.Length() < 1e-3f);
        Assert.True(r.Move.IsGrounded);
    }

    [Fact]
    public void StepsUpLowObstaclesButNotWalls()
    {
        // A 0.3 m step ahead (-Z) and, to the side, a 0.8 m wall.
        var r = Make(new(0, 1, 0), ps =>
        {
            ps.AddStaticBox(new(0, 0.15f, -4), Quaternion.Identity, new(2, 0.15f, 2));
            ps.AddStaticBox(new(10, 0.4f, -4), Quaternion.Identity, new(2, 0.4f, 2));
        });
        r.Run(0.5f);
        r.Run(1f, -Vector3.UnitZ);
        log.WriteLine($"step: feet {r.Feet} z {r.Pawn.ActorLocation.Z}");
        Assert.InRange(r.Feet, 0.29f, 0.33f);
        Assert.True(r.Pawn.ActorLocation.Z < -3f);

        var w = Make(new(10, 1, 0), ps => ps.AddStaticBox(new(10, 0.4f, -4), Quaternion.Identity, new(2, 0.4f, 2)));
        w.Run(0.5f);
        w.Run(2f, -Vector3.UnitZ);
        log.WriteLine($"wall: feet {w.Feet} z {w.Pawn.ActorLocation.Z}");
        Assert.InRange(w.Feet, 0f, 0.02f);
        Assert.InRange(w.Pawn.ActorLocation.Z, -1.65f, -1.55f);   // stopped against the wall (face at z = -2, hull 0.4)
    }

    [Fact]
    public void JumpReachesExpectedHeight()
    {
        var r = Make(new(0, 1, 0));
        r.Run(0.5f);
        float peak = 0;
        r.Pawn.Jump();
        for (int i = 0; i < 120; i++)
        {
            r.World.Tick(Dt);
            r.Pawn.StopJumping();
            peak = MathF.Max(peak, r.Feet);
        }
        log.WriteLine($"peak {peak} (v^2/2g = {6 * 6 / (2 * 9.81f)})");
        Assert.InRange(peak, 1.75f, 1.9f);
        Assert.True(r.Move.IsGrounded);
    }

    [Fact]
    public void CrouchesUnderLowCeilingAndStandsOutside()
    {
        // A 1.2 m high slab from z = -2 to -6 (bottom at y = 1.2).
        var r = Make(new(0, 1, 0), ps => ps.AddStaticBox(new(0, 1.7f, -4), Quaternion.Identity, new(3, 0.5f, 2)));
        r.Run(0.5f);
        r.Pawn.Crouch(true);
        r.Run(3f, -Vector3.UnitZ);   // crouched: 4 x 0.34 m/s
        log.WriteLine($"crouched z {r.Pawn.ActorLocation.Z} height {r.Move.CurrentHeight}");
        Assert.True(r.Pawn.ActorLocation.Z < -3f);
        r.Pawn.Crouch(false);
        r.Run(0.3f);
        Assert.True(r.Move.IsCrouched);   // no room to stand
        r.Run(4f, -Vector3.UnitZ);         // walk out the far side
        r.Run(0.3f);
        log.WriteLine($"out z {r.Pawn.ActorLocation.Z} crouched {r.Move.IsCrouched}");
        Assert.True(r.Pawn.ActorLocation.Z < -6.5f);
        Assert.False(r.Move.IsCrouched);
    }

    static (Vector3[], uint[]) Ramp(float angleDeg, float startZ, float length, float width)
    {
        float rise = MathF.Tan(angleDeg * MathF.PI / 180f) * length;
        // Rises toward -Z; counter-clockwise seen from above.
        Vector3[] p = [new(-width, 0, startZ), new(width, 0, startZ), new(width, rise, startZ - length), new(-width, rise, startZ - length)];
        return (p, [0, 1, 2, 0, 2, 3]);
    }

    [Fact]
    public void WalksUpWalkableSlopesOnly()
    {
        var gentle = Make(new(0, 1, 0), ps => { var (p, i) = Ramp(30, -1, 10, 3); ps.AddStaticMesh(p, i); });
        gentle.Move.MaxSlopeDegrees = 47;
        gentle.Run(0.5f);
        gentle.Run(2.5f, -Vector3.UnitZ);
        log.WriteLine($"30 deg: feet {gentle.Feet} z {gentle.Pawn.ActorLocation.Z} grounded {gentle.Move.IsGrounded}");
        Assert.True(gentle.Feet > 2f);
        Assert.True(gentle.Move.IsGrounded);

        var steep = Make(new(0, 1, 0), ps => { var (p, i) = Ramp(60, -1, 10, 3); ps.AddStaticMesh(p, i); });
        steep.Move.MaxSlopeDegrees = 47;
        steep.Run(0.5f);
        steep.Run(2.5f, -Vector3.UnitZ);
        log.WriteLine($"60 deg: feet {steep.Feet} z {steep.Pawn.ActorLocation.Z}");
        Assert.True(steep.Feet < 0.8f);
    }

    [Fact]
    public void MovementIsFrameRateIndependent()
    {
        float Distance(float dt)
        {
            var r = Make(new(0, 1, 0));
            r.Run(0.5f, default, dt);
            r.Run(1f, -Vector3.UnitZ, dt);
            return -r.Pawn.ActorLocation.Z;
        }
        float slow = Distance(1f / 30f), fast = Distance(1f / 500f);
        log.WriteLine($"30 fps {slow}  500 fps {fast}");
        Assert.Equal(slow, fast, 1);
    }
}
