using System.Numerics;
using Rat.Framework;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Engine.Tests;

public class PhysicsTests(ITestOutputHelper log)
{
    static (Vector3[] P, uint[] I) Quad(float y, float size)
    {
        // A floor at height y, counter-clockwise seen from above (glTF front face up).
        return ([new(-size, y, -size), new(-size, y, size), new(size, y, size), new(size, y, -size)], [0, 1, 2, 0, 2, 3]);
    }

    static PhysicsScene Scene()
    {
        var w = World.CreateEmpty(WorldType.Game);
        return PhysicsScene.Of(w);
    }

    [Fact]
    public void TracesAndSweepsHitMeshesFromBothSides()
    {
        var ps = Scene();
        var (p, i) = Quad(0, 10);
        ps.AddStaticMesh(p, i, physicalMaterial: "wood");

        Assert.True(ps.LineTrace(new(1, 5, 1), new(1, -5, 1), out var hit));
        log.WriteLine($"ray down: {hit.Position} n {hit.Normal} d {hit.Distance}");
        Assert.Equal(5f, hit.Distance, 3);
        Assert.Equal(1f, hit.Normal.Y, 3);
        Assert.Equal("wood", hit.PhysicalMaterial);
        Assert.True(ps.LineTrace(new(1, -5, 1), new(1, 5, 1), out hit));
        Assert.Equal(-1f, hit.Normal.Y, 3);

        var half = new Vector3(0.4f, 0.9f, 0.4f);
        Assert.True(ps.SweepBox(half, new(0, 3, 0), new(0, -3, 0), out hit));
        log.WriteLine($"sweep down: f {hit.Fraction} d {hit.Distance} n {hit.Normal} at {hit.Position} inside {hit.StartedInside}");
        Assert.Equal(2.1f, hit.Distance, 2);
        Assert.Equal(1f, hit.Normal.Y, 3);

        // Resting exactly on the floor, then sweeping sideways and down again.
        bool side = ps.SweepBox(half, new(0, 0.9f, 0), new(2, 0.9f, 0), out hit);
        log.WriteLine($"touching, sideways: {side} f {hit.Fraction} n {hit.Normal} inside {hit.StartedInside}");
        bool down = ps.SweepBox(half, new(0, 0.9f + 0.001f, 0), new(0, 0.5f, 0), out hit);
        log.WriteLine($"1mm above, down: {down} f {hit.Fraction} d {hit.Distance} n {hit.Normal} inside {hit.StartedInside}");
        Assert.True(down);
        Assert.True(hit.Distance < 0.01f);
    }

    [Fact]
    public void ChannelsFilterQueries()
    {
        var ps = Scene();
        ps.AddStaticBox(new(0, 0, 0), Quaternion.Identity, new(1, 1, 1), CollisionChannels.PlayerClip);
        Assert.False(ps.LineTrace(new(0, 5, 0), new(0, -5, 0), out _));                        // traces ignore player clip
        Assert.True(ps.SweepBox(new(0.2f), new(0, 5, 0), new(0, -5, 0), out var hit));         // movement doesn't
        Assert.Equal(1f, hit.Normal.Y, 3);
        Assert.Equal(3.8f, hit.Distance, 2);
    }

    [Fact]
    public void CameraBoomStopsShortOfWalls()
    {
        var w = World.CreateEmpty(WorldType.Game);
        var ps = PhysicsScene.Of(w);
        ps.AddStaticBox(new(0, 1, 3), Quaternion.Identity, new(5, 5, 0.5f));    // a wall 2.5 m behind the pivot
        w.BeginPlay();
        var a = w.SpawnActor<Actor>(new Transform(Vector3.Zero));
        var arm = a.AddComponent<SpringArmComponent>("Boom");
        var look = Quaternion.Identity;                                           // looking down -Z: the arm points +Z

        Assert.True(ps.SweepSphere(0.2f, Vector3.Zero, new Vector3(0, 0, 4), out var hit));
        Assert.Equal(2.3f, hit.Distance, 2);
        var end = arm.GetArmEnd(Vector3.Zero, look);
        Assert.Equal(0.3f, end.Y, 3);
        Assert.InRange(end.Z, 2.25f, 2.31f);                                     // pulled in, the probe clear of the wall
        arm.TargetArmLength = 1f;
        Assert.Equal(1f, arm.GetArmEnd(Vector3.Zero, look).Z, 3);                // nothing in the way
    }

    static Vector3[] Cube(float half) =>
        [new(-half, -half, -half), new(half, -half, -half), new(-half, half, -half), new(half, half, -half),
         new(-half, -half, half), new(half, -half, half), new(-half, half, half), new(half, half, half)];

    [Fact]
    public void DebrisFallsBouncesAndSettlesOnTheFloor()
    {
        var ps = Scene();
        var (p, i) = Quad(0, 20);
        ps.AddStaticMesh(p, i);
        var hull = ps.CreateConvexHull(Cube(0.1f));
        Assert.Equal(0f, hull.Center.Length(), 3);
        var body = ps.AddDynamic(hull, new Vector3(0, 2, 0), Quaternion.Identity, 1f, new DynamicBodySettings(Bounce: 0.4f));
        float lowest = float.MaxValue, peakAfter = float.MinValue;
        bool landed = false;
        for (int step = 0; step < 600; step++)   // 5 s at 120 Hz
        {
            ps.Step(PhysicsScene.FixedTimestep);
            Assert.True(ps.GetBodyPose(body, out var at, out _));
            lowest = MathF.Min(lowest, at.Y);
            if (!landed && at.Y < 0.15f) landed = true;
            else if (landed) peakAfter = MathF.Max(peakAfter, at.Y);
        }
        ps.GetBodyPose(body, out var rest, out _);
        log.WriteLine($"lowest {lowest:F3}, highest after landing {peakAfter:F3}, rests at {rest.Y:F3}");
        Assert.True(lowest > 0.05f, "fell through the floor");
        Assert.True(peakAfter > 0.2f, "didn't bounce");
        Assert.InRange(rest.Y, 0.08f, 0.13f);   // a 10 cm half-size cube lying on the floor

        // Traces and character sweeps go straight through debris.
        Assert.False(ps.LineTrace(rest + new Vector3(0, 1, 0), rest - new Vector3(0, 0.05f, 0), out _));
        Assert.False(ps.SweepBox(new Vector3(0.2f), rest + new Vector3(0, 1, 0), rest + new Vector3(0, 0.25f, 0), out _));   // ends overlapping it, above the floor
        ps.RemoveBody(body);
        Assert.False(ps.GetBodyPose(body, out _, out _));
    }

    [Fact]
    public void DebrisIgnoresBodiesOutsideItsMask()
    {
        var ps = Scene();
        var (p, i) = Quad(0, 20);
        ps.AddStaticMesh(p, i);
        // A hitbox-like query body hovering in the way: debris falls through it onto the floor.
        ps.AddStaticBox(new Vector3(0, 1, 0), Quaternion.Identity, new Vector3(1, 0.1f, 1), channel: 1u << 16);
        var hull = ps.CreateConvexHull(Cube(0.1f));
        var body = ps.AddDynamic(hull, new Vector3(0, 2, 0), Quaternion.Identity, 1f, new DynamicBodySettings());
        for (int step = 0; step < 360; step++) ps.Step(PhysicsScene.FixedTimestep);
        ps.GetBodyPose(body, out var rest, out _);
        Assert.True(rest.Y < 0.5f, $"stopped at {rest.Y}");
    }

    /// <summary>A box shoved along the floor stops as Coulomb friction says (v^2 / 2 mu g).</summary>
    [Theory]
    [InlineData(0.3f)]
    [InlineData(0.8f)]
    public void DebrisSlidingOnTheFloorStopsWithItsFriction(float mu)
    {
        var ps = Scene();
        ps.AddStaticBox(new Vector3(0, -0.5f, 0), Quaternion.Identity, new Vector3(60, 0.5f, 60));
        var hull = ps.CreateConvexHull(Cube(0.1f));
        var body = ps.AddDynamic(hull, new Vector3(0, 0.1f, 0), Quaternion.Identity, 1f, new DynamicBodySettings(Bounce: 0.38f, Friction: mu, LinearDamping: 0, AngularDamping: 0));
        for (int step = 0; step < 60; step++) ps.Step(PhysicsScene.FixedTimestep);
        ps.SetBodyVelocity(body, new Vector3(5, 0, 0), Vector3.Zero);
        ps.GetBodyPose(body, out var start, out _);
        float stopped = -1;
        for (int step = 1; step <= 600; step++)
        {
            ps.Step(PhysicsScene.FixedTimestep);
            ps.GetBodyVelocity(body, out var v, out _);
            if (stopped < 0 && v.Length() < 0.01f) stopped = step / 120f;
        }
        ps.GetBodyPose(body, out var rest, out _);
        float slid = rest.X - start.X, pair = MathF.Sqrt(mu * 0.8f), expected = 25f / (2f * pair * 9.81f);   // the floor is 0.8
        log.WriteLine($"mu {mu}: slid {slid:F2} m in {stopped:F2} s (expected {expected:F2} m)");
        Assert.InRange(slid, expected * 0.85f, expected * 1.15f);
    }

    /// <summary>A 16-sided log rolled along the floor: friction alone doesn't stop it, rolling resistance does,
    /// while in the air its spin is left alone.</summary>
    [Fact]
    public void RollingResistanceStopsARollingLog()
    {
        float Roll(float rolling, out float airSpin)
        {
            var ps = Scene();
            ps.AddStaticBox(new Vector3(0, -0.5f, 0), Quaternion.Identity, new Vector3(100, 0.5f, 100));
            var points = new List<Vector3>();
            for (int k = 0; k < 16; k++)
            {
                float a = k * MathF.Tau / 16;
                foreach (float z in new[] { -0.3f, 0.3f }) points.Add(new Vector3(MathF.Cos(a) * 0.08f, MathF.Sin(a) * 0.08f, z));
            }
            var hull = ps.CreateConvexHull(points.ToArray());
            var settings = new DynamicBodySettings(Friction: 0.8f, RollingDamping: rolling);
            var log1 = ps.AddDynamic(hull, new Vector3(0, 0.08f, 0), Quaternion.Identity, 1f, settings);
            var flier = ps.AddDynamic(hull, new Vector3(50, 200, 0), Quaternion.Identity, 1f, settings);
            for (int step = 0; step < 30; step++) ps.Step(PhysicsScene.FixedTimestep);
            ps.SetBodyVelocity(log1, new Vector3(4, 0, 0), new Vector3(0, 0, -4 / 0.08f));
            ps.SetBodyVelocity(flier, Vector3.Zero, new Vector3(0, 0, 10));
            for (int step = 0; step < 120 * 4; step++) ps.Step(PhysicsScene.FixedTimestep);
            ps.GetBodyPose(log1, out var at, out _);
            ps.GetBodyVelocity(flier, out _, out var w);
            airSpin = w.Length();
            return at.X;
        }
        float free = Roll(0f, out _), resisted = Roll(0.9f, out float spin);
        log.WriteLine($"rolled {free:F2} m freely, {resisted:F2} m with resistance; spin in the air {spin:F2} of 10");
        Assert.True(resisted < free * 0.6f);
        Assert.InRange(resisted, 0.3f, 4f);
        Assert.InRange(spin, 5.8f, 6.2f);   // only the 0.12 angular damping: 10 x 0.88^4
    }
}
