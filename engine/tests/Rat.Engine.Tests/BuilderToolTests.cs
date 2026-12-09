using System.Numerics;
using System.Text;
using System.Text.Json;
using Rat.Building;
using Rat.Framework;
using Xunit;
using Xunit.Abstractions;
using static Rat.Engine.Tests.BuilderTests;

namespace Rat.Engine.Tests;

public class BuilderToolTests(ITestOutputHelper log)
{
    static T Spawn<T>(World world, Action<T> setup, Vector3 at = default) where T : BuilderActor
    {
        var a = world.SpawnActor<T>(new Transform(at), new SpawnParameters { Deferred = true });
        setup(a);
        world.FinishSpawning(a);
        return a;
    }

    static float Down(World world, float x, float z, float from = 50f)
    {
        Assert.True(PhysicsScene.Of(world).LineTrace(new(x, from, z), new(x, -50, z), out var hit), $"nothing below ({x}, {z})");
        return from - hit.Distance;
    }

    static bool Blocked(World world, Vector3 a, Vector3 b) => PhysicsScene.Of(world).LineTrace(a, b, out _);

    [Fact]
    public void BrushShapes()
    {
        var world = EditorWorld();
        var box = Spawn<BrushActor>(world, b => b.Size = new Vector3(2, 1, 4));
        Assert.Equal(12, box.TriangleCount);
        Assert.Equal(new Vector3(-1, 0, -2), box.Result.Bounds.Min);
        Assert.Equal(new Vector3(1, 1, 2), box.Result.Bounds.Max);

        var cyl = Spawn<BrushActor>(world, b => { b.Shape = BrushShape.Cylinder; b.Size = new Vector3(2, 3, 2); b.Sides = 32; });
        Assert.Equal(MathF.PI, Area(cyl.Result, Vector3.UnitY), 1);
        Assert.Equal(3f, cyl.Result.Bounds.Max.Y, 4);

        var wedge = Spawn<BrushActor>(world, b => { b.Shape = BrushShape.Wedge; b.Size = new Vector3(2, 3, 4); }, new Vector3(10, 0, 0));
        // The slope rises toward -Z: low at the front, the full height at the back.
        Assert.Equal(0.75f, Down(world, 10, 1), 2);
        Assert.Equal(2.25f, Down(world, 10, -1), 2);

        var ball = Spawn<BrushActor>(world, b => { b.Shape = BrushShape.Sphere; b.Size = new Vector3(2, 2, 2); }, new Vector3(-10, 0, 0));
        Assert.Equal(2f, Down(world, -10, 0), 2);
        foreach (var r in new[] { box, cyl, wedge, ball }) AssertWindingMatchesNormals(r.Result);
    }

    [Theory]
    [InlineData(RoofShape.Flat)]
    [InlineData(RoofShape.Shed)]
    [InlineData(RoofShape.Gable)]
    [InlineData(RoofShape.Hip)]
    public void RoofShapes(RoofShape shape)
    {
        var world = EditorWorld();
        var roof = Spawn<RoofActor>(world, r => { r.Shape = shape; r.Width = 8; r.Depth = 6; r.Overhang = 0.5f; r.Pitch = 45; }, new Vector3(0, 3, 0));
        AssertWindingMatchesNormals(roof.Result);
        // Pitch 45: a slope rises a metre per metre.
        switch (shape)
        {
            case RoofShape.Flat:
                Assert.Equal(3.15f, Down(world, 0, 0), 3);
                break;
            case RoofShape.Shed:
                Assert.Equal(3 + 3f, Down(world, 0, 0), 2);         // half way across the 6 m depth
                Assert.Equal(3 + 6.4f, Down(world, 0, -3.4f), 2);   // out over the high side
                break;
            case RoofShape.Gable:
                Assert.Equal(3 + 3f, Down(world, 0, 0), 2);         // the ridge
                Assert.Equal(3 + 3f, Down(world, 4.2f, 0), 2);      // the ridge runs out over the verge
                Assert.Equal(3 - 0.4f, Down(world, 0, 3.4f), 2);    // the eave overhangs and falls
                Assert.Equal(9 * 3.5f * MathF.Sqrt(2), Area(roof.Result, Vector3.Normalize(new Vector3(0, 1, 1))), 1);   // one slope
                break;
            case RoofShape.Hip:
                Assert.Equal(3 + 3f, Down(world, 0, 0), 2);
                Assert.Equal(3 + 1f, Down(world, 3, 0), 2);          // an end slope: 1 m in from the wall line
                break;
        }
        // Deeper than wide: a hip roof turns its ridge to run the long way.
        if (shape == RoofShape.Hip)
        {
            roof.Width = 6;
            roof.Depth = 8;
            roof.RerunConstruction();
            Assert.Equal(3 + 3f, Down(world, 0, 0.9f), 2);
            Assert.Equal(3 + 1f, Down(world, 0, 3), 2);
        }
    }

    [Fact]
    public void BuildingsTakeSlopedRoofsOnRectangles()
    {
        var world = EditorWorld();
        var b = Spawn<BuildingActor>(world, x => { x.Roof = RoofShape.Gable; x.RoofPitch = 45; x.RoofOverhang = 0; x.Storeys = 1; });
        // 10 × 8 footprint, 0.4 walls: the roof spans the outside faces, 8.4 deep, so the ridge is 4.2 up.
        Assert.Equal(3.5f + 4.2f, Down(world, 5, 4), 2);
        Assert.Equal(3.5f + 0.2f, Down(world, 5, 8.0f), 2);
        // No parapet under a sloped roof: the wall top is where the roof starts.
        Assert.True(b.Result.Bounds.Max.Y < 3.5f + 4.2f + 0.3f);
        AssertWindingMatchesNormals(b.Result);

        // Not a rectangle: the flat roof stays.
        b.Footprint = [new(0, 0), new(10, 0), new(10, 8, 1), new(0, 8)];
        b.RerunConstruction();
        Assert.Equal(3.5f, Down(world, 5, 4), 2);
    }

    [Theory]
    [InlineData(OpeningShape.Rectangle)]
    [InlineData(OpeningShape.Arch)]
    [InlineData(OpeningShape.Round)]
    public void TunnelsAreOpenThrough(OpeningShape shape)
    {
        var world = EditorWorld();
        var t = Spawn<TunnelActor>(world, x => { x.Shape = shape; x.Width = 3; x.Height = 4; x.Thickness = 0.5f; x.Floor = true; });
        AssertWindingMatchesNormals(t.Result);
        Assert.False(Blocked(world, new(0, 1.5f, 1), new(0, 1.5f, -7)));          // the way through
        Assert.Equal(4.5f, Down(world, 0, -3), 2);                                  // over the top of the shell
        Assert.True(PhysicsScene.Of(world).LineTrace(new(-5, 1.5f, -3), new(5, 1.5f, -3), out var hit));
        float side = shape == OpeningShape.Round ? 2f * MathF.Sqrt(1 - MathF.Pow((1.5f - 2f) / 2.5f, 2)) : 2f;
        Assert.Equal(5 - side, hit.Distance, 1);                                   // the outside of the shell's wall

        // Bent: still in one piece.
        t.Points = [new(0, 0, 0), new(0, -6, 2), new(6, -6)];
        t.RerunConstruction();
        AssertWindingMatchesNormals(t.Result);
    }

    [Fact]
    public void RailingPostsGapsAndCollision()
    {
        var world = EditorWorld();
        var r = Spawn<RailingActor>(world, x => { x.Points = [new(0, 0), new(4, 0)]; x.PostSpacing = 1.5f; });
        var path = PathMath.Flatten(r.Points, false);
        Assert.Equal([0f, 4 / 3f, 8 / 3f, 4f], r.PostPositions(path), new FloatEq());
        Assert.True(Blocked(world, new(0.7f, 0.5f, -1), new(0.7f, 0.5f, 1)));       // between posts: the sheet stops you

        r.Gaps.Add(new RailingGap { Position = 2, Width = 1 });
        r.RerunConstruction();
        Assert.Equal([0f, 1.5f, 2.5f, 4f], r.PostPositions(path), new FloatEq());
        Assert.False(Blocked(world, new(2f, 0.5f, -1), new(2f, 0.5f, 1)));          // through the gate
        Assert.True(Blocked(world, new(0.7f, 0.5f, -1), new(0.7f, 0.5f, 1)));
        AssertWindingMatchesNormals(r.Result);

        // A closed square: a post at every corner.
        r.Points = [new(0, 0), new(3, 0), new(3, 3), new(0, 3)];
        r.Closed = true;
        r.Gaps.Clear();
        r.Panel = true;
        r.RerunConstruction();
        var posts = r.PostPositions(PathMath.Flatten(r.Points, true));
        foreach (float corner in new[] { 0f, 3f, 6f, 9f }) Assert.Contains(posts, u => MathF.Abs(u - corner) < 1e-3f);
        Assert.True(Blocked(world, new(1.5f, 0.5f, 1.5f), new(1.5f, 0.5f, 5)));      // closed all round
    }

    sealed class FloatEq : IEqualityComparer<float>
    {
        public bool Equals(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        public int GetHashCode(float f) => 0;
    }

    [Fact]
    public void LaddersAskTheGameForAClimbVolume()
    {
        var calls = new List<(Transform t, Vector3 half)>();
        var saved = LadderActor.MakeClimbVolume;
        LadderActor.MakeClimbVolume = (owner, t, half) =>
        {
            calls.Add((t, half));
            owner.SpawnHelper<Actor>(t, "Climb");
        };
        try
        {
            var world = EditorWorld();
            var l = Spawn<LadderActor>(world, x => x.Height = 3, new Vector3(5, 1, 0));
            Assert.Equal(9, l.RungCount);
            Assert.False(Blocked(world, new(5, 2, -1), new(5, 2, 1)));                // not solid
            Assert.Single(calls);
            Assert.Equal(new Vector3(5, 2.5f, 0.15f), calls[0].t.Location);
            Assert.Equal(new Vector3(0.3f, 1.5f, 0.15f), calls[0].half);
            l.Height = 4;
            l.RerunConstruction();
            Assert.Single(world.GetActors<Actor>(), a => a.Name.StartsWith("Climb"));  // the old one went with the rebuild
            AssertWindingMatchesNormals(l.Result);
        }
        finally
        {
            LadderActor.MakeClimbVolume = saved;
        }
    }

    /// <summary>A 1 m long stone block along +X (0..1), 0.2 high and wide, as a .glb.</summary>
    static string StoneBlock()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rat_block_{Environment.ProcessId}.glb");
        if (File.Exists(path)) return path;
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        var uv = new List<Vector2>();
        var idx = new List<ushort>();
        var min = new Vector3(0, 0, -0.1f);
        var max = new Vector3(1, 0.2f, 0.1f);
        foreach (var n in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
        {
            var a = MathF.Abs(n.Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY;
            var b = Vector3.Cross(n, a);
            var c = (min + max) * 0.5f;
            var e = (max - min) * 0.5f;
            ushort first = (ushort)pos.Count;
            foreach (var (s, t) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
            {
                pos.Add(c + (n + a * s + b * t) * e);
                nrm.Add(n);
                uv.Add(new Vector2(s, t));
            }
            idx.AddRange([first, (ushort)(first + 1), (ushort)(first + 2), first, (ushort)(first + 2), (ushort)(first + 3)]);
        }
        var bin = new MemoryStream();
        void Floats(IEnumerable<float> fs) { foreach (float f in fs) bin.Write(BitConverter.GetBytes(f)); }
        Floats(pos.SelectMany(p => new[] { p.X, p.Y, p.Z }));
        Floats(nrm.SelectMany(p => new[] { p.X, p.Y, p.Z }));
        Floats(uv.SelectMany(p => new[] { p.X, p.Y }));
        foreach (ushort i in idx) bin.Write(BitConverter.GetBytes(i));
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        int vp = pos.Count * 12, vn = nrm.Count * 12, vt = uv.Count * 8;
        var json = new
        {
            asset = new { version = "2.0" },
            scene = 0,
            scenes = new[] { new { nodes = new[] { 0 } } },
            nodes = new[] { new { mesh = 0, name = "block" } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0, NORMAL = 1, TEXCOORD_0 = 2 }, indices = 3, material = 0 } } } },
            materials = new[] { new { name = "Stone" } },
            buffers = new[] { new { byteLength = (int)bin.Length } },
            bufferViews = new object[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = vp }, new { buffer = 0, byteOffset = vp, byteLength = vn },
                new { buffer = 0, byteOffset = vp + vn, byteLength = vt }, new { buffer = 0, byteOffset = vp + vn + vt, byteLength = idx.Count * 2 },
            },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = pos.Count, type = "VEC3", min = new[] { min.X, min.Y, min.Z }, max = new[] { max.X, max.Y, max.Z } },
                new { bufferView = 1, componentType = 5126, count = nrm.Count, type = "VEC3" },
                new { bufferView = 2, componentType = 5126, count = uv.Count, type = "VEC2" },
                new { bufferView = 3, componentType = 5123, count = idx.Count, type = "SCALAR" },
            },
        };
        var js = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(json));
        int jsLen = (js.Length + 3) / 4 * 4;
        using var f = new BinaryWriter(File.Create(path));
        f.Write(0x46546C67u);
        f.Write(2u);
        f.Write((uint)(12 + 8 + jsLen + 8 + bin.Length));
        f.Write((uint)jsLen);
        f.Write(0x4E4F534Au);
        f.Write(js);
        for (int i = js.Length; i < jsLen; i++) f.Write((byte)' ');
        f.Write((uint)bin.Length);
        f.Write(0x004E4942u);
        f.Write(bin.ToArray());
        return path;
    }

    [Fact]
    public void ModelsRepeatAlongAPath()
    {
        string block = StoneBlock();
        var world = EditorWorld();
        var a = Spawn<AlongPathActor>(world, x => { x.Model = block; x.Points = [new(0, 0), new(5, 0)]; });
        Assert.Single(a.Result.Sections);
        Assert.EndsWith("#Stone|model", a.Result.Sections.Keys.Single());
        Assert.Equal(5 * 12, a.TriangleCount);                                     // five blocks, end to end
        Assert.Equal(0f, a.Result.Bounds.Min.X, 3);
        Assert.Equal(5f, a.Result.Bounds.Max.X, 3);
        AssertWindingMatchesNormals(a.Result);
        // Kept upright and spaced out: lamp posts.
        a.Bend = false;
        a.Spacing = 2.5f;
        a.RerunConstruction();
        Assert.Equal(2 * 12, a.TriangleCount);
        // Bent round a curve: every block sits on the arc.
        a.Bend = true;
        a.Spacing = 0;
        a.Points = [new(0, 0, 2), new(4, 0)];
        a.RerunConstruction();
        foreach (var p in a.Result.Sections.Values.Single().Positions)
        {
            float r = Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(2, 0));
            Assert.InRange(r, 1.85f, 2.15f);
        }
        AssertWindingMatchesNormals(a.Result);
        log.WriteLine($"bent: {a.TriangleCount} triangles");
    }

    [Theory]
    [InlineData(StairShape.L, true)]
    [InlineData(StairShape.L, false)]
    [InlineData(StairShape.U, true)]
    [InlineData(StairShape.U, false)]
    [InlineData(StairShape.Spiral, true)]
    [InlineData(StairShape.Spiral, false)]
    public void StairShapesReachTheTop(StairShape shape, bool left)
    {
        var world = EditorWorld();
        var s = Spawn<StairsActor>(world, x => { x.Shape = shape; x.TurnLeft = left; x.Height = 3; });
        AssertWindingMatchesNormals(s.Result);
        int n = s.StepCount, n1 = n / 2;
        float rise = 3f / n, w = s.Width, l1 = n1 * s.Run, side = left ? -1 : 1;
        switch (shape)
        {
            case StairShape.L:
                Assert.Equal(n1 * rise, Down(world, 0, -l1 - w * 0.5f), 3);                       // the landing
                Assert.Equal(3f, Down(world, side * (w * 0.5f + (n - n1) * s.Run - 0.1f), -l1 - w * 0.5f), 2);   // the top
                break;
            case StairShape.U:
                Assert.Equal(n1 * rise, Down(world, side * (w + 0.1f) * 0.5f, -l1 - w * 0.5f), 3);
                Assert.Equal(3f, Down(world, side * (w + 0.1f), -l1 + (n - n1) * s.Run - 0.1f), 2);
                break;
            case StairShape.Spiral:
            {
                float mid = s.ColumnRadius + w * 0.5f, step = s.Run / mid * (left ? -1 : 1);
                float a = (n - 0.5f) * step;
                Assert.Equal(3f, Down(world, MathF.Cos(a) * mid, MathF.Sin(a) * mid), 2);       // the last step
                a = 0.5f * step;
                // On the ramp over the first step (traced from below the turn above it).
                Assert.InRange(Down(world, MathF.Cos(a) * mid, MathF.Sin(a) * mid, from: 1f), rise, 2 * rise);
                break;
            }
        }
    }

    [Fact]
    public void SlabKerbsAndStripes()
    {
        var world = EditorWorld();
        var s = Spawn<FloorSlabActor>(world, x => { x.Kerb = 0.2f; x.KerbWidth = 0.2f; x.EdgeStripe = 0.3f; x.StripeMaterial = "stripe"; });
        Assert.Equal(0.2f, Down(world, 0.1f, 2), 3);          // on the kerb
        Assert.Equal(0f, Down(world, 0.5f, 2), 2);            // on the slab (the stripe is a few mm up)
        // The stripe runs inside the kerb, all round: the band between 0.2 m and 0.5 m in from the edge.
        Assert.Equal(3.6f * 3.6f - 3f * 3f, SectionArea(s.Result, "stripe"), 2);
        AssertWindingMatchesNormals(s.Result);

        // Drawn the other way round: the kerb still goes inside.
        s.Outline = [new(0, 4), new(4, 4), new(4, 0), new(0, 0)];
        s.RerunConstruction();
        Assert.Equal(0.2f, Down(world, 0.1f, 2), 3);
        Assert.Equal(0.2f, Down(world, 3.9f, 2), 3);
    }

    static float SectionArea(BuildResult r, string key)
    {
        var s = r.Sections[key];
        float sum = 0;
        for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            sum += Vector3.Cross(s.Positions[s.Indices[i + 1]] - s.Positions[s.Indices[i]], s.Positions[s.Indices[i + 2]] - s.Positions[s.Indices[i]]).Length() * 0.5f;
        return sum;
    }

    [Fact]
    public void TerrainFromNoiseAndFiles()
    {
        var world = EditorWorld();
        var t = Spawn<TerrainActor>(world, x => { x.Size = new Vector2(40, 20); x.Resolution = 40; x.ChunkCells = 16; x.NoiseHeight = 4; });
        Assert.Equal(40, t.CellsX);
        Assert.Equal(20, t.CellsZ);
        Assert.Equal(3 * 2, t.Result.Sections.Count);         // pieces of 16 × 16 cells
        AssertWindingMatchesNormals(t.Result);
        var rng = new Random(3);
        for (int i = 0; i < 20; i++)
        {
            var p = new Vector2(rng.NextSingle() * 38 - 19, rng.NextSingle() * 18 - 9);
            Assert.Equal(t.HeightAt(p), Down(world, p.X, p.Y), 3);
        }

        // A height file: a slope rising 1 m per metre toward +X, on a 3 × 2 grid stretched over the terrain.
        string file = Path.Combine(Path.GetTempPath(), $"rat_slope_{Environment.ProcessId}.ratheight");
        TerrainHeights.Save(file, 3, 2, [0, 20, 40, 0, 20, 40]);
        t.NoiseHeight = 0;
        t.HeightFile = file;
        t.RerunConstruction();
        Assert.Equal(20f, Down(world, 0, 0), 2);
        Assert.Equal(10f, Down(world, -10, 5), 2);
        File.Delete(file);
    }

    [Fact]
    public void WaterIsASurfaceYouFallThrough()
    {
        var world = EditorWorld();
        var w = Spawn<WaterActor>(world, x => x.Material = "water", new Vector3(0, -1, 0));
        Assert.Equal(400f, Area(w.Result, Vector3.UnitY), 2);
        Assert.False(Blocked(world, new(0, 5, 0), new(0, -5, 0)));
    }

    [Fact]
    public void NewToolsSaveAndLoad()
    {
        var world = EditorWorld();
        Spawn<BrushActor>(world, x => { x.Shape = BrushShape.Wedge; x.Size = new Vector3(3, 1, 2); });
        Spawn<RoofActor>(world, x => x.Shape = RoofShape.Hip, new Vector3(20, 3, 0));
        Spawn<TunnelActor>(world, x => x.Points = [new(0, 0, 1), new(0, -8)], new Vector3(-20, 0, 0));
        Spawn<RailingActor>(world, x => x.Gaps.Add(new RailingGap { Position = 1.5f }), new Vector3(0, 0, 20));
        Spawn<LadderActor>(world, x => x.Height = 5, new Vector3(5, 0, 20));
        Spawn<StairsActor>(world, x => { x.Shape = StairShape.Spiral; x.TurnLeft = false; }, new Vector3(-10, 0, 20));
        Spawn<TerrainActor>(world, x => { x.NoiseHeight = 2; x.Seed = 7; }, new Vector3(0, -5, 0));
        Spawn<WaterActor>(world, x => x.Material = "water", new Vector3(0, -2, 0));
        Spawn<FloorSlabActor>(world, x => x.Kerb = 0.15f, new Vector3(40, 0, 0));

        string json = LevelSerializer.SaveToString(world.PersistentLevel);
        var loaded = World.CreateFromLevel(json, WorldType.Editor, source: "tools.ratlevel");
        var before = world.GetActors<BuilderActor>().OrderBy(a => a.Name).Select(a => (a.Name, a.TriangleCount)).ToList();
        var after = loaded.GetActors<BuilderActor>().OrderBy(a => a.Name).Select(a => (a.Name, a.TriangleCount)).ToList();
        Assert.Equal(before, after);
        Assert.Equal(json, LevelSerializer.SaveToString(loaded.PersistentLevel));
    }
}
