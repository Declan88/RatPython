using System.Numerics;
using Rat.Building;
using Rat.Framework;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Engine.Tests;

public class BuilderTests(ITestOutputHelper log)
{
    /// <summary>Total area of the built triangles whose normal points along <paramref name="dir"/>.</summary>
    internal static float Area(BuildResult r, Vector3 dir)
    {
        float sum = 0;
        foreach (var s in r.Sections.Values)
            for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                var a = s.Positions[s.Indices[i]];
                var b = s.Positions[s.Indices[i + 1]];
                var c = s.Positions[s.Indices[i + 2]];
                var n = Vector3.Cross(b - a, c - a);
                if (Vector3.Dot(Vector3.Normalize(n), dir) > 0.99f) sum += n.Length() * 0.5f;
            }
        return sum;
    }

    /// <summary>Every triangle's winding agrees with its stored normal (front faces are counter-clockwise).</summary>
    internal static void AssertWindingMatchesNormals(BuildResult r)
    {
        foreach (var s in r.Sections.Values)
            for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                var a = s.Positions[s.Indices[i]];
                var b = s.Positions[s.Indices[i + 1]];
                var c = s.Positions[s.Indices[i + 2]];
                var n = Vector3.Cross(b - a, c - a);
                var stored = s.Normals[s.Indices[i]] + s.Normals[s.Indices[i + 1]] + s.Normals[s.Indices[i + 2]];
                Assert.True(Vector3.Dot(n, stored) > 0, $"triangle {i / 3} winds against its normal: {a} {b} {c}, geometric {n}, stored {s.Normals[s.Indices[i]]} {s.Normals[s.Indices[i + 1]]} {s.Normals[s.Indices[i + 2]]}");
            }
    }

    /// <summary>No two upright faces lie over each other facing the same way (they'd flicker, fighting for depth).</summary>
    internal static void AssertNoUprightFacesOverlap(BuildResult r)
    {
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, float D, string Key)>();
        foreach (var (key, s) in r.Sections)
            for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                Vector3 a = s.Positions[s.Indices[i]], b = s.Positions[s.Indices[i + 1]], c = s.Positions[s.Indices[i + 2]];
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() < 1e-10f) continue;
                n = Vector3.Normalize(n);
                if (MathF.Abs(n.Y) < 0.01f) tris.Add((a, b, c, n, Vector3.Dot(n, a), key));
            }
        static bool Inside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n) =>
            Vector3.Dot(Vector3.Cross(b - a, p - a), n) > 1e-5f && Vector3.Dot(Vector3.Cross(c - b, p - b), n) > 1e-5f &&
            Vector3.Dot(Vector3.Cross(a - c, p - c), n) > 1e-5f;
        for (int i = 0; i < tris.Count; i++)
            for (int j = i + 1; j < tris.Count; j++)
            {
                var (t, u) = (tris[i], tris[j]);
                if (Vector3.Dot(t.N, u.N) < 0.999f || MathF.Abs(t.D - u.D) > 2e-3f) continue;
                var ct = (t.A + t.B + t.C) / 3;
                var cu = (u.A + u.B + u.C) / 3;
                Assert.False(Inside(ct, u.A, u.B, u.C, u.N) || Inside(cu, t.A, t.B, t.C, t.N),
                    $"faces overlap: {t.Key} {t.A} {t.B} {t.C} and {u.Key} {u.A} {u.B} {u.C}");
            }
    }

    internal static World EditorWorld() => World.CreateEmpty(WorldType.Editor, name: "Build");

    [Fact]
    public void BentEdgesFollowACircle()
    {
        // A half circle of radius 2: bend (sagitta) 2 over a 4 m chord.
        var path = PathMath.Flatten([new PathPoint(0, 0, 2), new PathPoint(4, 0)], false);
        Assert.True(path.Count > 10);
        foreach (var p in path.Points) Assert.Equal(2f, Vector2.Distance(p, new Vector2(2, 0)), 3);
        Assert.Equal(MathF.PI * 2, path.Length, 1);
        // The bend goes to the left of travel (-Z when walking +X).
        Assert.True(path.Points.Min(p => p.Y) < -1.99f);
    }

    [Fact]
    public void PlainWallIsABox()
    {
        var w = EditorWorld().SpawnActor<WallActor>(Transform.Identity);
        Assert.Equal(10, w.TriangleCount);    // two faces, top and two ends (no underside)
        var b = w.Result.Bounds;
        Assert.Equal(new Vector3(0, 0, -0.15f), b.Min);
        Assert.Equal(new Vector3(4, 3, 0.15f), b.Max);
        Assert.Equal(12f, Area(w.Result, -Vector3.UnitZ), 3);
        Assert.Equal(12f, Area(w.Result, Vector3.UnitZ), 3);
        AssertWindingMatchesNormals(w.Result);
    }

    [Theory]
    [InlineData(OpeningShape.Rectangle)]
    [InlineData(OpeningShape.Arch)]
    [InlineData(OpeningShape.Round)]
    public void OpeningsRemoveTheirArea(OpeningShape shape)
    {
        var world = EditorWorld();
        var w = world.SpawnActor<WallActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        w.Openings.Add(new WallOpening { Position = 2, Bottom = 0.5f, Width = 1, Height = 2, Shape = shape });
        world.FinishSpawning(w);
        float hole = shape switch
        {
            OpeningShape.Arch => 1 * 1.5f + MathF.PI * 0.5f * 0.5f / 2,   // 1.5 m of jamb, then a half circle of radius 0.5
            OpeningShape.Round => MathF.PI * 0.5f * 1f,                   // ellipse, half-axes 0.5 and 1
            _ => 2f,
        };
        log.WriteLine($"{shape}: {w.TriangleCount} triangles, face {Area(w.Result, -Vector3.UnitZ):F4} expected {12 - hole:F4}");
        Assert.Equal(12 - hole, Area(w.Result, -Vector3.UnitZ), 1);
        Assert.Equal(12 - hole, Area(w.Result, Vector3.UnitZ), 1);
        AssertWindingMatchesNormals(w.Result);
        // A row of openings: three windows, 1.5 m apart.
        w.Openings[0].Count = 3;
        w.Openings[0].Spacing = 1.5f;
        w.Openings[0].Position = 0.75f;
        w.Openings[0].Width = 0.6f;
        w.RerunConstruction();
        Assert.True(Area(w.Result, -Vector3.UnitZ) < 12 - hole);
    }

    [Fact]
    public void WallCollisionStopsTracesExceptThroughADoor()
    {
        var world = EditorWorld();
        var w = world.SpawnActor<WallActor>(new Transform(new Vector3(10, 0, 0)), new SpawnParameters { Deferred = true });
        w.Openings.Add(new WallOpening { Position = 1, Width = 1, Height = 2.1f });
        world.FinishSpawning(w);
        var ps = PhysicsScene.Of(world);
        Assert.True(ps.LineTrace(new(13, 1, -2), new(13, 1, 2), out var hit));
        Assert.Equal(1.85f, hit.Distance, 2);
        Assert.Same(w.Geometry, hit.Owner);
        Assert.False(ps.LineTrace(new(11, 1, -2), new(11, 1, 2), out _));          // through the door
        Assert.True(ps.LineTrace(new(11, 2.5f, -2), new(11, 2.5f, 2), out _));     // above it

        // Moving the actor rebuilds its geometry where it now is.
        w.ActorLocation = new Vector3(20, 0, 0);
        w.RerunConstruction();
        Assert.False(ps.LineTrace(new(13, 1, -2), new(13, 1, 2), out _));
        Assert.True(ps.LineTrace(new(23, 1, -2), new(23, 1, 2), out _));
    }

    [Fact]
    public void ClosedCurvedWallMakesARing()
    {
        var world = EditorWorld();
        var w = world.SpawnActor<WallActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // Two half circles: a ring of radius 3.
        w.Points = [new PathPoint(-3, 0, 3), new PathPoint(3, 0, 3)];
        w.Closed = true;
        world.FinishSpawning(w);
        var b = w.Result.Bounds;
        Assert.Equal(-3.15f, b.Min.X, 2);
        Assert.Equal(3.15f, b.Max.Z, 2);
        AssertWindingMatchesNormals(w.Result);
        Assert.Equal(2 * MathF.PI * 3 * 0.3f, Area(w.Result, Vector3.UnitY), 1);   // the top: length × thickness
    }

    [Fact]
    public void SlabHolesAreCutOut()
    {
        var world = EditorWorld();
        var s = world.SpawnActor<FloorSlabActor>(new Transform(new Vector3(0, 2, 0)), new SpawnParameters { Deferred = true });
        s.Holes.Add(new SlabHole { Points = [new(1, 1), new(2, 1), new(2, 3), new(1, 3)] });
        s.BottomFace = true;
        world.FinishSpawning(s);
        Assert.Equal(14f, Area(s.Result, Vector3.UnitY), 3);
        Assert.Equal(14f, Area(s.Result, -Vector3.UnitY), 3);
        Assert.Equal(4 * 0.2f + 1 * 0.2f, Area(s.Result, -Vector3.UnitZ), 3);   // outer edge and the hole's far edge
        AssertWindingMatchesNormals(s.Result);
        var ps = PhysicsScene.Of(world);
        Assert.True(ps.LineTrace(new(0.5f, 5, 0.5f), new(0.5f, -5, 0.5f), out var hit));
        Assert.Equal(3f, hit.Distance, 3);
        Assert.False(ps.LineTrace(new(1.5f, 5, 2), new(1.5f, -5, 2), out _));
    }

    [Fact]
    public void RoomsComeFromWalls()
    {
        (Vector2, Vector2) L(float x0, float y0, float x1, float y1) => (new(x0, y0), new(x1, y1));
        var box = new List<(Vector2, Vector2)> { L(0, 0, 10, 0), L(10, 0, 10, 8), L(10, 8, 0, 8), L(0, 8, 0, 0) };
        Assert.Single(RoomFinder.Find(box));
        Assert.Equal(80f, RoomFinder.Find(box)[0].Area, 3);

        // A wall across makes two rooms; one more from it to the side, a third (a T junction).
        var split = box.Append(L(4, 0, 4, 8)).ToList();
        Assert.Equal([32f, 48f], RoomFinder.Find(split).Select(a => a.Area).Order());
        var three = split.Append(L(4, 5, 10, 5)).ToList();
        Assert.Equal([18f, 30f, 32f], RoomFinder.Find(three).Select(a => a.Area).Order());

        // A half wall sticking out doesn't make a room; crossing walls make four.
        Assert.Single(RoomFinder.Find(box.Append(L(5, 0, 5, 4)).ToList()));
        Assert.Equal(4, RoomFinder.Find(box.Append(L(5, 0, 5, 8)).Append(L(0, 4, 10, 4)).ToList()).Count);

        // A closed room standing on its own in the middle is a hole in the room around it.
        var inner = box.Concat([L(4, 3, 6, 3), L(6, 3, 6, 5), L(6, 5, 4, 5), L(4, 5, 4, 3)]).ToList();
        var rooms = RoomFinder.Find(inner).OrderBy(a => a.Area).ToList();
        Assert.Equal(2, rooms.Count);
        Assert.Equal(4f, rooms[0].Area, 3);
        Assert.Equal(76f, rooms[1].Area, 3);
        Assert.Single(rooms[1].Holes);
        Assert.False(rooms[1].Contains(new Vector2(5, 4)));
        Assert.True(rooms[1].Contains(new Vector2(1, 1)));
    }

    static BuildingActor House(World world)
    {
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true, Name = "House" });
        b.Storeys = 2;
        b.BayWindows = true;
        // Inside wall drawn on the outside wall's centre line: its ends snap onto the inner face.
        b.Interior.Add(new InteriorWall { Storey = 0, Start = new(5, 0), End = new(5, 8) });
        b.Rooms.Add(new RoomInfo { Storey = 0, Seed = new(2, 4), Name = "Kitchen", WallMaterial = "tiles" });
        b.Openings.Add(new WallOpening { Position = 2.5f, Width = 1, Height = 2.2f });
        b.FloorHoles.Add(new FloorHole { Storey = 1, Points = [new(7, 1), new(9, 1), new(9, 4), new(7, 4)] });
        world.FinishSpawning(b);
        return b;
    }

    [Fact]
    public void BuildingFindsRoomsPerStorey()
    {
        var b = House(EditorWorld());
        Assert.Equal(2, b.FoundRooms.Count(r => r.Storey == 0));
        Assert.Single(b.FoundRooms, r => r.Storey == 1);
        var kitchen = b.RoomAt(0, new Vector2(2, 4));
        Assert.Equal("Kitchen", kitchen.Name);
        Assert.Equal(4.725f * 7.6f, kitchen.Area.Area, 2);        // from the inner face at x = 0.2 to the inside wall's face
        Assert.Equal(9.6f * 7.6f, b.FoundRooms.Single(r => r.Storey == 1).Area.Area, 2);
        Assert.NotNull(b.RoomAt(0, new Vector2(8, 4)));
        Assert.Null(b.RoomAt(0, new Vector2(-1, 4)));
        Assert.True(b.Result.Sections.ContainsKey("tiles"));     // the kitchen's walls
        AssertWindingMatchesNormals(b.Result);
        log.WriteLine($"house: {b.TriangleCount} triangles, {b.Result.Sections.Count} materials");
    }

    [Fact]
    public void NewBuildingsAreOneRoomWithoutWindows()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity);
        Assert.Equal(1, b.Storeys);
        Assert.Single(b.FoundRooms);
        var ps = PhysicsScene.Of(world);
        foreach (float x in new[] { 1.67f, 5f, 8.33f })
            Assert.True(ps.LineTrace(new(x, 1.7f, -1), new(x, 1.7f, 0.5f), out _));   // solid wall, no windows
        Assert.True(ps.LineTrace(new(3, 10, 3), new(3, -1, 3), out var hit));
        Assert.Equal(10f - 3.5f, hit.Distance, 3);                                    // the roof, one storey up
    }

    [Fact]
    public void OpenBuildingsHaveNoRoofAndLowWallsStopShort()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Roof = RoofShape.None;
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Height = 1f });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        Assert.True(ps.LineTrace(new(3, 10, 3), new(3, -1, 3), out var hit));
        Assert.Equal(10f, hit.Distance, 3);                                    // straight down to the floor: no roof, no ceiling
        Assert.True(b.Result.Bounds.Max.Y < b.StoreyHeight + 0.01f);          // no parapet either
        Assert.DoesNotContain(world.Actors, a => a is PointLight && a.Owner == b);   // no ceiling to hang lights from
        Assert.False(ps.LineTrace(new(3, 1.5f, 4), new(7, 1.5f, 4), out _));   // over the low wall
        Assert.True(ps.LineTrace(new(3, 0.5f, 4), new(7, 0.5f, 4), out _));    // into it
    }

    [Fact]
    public void RaysFindTheNearestFaceAndWhichSide()
    {
        var quad = new Rat.Assets.MeshData
        {
            Positions = [new(0, 0, 0), new(0, 0, 4), new(4, 0, 4), new(4, 0, 0)],
            Indices = [0, 1, 2, 0, 2, 3],   // counter-clockwise seen from above: facing up
        };
        var higher = new Rat.Assets.MeshData { Positions = quad.Positions.Select(p => p + new Vector3(0, 2, 0)).ToArray(), Indices = quad.Indices };
        var scene = new Rat.Lighting.RayScene();
        scene.Add(7, quad);
        scene.Add(8, higher);
        scene.Build();
        Assert.True(scene.Trace(new(1, 5, 1), -Vector3.UnitY, 0, 100, out var hit));
        Assert.Equal(8, hit.Owner);
        Assert.Equal(3f, hit.T, 4);
        Assert.True(hit.Front);
        Assert.True(scene.Trace(new(1, 1, 1), -Vector3.UnitY, 0, 100, out hit));
        Assert.Equal(7, hit.Owner);
        Assert.True(scene.Trace(new(1, 1, 1), Vector3.UnitY, 0, 100, out hit));
        Assert.False(hit.Front);                                               // the underside of the upper one
        Assert.False(scene.Trace(new(6, 5, 1), -Vector3.UnitY, 0, 100, out _));
    }

    [Fact]
    public void RoomsCanBeRaisedOrSunkAndRampsJoinThem()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8) });
        b.Interior[0].Openings.Add(new WallOpening { Position = 4, Width = 1.2f, Height = 2.2f });
        b.Zones.Add(new FloorZone { Seed = new(2, 4), FloorHeight = 0.6f });
        b.Zones.Add(new FloorZone { Seed = new(8, 4), FloorHeight = -0.3f });
        b.Ramps.Add(new FloorRamp { Start = new(8.5f, 1), End = new(8.5f, 5), Width = 1, StartHeight = -0.3f, EndHeight = 0.3f });
        b.Ramps.Add(new FloorRamp { Start = new(7, 1), End = new(7, 5), Width = 1, StartHeight = 0, EndHeight = 0.6f, Steps = true });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float FloorAt(float x, float z)
        {
            Assert.True(ps.LineTrace(new(x, 3, z), new(x, -2, z), out var hit));
            return 3 - hit.Distance;
        }
        Assert.Equal(0.6f, FloorAt(2, 4), 3);    // raised
        Assert.Equal(-0.3f, FloorAt(6, 6.5f), 3);  // sunken
        Assert.Equal(0f, FloorAt(8.5f, 3), 2);   // half way up the ramp
        // Steps: 0.6 m in 0.19 m risers is 4 steps of 0.15, each a metre long.
        Assert.Equal(0.15f, FloorAt(7, 1.5f), 3);
        Assert.Equal(0.45f, FloorAt(7, 3.5f), 3);
        // Through the doorway at knee height: the raised floor's edge is a step face.
        Assert.True(ps.LineTrace(new(6, 0.3f, 4), new(4, 0.3f, 4), out var step));
        Assert.InRange(6 - step.Distance, 4.8f, 5.2f);
        AssertWindingMatchesNormals(b.Result);

        // Too high for the storey: kept a metre under the ceiling.
        b.Zones[0].FloorHeight = 3f;
        b.RerunConstruction();
        Assert.Equal(b.StoreyHeight - b.FloorThickness - 1f, FloorAt(2, 4), 3);
    }

    [Fact]
    public void OpenWallsJoinRoomsWithTheirOwnSlopesAndCeilings()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // Three rooms in one space: level, a slope up 0.9 m, a landing 1.2 m up under a lower ceiling.
        b.Interior.Add(new InteriorWall { Start = new(3, 0), End = new(3, 8), Open = true });
        b.Interior.Add(new InteriorWall { Start = new(6, 0), End = new(6, 8), Open = true });
        b.Zones.Add(new FloorZone { Seed = new(4.5f, 4), FloorHeight = 0.45f, FloorSlope = new(0.3f, 0) });
        b.Zones.Add(new FloorZone { Seed = new(8, 4), FloorHeight = 1.2f, CeilingHeight = 2.4f });
        world.FinishSpawning(b);
        Assert.Equal(3, b.FoundRooms.Count);
        var ps = PhysicsScene.Of(world);
        float FloorAt(float x, float z)
        {
            Assert.True(ps.LineTrace(new(x, 2, z), new(x, -2, z), out var hit));   // under the landing's ceiling
            return 2 - hit.Distance;
        }
        Assert.Equal(0f, FloorAt(1.5f, 4), 3);
        Assert.Equal(0.15f, FloorAt(3.5f, 4), 3);   // the slope: 0.3 m a metre from x = 3
        Assert.Equal(0.75f, FloorAt(5.5f, 2), 3);
        Assert.Equal(1.2f, FloorAt(8, 4), 3);

        // No walls between them: at head height, straight through to the outside wall.
        Assert.True(ps.LineTrace(new(1, 1.8f, 4), new(9.9f, 1.8f, 4), out var hit));
        Assert.InRange(1 + hit.Distance, 9.7f, 9.85f);
        // Where the slope's top (0.9) meets the landing (1.2): a 0.3 m step at the open wall.
        Assert.True(ps.LineTrace(new(4.5f, 1.05f, 4), new(9, 1.05f, 4), out hit));
        Assert.InRange(4.5f + hit.Distance, 5.95f, 6.05f);
        // The landing's lower ceiling, and the drop at its edge seen from the taller room.
        Assert.True(ps.LineTrace(new(8, 2, 4), new(8, 5, 4), out hit));
        Assert.Equal(2.4f, 2 + hit.Distance, 3);
        Assert.True(ps.LineTrace(new(1.5f, 2, 4), new(1.5f, 5, 4), out hit));
        Assert.Equal(b.StoreyHeight - b.FloorThickness, 2 + hit.Distance, 3);
        Assert.True(ps.LineTrace(new(4.5f, 3.0f, 4), new(9, 3.0f, 4), out hit));
        Assert.InRange(4.5f + hit.Distance, 5.95f, 6.05f);
        AssertWindingMatchesNormals(b.Result);

        // Its lights hang under its own ceiling.
        var lights = world.Actors.OfType<PointLight>().Where(l => l.Owner == b && l.ActorLocation.X > 6).ToList();
        Assert.NotEmpty(lights);
        Assert.All(lights, l => Assert.Equal(2.4f - 0.25f, l.ActorLocation.Y, 3));

        // A ceiling can't come down within a metre of the floor.
        b.Zones[1].CeilingHeight = 1.5f;
        b.RerunConstruction();
        Assert.Equal(2.2f, b.CeilingAt(b.ZoneAt(0, new(8, 4))), 3);
    }

    [Fact]
    public void BordersDivideOneRoomsFloorIntoZones()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // One room (inside 0.2..9.8 x 0.2..7.8): level, then steps up 0.6 m, then a landing with a raised box on it.
        b.Borders.Add(new ZoneBorder { Points = [new(3, 0.2f), new(3, 7.8f)] });
        b.Borders.Add(new ZoneBorder { Points = [new(6, 0.2f), new(6, 7.8f)] });
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(7, 2), new(9, 2), new(9, 5), new(7, 5)] });
        b.Zones.Add(new FloorZone { Seed = new(4.5f, 4), FloorHeight = 0.3f, FloorSlope = new(0.2f, 0), Steps = true });
        b.Zones.Add(new FloorZone { Seed = new(6.5f, 6), FloorHeight = 0.6f });
        b.Zones.Add(new FloorZone { Seed = new(8, 3.5f), FloorHeight = 1f, CeilingHeight = 2.5f });
        world.FinishSpawning(b);
        var room = Assert.Single(b.FoundRooms);
        Assert.Equal(4, room.Zones.Count);
        var ps = PhysicsScene.Of(world);
        float FloorAt(float x, float z)
        {
            Assert.True(ps.LineTrace(new(x, 2.2f, z), new(x, -2, z), out var hit));
            return 2.2f - hit.Distance;
        }
        Assert.Equal(0f, FloorAt(1.5f, 4), 3);
        // 0.6 m in four steps of 0.15: the first a step up from the level floor, the last level with the landing.
        Assert.Equal(0.15f, FloorAt(3.2f, 4), 3);
        Assert.Equal(0.3f, FloorAt(4.4f, 4), 3);
        Assert.Equal(0.45f, FloorAt(5f, 4), 3);
        Assert.Equal(0.6f, FloorAt(5.9f, 1), 3);
        Assert.Equal(0.6f, FloorAt(6.5f, 6), 3);
        Assert.Equal(1f, FloorAt(8, 3.5f), 3);
        // The second riser (0.15 to 0.3) where the slope reaches 0.15: x = 3.75.
        Assert.True(ps.LineTrace(new(3.1f, 0.2f, 4), new(6, 0.2f, 4), out var hit));
        Assert.InRange(3.1f + hit.Distance, 3.7f, 3.8f);
        // One space: nothing at head height across it.
        Assert.True(ps.LineTrace(new(1, 1.8f, 7), new(9.9f, 1.8f, 7), out hit));
        Assert.InRange(1 + hit.Distance, 9.7f, 9.85f);
        // The box's own ceiling.
        Assert.True(ps.LineTrace(new(8, 1.5f, 3.5f), new(8, 5, 3.5f), out hit));
        Assert.Equal(2.5f, 1.5f + hit.Distance, 3);
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void ATaperedInsetMakesAPit()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // Like Blender's inset then the middle pushed down: a ring from 2..8 x 2..6 sloping down to a 4..6 x 3..5 floor 1 m down.
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(2, 2), new(8, 2), new(8, 6), new(2, 6)] });
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(4, 3), new(6, 3), new(6, 5), new(4, 5)] });
        b.Zones.Add(new FloorZone { Seed = new(3, 4), Taper = true });
        b.Zones.Add(new FloorZone { Seed = new(5, 4), FloorHeight = -1f });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float FloorAt(float x, float z)
        {
            Assert.True(ps.LineTrace(new(x, 2, z), new(x, -3, z), out var hit));
            return 2 - hit.Distance;
        }
        Assert.Equal(0f, FloorAt(1, 4), 3);
        Assert.Equal(-0.5f, FloorAt(3, 4), 2);      // half way down the left side
        Assert.Equal(-0.5f, FloorAt(5, 2.5f), 2);   // and the front side, sloping its own way
        Assert.Equal(-1f, FloorAt(5, 4), 3);
        // Looking out of the pit at knee height: the slope, not a wall standing up at the pit's edge.
        Assert.True(ps.LineTrace(new(5, -0.2f, 4), new(0.5f, -0.2f, 4), out var hit));
        Assert.InRange(5 - hit.Distance, 2.3f, 2.5f);
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void ATaperedCeilingSlopesDownToALowerOneInside()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // A coffer the other way up: the ring's ceiling slopes from the storey's full height down to a 2.2 m soffit.
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(2, 2), new(8, 2), new(8, 6), new(2, 6)] });
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(4, 3), new(6, 3), new(6, 5), new(4, 5)] });
        b.Zones.Add(new FloorZone { Seed = new(3, 4), TaperCeiling = true });
        b.Zones.Add(new FloorZone { Seed = new(5, 4), CeilingHeight = 2.2f });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float CeilingAt(float x, float z)
        {
            Assert.True(ps.LineTrace(new(x, 0.5f, z), new(x, 20, z), out var hit));
            return 0.5f + hit.Distance;
        }
        float full = b.StoreyHeight - b.FloorThickness;
        Assert.Equal(full, CeilingAt(1, 4), 3);
        Assert.Equal((full + 2.2f) / 2, CeilingAt(3, 4), 2);   // half way along the slope
        Assert.Equal(2.2f, CeilingAt(5, 4), 3);
        // No bulkhead hanging at the soffit's edge: from inside it, looking out under the slope, nothing until the walls.
        Assert.True(ps.LineTrace(new(5, 2.3f, 4), new(0.5f, 2.3f, 4), out var hit));
        Assert.InRange(5 - hit.Distance, 3.8f, 4.0f);   // meets the slope just outside the soffit
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void ACeilingSlopesWithItsFloorDownACorridor()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // A corridor 2..8 x 3..5 rising 1 m along x, floor and ceiling together (2.2 m clear all the way).
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(2, 3), new(8, 3), new(8, 5), new(2, 5)] });
        var slope = new Vector2(1f / 6f, 0);
        b.Zones.Add(new FloorZone { Seed = new(5, 4), FloorHeight = 0.5f, FloorSlope = slope, CeilingHeight = 2.7f, CeilingSlope = slope });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float Up(float x, float from)
        {
            Assert.True(ps.LineTrace(new(x, from, 4), new(x, 20, 4), out var hit));
            return from + hit.Distance;
        }
        float Down(float x)
        {
            Assert.True(ps.LineTrace(new(x, 2, 4), new(x, -3, 4), out var hit));
            return 2 - hit.Distance;
        }
        var zone = b.ZoneAt(0, new(5, 4));
        foreach (float x in (ReadOnlySpan<float>)[2.5f, 5f, 7.5f])
        {
            float floor = Down(x);
            Assert.Equal(0.5f + (x - 5) / 6f, floor, 2);
            Assert.Equal(floor + 2.2f, Up(x, floor + 0.1f), 2);
            Assert.Equal(floor + 2.2f, b.CeilingAt(zone, new(x, 4)), 2);
        }
        var (low, high) = b.CeilingRange(zone);
        Assert.Equal(2.2f, low, 2);
        Assert.Equal(3.2f, MathF.Min(high, b.StoreyHeight - b.FloorThickness), 2);
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void ARoomCanRiseThroughTheStoreyAbove()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Storeys = 2;
        float h = b.StoreyHeight, ft = b.FloorThickness, full = h - ft;
        // A double-height hall 2..8 x 2..6 on the ground floor: its ceiling up at the first floor's.
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(2, 2), new(8, 2), new(8, 6), new(2, 6)] });
        b.Zones.Add(new FloorZone { Seed = new(5, 4), CeilingHeight = h + full });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        Assert.True(ps.LineTrace(new(5, 1, 4), new(5, 20, 4), out var hit));
        Assert.Equal(h + full, 1 + hit.Distance, 3);                 // no first floor in the way
        Assert.True(ps.LineTrace(new(5, h + 1.5f, 4), new(5, -1, 4), out hit));
        Assert.Equal(0f, h + 1.5f - hit.Distance, 3);                // looking down from the first floor: the hall's floor
        Assert.True(ps.LineTrace(new(1, h + 1.5f, 4), new(1, -1, 4), out hit));
        Assert.Equal(h, h + 1.5f - hit.Distance, 3);                 // beside it, the first floor
        var over = b.ZoneAt(1, new(5, 4));
        Assert.True(over.Open);
        Assert.Same(b.ZoneAt(0, new(5, 4)), over.Below);
        // The first floor's edge round the opening, seen from inside the hall.
        Assert.True(ps.LineTrace(new(5, h - ft / 2, 4), new(0.5f, h - ft / 2, 4), out hit));
        Assert.Equal(2f, 5 - hit.Distance, 2);
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void WallsBesideARisingRoomGoUpWithItsCeiling()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Storeys = 2;
        float h = b.StoreyHeight, ft = b.FloorThickness, full = h - ft;
        // A hall west of x = 4 up to the roof; east of it, the front room (z < 4) has a ceiling sloping down eastwards
        // from well into the first floor at the hall to under the ground floor's ceiling at the east wall.
        b.Interior.Add(new InteriorWall { Start = new(4, 0), End = new(4, 8), Thickness = 0.2f });
        b.Interior.Add(new InteriorWall { Start = new(4, 4), End = new(10, 4), Thickness = 0.2f });
        b.Interior.Add(new InteriorWall { Start = new(4, 6), End = new(10, 6), Thickness = 0.2f, Height = 2f });
        b.Zones.Add(new FloorZone { Seed = new(2, 4), CeilingHeight = 2 * h - ft });
        b.Zones.Add(new FloorZone { Seed = new(7, 2), CeilingHeight = h + 0.5f, CeilingSlope = new(-0.5f, 0) });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        // Across the hall at the first floor's height, and just under the roof: the wall that divides it from the rest.
        foreach (float y in (ReadOnlySpan<float>)[h + 1.5f, 2 * h - ft - 0.05f])
        {
            Assert.True(ps.LineTrace(new(2, y, 7), new(9.5f, y, 7), out var hit));
            Assert.Equal(3.9f, 2 + hit.Distance, 2);
        }
        // The wall along the sloping room comes up to the top of the slab over it (flush with the floor over it) and,
        // past where the ceiling dips under the storey's, stops under the first floor.
        foreach (float x in (ReadOnlySpan<float>)[5f, 6f, 7.5f])
        {
            float top = h + 0.5f - 0.5f * (x - 7) + ft;
            Assert.True(ps.LineTrace(new(x, 2 * h - 0.5f, 4), new(x, 0, 4), out var hit));
            Assert.Equal(top, 2 * h - 0.5f - hit.Distance, 2);
        }
        Assert.True(ps.LineTrace(new(9.5f, 2 * h - 0.5f, 4), new(9.5f, 0, 4), out var floor));
        Assert.Equal(h, 2 * h - 0.5f - floor.Distance, 2);
        // A wall with its own height stays at it.
        Assert.True(ps.LineTrace(new(7, 2.5f, 7), new(7, 0, 7), out var low));
        Assert.Equal(0f, 2.5f - low.Distance, 2);
        Assert.True(ps.LineTrace(new(7, 2.5f, 6), new(7, 0, 6), out low));
        Assert.Equal(2f, 2.5f - low.Distance, 2);
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void InsideWallsMeetingAtACornerLeaveNoNotch()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // A room standing free in the middle, its four walls end to end.
        Vector2[] c = [new(3, 3), new(6, 3), new(6, 5), new(3, 5)];
        for (int i = 0; i < 4; i++) b.Interior.Add(new InteriorWall { Start = c[i], End = c[(i + 1) % 4], Thickness = 0.2f });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        // Just outside each corner, along the outer faces: the corner is filled out to them.
        Assert.True(ps.LineTrace(new(2, 1.5f, 2.95f), new(4, 1.5f, 2.95f), out var hit));
        Assert.Equal(2.9f, 2 + hit.Distance, 3);
        Assert.True(ps.LineTrace(new(7, 1.5f, 5.05f), new(5, 1.5f, 5.05f), out hit));
        Assert.Equal(6.1f, 7 - hit.Distance, 3);
        Assert.True(ps.LineTrace(new(6.05f, 1.5f, 2), new(6.05f, 1.5f, 4), out hit));
        Assert.Equal(2.9f, 2 + hit.Distance, 3);
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void PartsStandOnTheirOwnStoreys()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        float h = b.StoreyHeight, ft = b.FloorThickness;
        // Two storeys, the footprint only on the ground floor; a room on its own beside it (ground floor), and a
        // room on the first floor standing on the footprint's roof.
        b.Storeys = 2;
        b.FootprintStoreys = 1;
        b.Parts.Add(new BuildingPart { Points = [new(14, 0), new(18, 0), new(18, 4), new(14, 4)], Storey = 0 });
        b.Parts.Add(new BuildingPart { Points = [new(0, 0), new(5, 0), new(5, 8), new(0, 8)], Storey = 1,
            Openings = [new WallOpening { Position = 2.5f, Bottom = h, Width = 1f, Height = 2f }] });
        world.FinishSpawning(b);
        Assert.Equal(3, b.Blocks.Count);
        Assert.Equal(2, b.FoundRooms.Count(r => r.Storey == 0));
        Assert.Single(b.FoundRooms, r => r.Storey == 1);
        Assert.Equal(1, b.FoundRooms.Single(r => r.Storey == 1).Block.Part);
        var ps = PhysicsScene.Of(world);
        float Down(float x, float z) => ps.LineTrace(new(x, 20, z), new(x, -1, z), out var hit) ? 20 - hit.Distance : float.NaN;
        Assert.Equal(h, Down(16, 2), 3);            // the room on its own: one storey
        Assert.Equal(2 * h, Down(2.5f, 4), 3);      // the room on the roof: its own roof
        Assert.Equal(h, Down(8, 4), 3);             // the rest of the footprint's roof
        // Inside the room on the roof: its floor on the footprint's slab, its ceiling a storey up.
        Assert.True(ps.LineTrace(new(2.5f, h + 1, 4), new(2.5f, 0.5f, 4), out var down));
        Assert.Equal(h, h + 1 - down.Distance, 3);
        Assert.True(ps.LineTrace(new(2.5f, h + 1, 4), new(2.5f, 20, 4), out var up));
        Assert.Equal(2 * h - ft, h + 1 + up.Distance, 3);
        // Its door, in the wall along z = 0, a storey up.
        Assert.False(ps.LineTrace(new(2.5f, h + 1, -1), new(2.5f, h + 1, 1), out _));
        Assert.True(ps.LineTrace(new(2.5f, 1, -1), new(2.5f, 1, 1), out _));
        // Between the two, the empty first floor: nothing over the footprint's roof there.
        Assert.False(ps.LineTrace(new(12, h + 1, 4), new(5.5f, h + 1, 4), out _));
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void DoorwaysHaveAFloorAndSurviveAWallDrawnTwice()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // A wall with a door at z = 4, and the same wall drawn again on top of it, without one.
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Thickness = 0.4f, Openings = [new WallOpening { Position = 4, Width = 1, Height = 2.1f }] });
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Thickness = 0.4f });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        Assert.False(ps.LineTrace(new(4, 1, 4), new(6, 1, 4), out _));    // the doorway is open
        Assert.True(ps.LineTrace(new(4, 1, 2), new(6, 1, 2), out _));     // the wall beside it isn't
        // Under the door, in the wall's thickness, a threshold: no gap down through the floor.
        Assert.True(ps.LineTrace(new(5, 1, 4), new(5, -1, 4), out var hit));
        Assert.Equal(0f, 1 - hit.Distance, 3);
        Assert.Equal(2, b.FoundRooms.Count);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void ARoomCanBeOpenToTheSky()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        float h = b.StoreyHeight, ft = b.FloorThickness;
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Thickness = 0.4f });
        b.Rooms.Add(new RoomInfo { Seed = new(2.5f, 4), Roof = false });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float Down(float x, float z) => ps.LineTrace(new(x, 20, z), new(x, -1, z), out var hit) ? 20 - hit.Distance : float.NaN;
        Assert.Equal(0f, Down(2.5f, 4), 3);      // no roof, no ceiling: down to its floor
        Assert.Equal(h, Down(7.5f, 4), 3);       // the room next door keeps its roof
        // The roof's edge closes off round it, down to the top of the wall.
        Assert.True(ps.LineTrace(new(2.5f, h - ft * 0.5f, 4), new(8, h - ft * 0.5f, 4), out var edge));
        Assert.Equal(4.8f, 2.5f + edge.Distance, 3);
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void ATaperedCeilingUpToARaisedOneRisesThroughTheRoofWithIt()
    {
        // A coffer (the user's demo room): a ring tapering from the storey's ceiling (3.25) up to a middle raised to
        // 3.75, over the roof's underside, so both go up through the roof. The slope runs on up to the middle, with
        // the roof over it a slab's thickness higher: not cut off where it meets the roof, with a skirt round the middle.
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        float ft = b.FloorThickness;
        b.Footprint = [new(0, -2), new(10, -2), new(10, 8), new(0, 8)];
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(8.3f, -0.3f), new(8.3f, 6.3f), new(1.7f, 6.3f), new(1.7f, -0.3f)] });
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(6.8f, 4.8f), new(3.2f, 4.8f), new(3.2f, 1.2f), new(6.8f, 1.2f)] });
        b.Zones.Add(new FloorZone { Seed = new(5, 3), CeilingHeight = 3.75f });
        b.Zones.Add(new FloorZone { Seed = new(7.8f, 3.6f), TaperCeiling = true });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float Up(float x, float z) => ps.LineTrace(new(x, 1, z), new(x, 30, z), out var hit) ? 1 + hit.Distance : float.NaN;
        float Down(float x, float z) => ps.LineTrace(new(x, 30, z), new(x, 1, z), out var hit) ? 30 - hit.Distance : float.NaN;
        // From the ring's outer edge (x 1.7) to the middle's (x 3.2): 3.25 up to 3.75, a third of a metre per metre.
        foreach (float x in new[] { 2.0f, 2.5f, 2.75f, 3.0f })
        {
            float slope = 3.25f + (x - 1.7f) / 3f;
            Assert.Equal(slope, Up(x, 3), 3);
            Assert.Equal(slope + ft, Down(x, 3), 3);
        }
        Assert.Equal(3.75f, Up(5, 3), 3);
        Assert.Equal(3.75f + ft, Down(5, 3), 3);
        Assert.Equal(3.5f, Down(1, 3), 3);   // the flat roof round it
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void AnEmptyRoomIsSpaceInsideItsWalls()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        float h = b.StoreyHeight, ft = b.FloorThickness;
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Thickness = 0.4f });
        b.Rooms.Add(new RoomInfo { Seed = new(2.5f, 4), Empty = true });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        Assert.Equal(2, b.FoundRooms.Count);   // still a room, inside its walls
        Assert.False(ps.LineTrace(new(2.5f, 20, 4), new(2.5f, -1, 4), out _));   // no roof, no ceiling, no floor
        Assert.True(ps.LineTrace(new(7.5f, 20, 4), new(7.5f, -1, 4), out var hit));
        Assert.Equal(h, 20 - hit.Distance, 3);   // the room next door keeps its roof
        // Its walls stay: the inside one, and the outside ones round it; the roof's edge closes off over the wall.
        Assert.True(ps.LineTrace(new(2.5f, 1, 4), new(8, 1, 4), out hit));
        Assert.Equal(4.8f, 2.5f + hit.Distance, 3);
        Assert.True(ps.LineTrace(new(2.5f, 1, 4), new(-2, 1, 4), out _));
        Assert.True(ps.LineTrace(new(2.5f, h - ft * 0.5f, 4), new(8, h - ft * 0.5f, 4), out hit));
        Assert.Equal(4.8f, 2.5f + hit.Distance, 3);
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void BlocksThatMeetShareOneWall()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // A part against the footprint's east wall (x = 10), left unjoined; and an inside wall drawn right along the
        // west wall (x = 0), with a door in it.
        b.Parts.Add(new BuildingPart { Points = [new(10, 0), new(14, 0), new(14, 4), new(10, 4)] });
        b.Interior.Add(new InteriorWall { Start = new(0, 2), End = new(0, 6), Thickness = 0.4f, Openings = [new WallOpening { Position = 1, Width = 1, Height = 2.1f }] });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        // From the part's room, the one wall between them: the footprint's, its face 0.2 m out from x = 10.
        Assert.True(ps.LineTrace(new(12, 1, 2), new(8, 1, 2), out var hit));
        Assert.Equal(10.2f, 12 - hit.Distance, 3);
        Assert.True(ps.LineTrace(new(8, 1, 2), new(12, 1, 2), out hit));
        Assert.Equal(9.8f, 8 + hit.Distance, 3);
        // The inside wall along the west wall isn't built in it; its door is a doorway in the outside wall.
        Assert.False(ps.LineTrace(new(-1, 1, 3), new(1, 1, 3), out _));
        Assert.True(ps.LineTrace(new(1, 1, 5), new(-1, 1, 5), out hit));
        Assert.Equal(0.2f, 1 - hit.Distance, 3);
        Assert.Equal(2, b.FoundRooms.Count);
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void ADoorwayNearACornerGoesStraightThroughTheWall()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        // 1 m from the corner at (0, 0), in the wall along z = 0: its sides at x = 0.55 and 1.45 on both faces.
        b.Openings.Add(new WallOpening { Position = 1f, Width = 0.9f, Height = 2.1f });
        b.BayWindows = false;
        b.WindowWidth = 0;
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        float half = b.WallThickness * 0.5f;
        foreach (float z in new[] { -half + 0.02f, 0f, half - 0.02f })
        {
            Assert.True(ps.LineTrace(new(1f, 1f, z), new(-1f, 1f, z), out var hit));
            Assert.Equal(0.55f, 1f - hit.Distance, 3);
            Assert.True(ps.LineTrace(new(1f, 1f, z), new(3f, 1f, z), out hit));
            Assert.Equal(1.45f, 1f + hit.Distance, 3);
        }
        AssertWindingMatchesNormals(b.Result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoomCanRiseThroughAFlatRoof(bool openDivider)
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        float h = b.StoreyHeight, ft = b.FloorThickness;
        // One storey; the west room (x < 5) up to 5 m, the roof stepping up over it.
        b.Interior.Add(new InteriorWall { Start = new(5, 0), End = new(5, 8), Thickness = 0.4f, Open = openDivider });
        b.Zones.Add(new FloorZone { Seed = new(2, 4), CeilingHeight = 5 });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        Assert.True(ps.LineTrace(new(2, 1, 4), new(2, 20, 4), out var hit));
        Assert.Equal(5f, 1 + hit.Distance, 3);                         // its ceiling
        Assert.True(ps.LineTrace(new(2, 20, 4), new(2, 0, 4), out hit));
        Assert.Equal(5 + ft, 20 - hit.Distance, 3);                    // the roof over it
        Assert.True(ps.LineTrace(new(8, 20, 4), new(8, 0, 4), out hit));
        Assert.Equal(h, 20 - hit.Distance, 3);                         // the rest of the roof
        Assert.True(ps.LineTrace(new(-2, 4.5f, 4), new(2, 4.5f, 4), out hit));
        Assert.Equal(-0.2f, -2 + hit.Distance, 3);                     // the outside wall goes up round it
        // Between it and the lower roof: a wall, from inside and from the roof next door.
        float inner = openDivider ? 5f : 4.8f, outer = openDivider ? 5.4f : 5.2f;
        Assert.True(ps.LineTrace(new(2, 4.5f, 4), new(9, 4.5f, 4), out hit));
        Assert.Equal(inner, 2 + hit.Distance, 3);
        Assert.True(ps.LineTrace(new(9, 4.5f, 4), new(2, 4.5f, 4), out hit));
        Assert.Equal(outer, 9 - hit.Distance, 3);
        Assert.False(ps.LineTrace(new(12, 5 + ft + 0.1f, 4), new(-3, 5 + ft + 0.1f, 4), out _));   // nothing over its roof
        AssertWindingMatchesNormals(b.Result);
        AssertNoUprightFacesOverlap(b.Result);
    }

    [Fact]
    public void ASlopedRoofKeepsRoomsUnderIt()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Roof = RoofShape.Gable;
        b.Zones.Add(new FloorZone { Seed = new(2, 4), CeilingHeight = 5 });
        world.FinishSpawning(b);
        Assert.False(b.RoofRises);
        Assert.Equal(b.StoreyHeight - b.FloorThickness, b.CeilingAt(b.ZoneAt(0, new(2, 4))), 3);
    }

    [Fact]
    public void ACorridorCanClimbToTheStoreyAbove()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Storeys = 2;
        float h = b.StoreyHeight;
        // 2..8 x 3..5, its floor from the ground floor at x = 2 up to the first floor at x = 8, 2.2 m clear all the way.
        b.Borders.Add(new ZoneBorder { Closed = true, Points = [new(2, 3), new(8, 3), new(8, 5), new(2, 5)] });
        var slope = new Vector2(h / 6, 0);
        b.Zones.Add(new FloorZone { Seed = new(5, 4), FloorHeight = h / 2, FloorSlope = slope, CeilingHeight = h / 2 + 2.2f, CeilingSlope = slope });
        world.FinishSpawning(b);
        var ps = PhysicsScene.Of(world);
        foreach (float x in (ReadOnlySpan<float>)[2.5f, 5f, 7.5f])
        {
            float floor = (x - 2) * h / 6;
            Assert.True(ps.LineTrace(new(x, floor + 1, 4), new(x, -1, 4), out var hit));
            Assert.Equal(floor, floor + 1 - hit.Distance, 2);
            Assert.True(ps.LineTrace(new(x, floor + 1, 4), new(x, 20, 4), out hit));
            Assert.Equal(floor + 2.2f, floor + 1 + hit.Distance, 2);   // its own ceiling, never the first floor's slab
        }
        // At the top it comes out onto the first floor: nothing across the end.
        Assert.False(ps.LineTrace(new(7.8f, h + 1, 4), new(9.5f, h + 1, 4), out _));
        // Over its low end the first floor is whole.
        Assert.True(ps.LineTrace(new(2.5f, h + 1, 4), new(2.5f, -1, 4), out var top));
        Assert.Equal(h, h + 1 - top.Distance, 3);
        AssertWindingMatchesNormals(b.Result);
    }

    [Fact]
    public void BuildingFacadeDoorsAndFloors()
    {
        var world = EditorWorld();
        var b = House(world);
        var ps = PhysicsScene.Of(world);
        bool Through(float x, float y) => !ps.LineTrace(new(x, y, -1), new(x, y, 0.5f), out _);
        // Edge 0 (z = 0) is 10 m: three bays, windows centred at 1.67, 5 and 8.33, sill 0.9, 1.6 high.
        Assert.True(Through(8.33f, 1.7f));
        Assert.False(Through(8.33f, 0.5f));                     // below the sill
        Assert.False(Through(5f, 1.7f));                        // the inside wall meets the outside wall here: no window
        Assert.True(Through(5f, 3.5f + 1.7f));                  // ...but the floor above has one
        Assert.True(Through(2.5f, 1f));                         // the door
        Assert.False(Through(1.67f, 1.7f));                     // the facade window there would overlap the door

        // Floors: ground floor at 0, first floor at 3.5, the roof at 7; a stairwell through the first floor.
        Assert.True(ps.LineTrace(new(3, 10, 3), new(3, -1, 3), out var hit));
        Assert.Equal(3f, hit.Distance, 3);
        Assert.True(ps.LineTrace(new(3, 5, 3), new(3, -1, 3), out hit));
        Assert.Equal(1.5f, hit.Distance, 3);
        Assert.True(ps.LineTrace(new(8, 5, 2), new(8, -1, 2), out hit));
        Assert.Equal(5f, hit.Distance, 3);                      // straight down the stairwell to the ground floor
    }

    [Fact]
    public void BentFootprintRoomsAllHaveFloors()
    {
        var world = EditorWorld();
        var b = world.SpawnActor<BuildingActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        b.Footprint = [new(0, 0), new(12, 0), new(12, 9, 1.5f), new(0, 9)];
        b.Storeys = 3;
        // Ends drawn onto the bent edge's centre line (it bows 1.5 m out at x = 6, 1.34 m at x = 4).
        b.Interior.Add(new InteriorWall { Start = new(6, 0), End = new(6, 10.5f) });
        b.Interior.Add(new InteriorWall { Storey = 1, Start = new(0, 4.5f), End = new(12, 4.5f) });
        b.Interior.Add(new InteriorWall { Storey = 1, Start = new(4, 4.5f), End = new(4, 10.34f) });
        b.InsideMaterial = "inside";
        world.FinishSpawning(b);
        // Inside walls start their texture at each floor (skirting boards painted into a texture land on it).
        float tile = BuilderMaterials.TileSize("inside");
        int checkedVerts = 0;
        foreach (var (key, inside) in b.Result.Sections)   // one piece per storey
        {
            if (BuildResult.MaterialOf(key) != "inside") continue;
            for (int i = 0; i < inside.Positions.Length; i++)
            {
                float y = inside.Positions[i].Y;
                if (y < b.StoreyHeight + 1e-3f || y > 2 * b.StoreyHeight - 1e-3f || MathF.Abs(inside.Normals[i].Y) > 0.1f) continue;
                Assert.Equal(y - b.StoreyHeight, inside.Uvs[i].Y * tile, 3);
                checkedVerts++;
            }
        }
        Assert.True(checkedVerts > 10);
        var ps = PhysicsScene.Of(world);
        foreach (var r in b.FoundRooms)
        {
            var c = r.Area.Outline.Aggregate(Vector2.Zero, (s, p) => s + p) / r.Area.Outline.Count;
            float floor = r.Storey * b.StoreyHeight;
            log.WriteLine($"{r.Name}: {r.Area.Outline.Count} points, area {r.Area.Area:F2}, centre {c}");
            Assert.True(r.Contains(c));
            Assert.True(ps.LineTrace(new(c.X, floor + 1, c.Y), new(c.X, floor - 0.1f, c.Y), out var hit), $"{r.Name} has no floor");
            Assert.Equal(1f, hit.Distance, 3);
        }
        Assert.Equal(2 + 3 + 1, b.FoundRooms.Count);
    }

    [Fact]
    public void StairsClimbOnARamp()
    {
        var world = EditorWorld();
        var s = world.SpawnActor<StairsActor>(Transform.Identity);
        Assert.Equal(17, s.StepCount);
        Assert.Equal(17 * 0.28f, s.Length, 3);
        AssertWindingMatchesNormals(s.Result);
        Assert.Equal(17 * 0.28f * 1.2f, Area(s.Result, Vector3.UnitY), 2);
        var ps = PhysicsScene.Of(world);
        // Half way up the ramp (between the first and last nose).
        float rise = 3f / 17, d = 8 * 0.28f;
        Assert.True(ps.LineTrace(new(0, 5, -d), new(0, -1, -d), out var hit));
        float expected = rise + (3 - rise) * d / (16 * 0.28f);
        Assert.Equal(5 - expected, hit.Distance, 2);
    }

    [Fact]
    public void BuildersSaveAsSettingsOnly()
    {
        var world = EditorWorld();
        var house = House(world);
        var wall = world.SpawnActor<WallActor>(new Transform(new Vector3(30, 0, 0)), new SpawnParameters { Deferred = true, Name = "Garden" });
        wall.Points = [new PathPoint(0, 0, 1.5f), new PathPoint(6, 0), new PathPoint(6, 6)];
        wall.Height = 1.2f;
        wall.Openings.Add(new WallOpening { Position = 7, Width = 1.2f, Height = 1, Shape = OpeningShape.Arch });
        world.FinishSpawning(wall);
        world.SpawnActor<StairsActor>(new Transform(new Vector3(-5, 0, 0)));

        string json = LevelSerializer.SaveToString(world.PersistentLevel);
        log.WriteLine(json);
        Assert.DoesNotContain("Geometry", json);                // the mesh is rebuilt, never saved
        Assert.DoesNotContain("Positions", json);

        var loaded = World.CreateFromLevel(json, WorldType.Editor, source: "build.ratlevel");
        var house2 = (BuildingActor)loaded.FindActorByName("House");
        Assert.Equal("Kitchen", house2.Rooms[0].Name);
        Assert.Equal(new Vector2(5, 8), house2.Interior[0].End);
        Assert.Equal(house.TriangleCount, house2.TriangleCount);
        Assert.Equal(house.FoundRooms.Count, house2.FoundRooms.Count);
        var wall2 = (WallActor)loaded.FindActorByName("Garden");
        Assert.Equal(1.5f, wall2.Points[0].Bend);
        Assert.Equal(OpeningShape.Arch, wall2.Openings[0].Shape);
        Assert.Equal(wall.TriangleCount, wall2.TriangleCount);
        Assert.Equal(17, loaded.GetActor<StairsActor>().StepCount);
        Assert.Equal(json, LevelSerializer.SaveToString(loaded.PersistentLevel));
    }

    [Fact]
    public void MissingMaterialsFallBackToGrey()
    {
        var info = BuilderMaterials.Info("materials/does_not_exist.ratmat");
        Assert.Equal("builder_default", info.Data.Name);
        Assert.True(BuilderMaterials.TileSize("") > 0);
    }
}
