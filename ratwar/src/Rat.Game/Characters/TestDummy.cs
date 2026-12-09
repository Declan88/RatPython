using System.Numerics;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// The practice target /adddummy puts down (app.py's test dummy): an ordinary rat (hitboxes, gibs, dissolve, kill feed)
/// standing still at its spot, with no player behind it. It scores nothing for anyone, and gets back up there
/// <see cref="RespawnDelay"/> seconds after each death.
/// </summary>
public partial class TestDummyController : AIController
{
    public const string DummyName = "Test Dummy";

    [Property] public float RespawnDelay = 1.5f;
    /// <summary>Where the dummy stands (feet on the ground) and which way it faces.</summary>
    public Vector3 Feet;
    public float Yaw;
    public int Deaths;

    public string DisplayName => DummyName;

    /// <summary>The world's dummy, if one is up.</summary>
    public static TestDummyController Find(World world) =>
        world?.GetActors<TestDummyController>().FirstOrDefault(d => !d.IsPendingKill);

    /// <summary>
    /// Puts the dummy down <paramref name="distance"/> metres from <paramref name="near"/>, facing it, replacing any
    /// dummy already up. In front if there's floor there at about the same height in plain view; else to the right,
    /// the left or behind (in front regardless if none of them is). Authority only.
    /// </summary>
    public static TestDummyController Spawn(World world, Pawn near, float distance = 3f)
    {
        if (world == null) return null;
        Find(world)?.Remove();
        var physics = PhysicsScene.Of(world);
        var from = near?.ActorLocation ?? Vector3.Zero;
        float feetY = from.Y - RatCharacter.Height / 2f;
        var forward = near != null ? Vector3.Transform(-Vector3.UnitZ, near.ActorRotation) : -Vector3.UnitZ;
        forward = forward with { Y = 0 };
        forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        var right = new Vector3(-forward.Z, 0, forward.X);

        (Vector3 Feet, Vector3 Toward)? Try(Vector3 direction)
        {
            var spot = from + direction * distance;
            if (physics?.LineTrace(spot + new Vector3(0, 1f, 0), spot - new Vector3(0, 3f, 0), out var ground, CollisionChannels.WorldStatic) != true)
                return null;
            if (MathF.Abs(ground.Position.Y - feetY) > 0.6f || ground.Normal.Y < 0.7f) return null;   // a drop, a step up, a slope
            var chest = ground.Position + new Vector3(0, 1f, 0);
            if (physics.LineOfSight(from, chest, ignore: near)) return (ground.Position, direction);
            return null;
        }
        var (feet, toward) = Try(forward) ?? Try(right) ?? Try(-right) ?? Try(-forward)
            ?? (from + forward * distance - new Vector3(0, RatCharacter.Height / 2f, 0), forward);
        var dummy = world.SpawnActor<TestDummyController>(Transform.Identity, new SpawnParameters { Name = "TestDummyController", Transient = true });
        dummy.Feet = feet;
        dummy.Yaw = MathF.Atan2(toward.X, toward.Z) * (180f / MathF.PI);   // facing back at whoever put it there
        dummy.Respawn();
        return dummy;
    }

    /// <summary>A fresh body at the spot (the old one, if any, cleared away).</summary>
    public void Respawn()
    {
        if (IsPendingKill || World == null) return;
        var old = Pawn;
        UnPossess();
        old?.Destroy();
        var rotation = new Rotator(0, Yaw, 0);
        var rat = World.SpawnActor<RatCharacter>(new Transform(Feet + new Vector3(0, RatCharacter.Height / 2f, 0), rotation.ToQuaternion()),
            new SpawnParameters { Name = DummyName, Transient = true });
        if (rat == null) return;
        rat.NameTag = DisplayName;   // the controller stays on the host: the name travels with the rat
        Possess(rat);
        ControlRotation = rotation;
    }

    /// <summary>Takes the dummy away for good.</summary>
    public void Remove()
    {
        Pawn?.Destroy();
        Destroy();
    }
}
