using System.Numerics;
using Rat.Core;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Building;

/// <summary>A wall inside a building, on one storey. Its ends snap to the outside walls and to other inside walls, and
/// the closed areas the walls make become the storey's rooms.</summary>
[RatStruct]
public partial class InteriorWall
{
    /// <summary>Storey it stands on (0 = ground).</summary>
    [Property(Min = 0)] public int Storey;
    [Property] public Vector2 Start;
    [Property] public Vector2 End = new(3, 0);
    [Property(Min = 0.02)] public float Thickness = 0.15f;
    /// <summary>How tall it is from the storey's floor (0: up to the ceiling). Low walls make counters, half walls,
    /// balustrades along a raised floor.</summary>
    [Property(Min = 0)] public float Height;
    /// <summary>Only a line between rooms, nothing built: the rooms either side join into one space but keep their own
    /// floor and ceiling heights (steps, bulkheads and drops show where they differ).</summary>
    [Property] public bool Open;
    /// <summary>Doors and windows; Position is along the wall from Start, Bottom from the storey's floor.</summary>
    [Property] public List<WallOpening> Openings = new();
}

/// <summary>Settings for one found room, matched to it by a point inside it.</summary>
[RatStruct]
public partial class RoomInfo
{
    [Property(Min = 0)] public int Storey;
    /// <summary>Any point inside the room (the editor puts the room's middle here).</summary>
    [Property] public Vector2 Seed;
    [Property] public string Name = "";
    /// <summary>Empty: the building's own.</summary>
    [Property] public string FloorMaterial = "";
    [Property] public string WallMaterial = "";
    [Property] public string CeilingMaterial = "";
    /// <summary>Lights on its ceiling: -1 as many as its size needs (the building's spacing), 0 none.</summary>
    [Property(Min = -1, Max = 16)] public int Lights = -1;
    /// <summary>On the top storey of its part of the building (under a flat roof): whether the roof covers it. Off,
    /// it's open to the sky (no ceiling, a hole in the roof over it).</summary>
    [Property] public bool Roof = true;
    /// <summary>Empty space inside its walls, as if outside: its walls stay, but nothing else is built for it: no lights,
    /// no floor on the ground storey, and on the top storey of its part (under a flat roof) no ceiling, the roof open
    /// over it. On an upper storey its floor stays (it's what's over the storey below).</summary>
    [Property] public bool Empty;
}

/// <summary>A line across a storey's floor (a cut) or a closed loop on it (an inset, a box): it divides the rooms it
/// lies in into zones, each with its own floor and ceiling heights, without making new rooms or building anything.
/// A cut only counts where it reaches from edge to edge of a zone.</summary>
[RatStruct]
public partial class ZoneBorder
{
    [Property(Min = 0)] public int Storey;
    [Property] public List<PathPoint> Points = [new(0, 0), new(2, 0)];
    /// <summary>A loop (an inset or a box) rather than a line across.</summary>
    [Property] public bool Closed;
}

/// <summary>Heights for one zone of a room's floor (the whole room when nothing divides it), matched to it by a point
/// inside it.</summary>
[RatStruct]
public partial class FloorZone
{
    [Property(Min = 0)] public int Storey;
    /// <summary>Any point inside the zone.</summary>
    [Property] public Vector2 Seed;
    /// <summary>The floor raised (+) or sunk (-) from the storey's floor, in metres, at <see cref="Seed"/>: split levels,
    /// a stage, a sunken lounge. Upper storeys can only sink into the floor's thickness.</summary>
    [Property(Min = -3, Max = 20)] public float FloorHeight;
    /// <summary>The floor tilted: how much it rises per metre along x and along z. A zone as a ramp.</summary>
    [Property] public Vector2 FloorSlope;
    /// <summary>A sloping floor built as steps (none higher than 19 cm) rather than a smooth slope.</summary>
    [Property] public bool Steps;
    /// <summary>Slopes from its outside edge (at its own height) to the edge of the zones inside it (at theirs): the
    /// sides of a sunken pit or a raised plinth round an inset.</summary>
    [Property] public bool Taper;
    /// <summary>The ceiling slopes the same way: from its outside edge (at its own height) to the ceilings of the zones
    /// inside it (a coffer, a vaulted well, a funnel up to a skylight).</summary>
    [Property] public bool TaperCeiling;
    /// <summary>The ceiling's height from the storey's floor (0: the storey's own). Lower it for a bulkhead, a low
    /// alcove or a soffit; it stays at least a metre over the floor.</summary>
    [Property(Min = 0)] public float CeilingHeight;
    /// <summary>How much the ceiling rises per metre across the plan (x, z), from its height at the seed: a ceiling
    /// following a sloping floor (a ramped corridor), a lean-to, a ceiling under stairs.</summary>
    [Property] public Vector2 CeilingSlope;
}

/// <summary>A ramp (or a flight of steps) on one storey, from <see cref="Start"/> up or down to <see cref="End"/>:
/// joins rooms whose floors are at different heights. Heights are from the storey's floor.</summary>
[RatStruct]
public partial class FloorRamp
{
    [Property(Min = 0)] public int Storey;
    [Property] public Vector2 Start;
    [Property] public Vector2 End = new(2, 0);
    [Property(Min = 0.3)] public float Width = 1.2f;
    [Property(Min = -10, Max = 10)] public float StartHeight;
    [Property(Min = -10, Max = 10)] public float EndHeight = 0.5f;
    /// <summary>Steps instead of a smooth slope.</summary>
    [Property] public bool Steps;
}

/// <summary>A hole through the floor of a storey (and the ceiling below it): stairwells, lift shafts, atriums.</summary>
[RatStruct]
public partial class FloorHole
{
    /// <summary>The storey whose floor is cut (1 = first floor up).</summary>
    [Property(Min = 0)] public int Storey = 1;
    [Property] public List<PathPoint> Points = [new(0, 0), new(1, 0), new(1, 3), new(0, 3)];
}

/// <summary>A part of a building with an outline of its own, standing from one storey up through some, beside or on
/// top of the footprint (a room on its own, a one-storey wing, a storey with a shape of its own). Parts on the same
/// storey that touch are one space: the editor joins them into one outline, the wall between an inside wall.</summary>
[RatStruct]
public partial class BuildingPart
{
    [Property] public List<PathPoint> Points = [new(0, 0), new(4, 0), new(4, 4), new(0, 4)];
    /// <summary>The storey it starts on (0: the ground floor).</summary>
    [Property(Min = 0)] public int Storey;
    [Property(Min = 1)] public int Storeys = 1;
    /// <summary>Doors and windows in its outside walls: Position along its outline, Bottom from the ground (like the
    /// footprint's).</summary>
    [Property] public List<WallOpening> Openings = new();
}

/// <summary>One part of a building's shape as built: an outline standing on storeys [<see cref="From"/>,
/// <see cref="To"/>) with its outside walls, floors and roof. The footprint is one (<see cref="Part"/> -1), each of
/// <see cref="BuildingActor.Parts"/> another.</summary>
public sealed class BuildingBlock
{
    /// <summary>-1: the footprint; otherwise its index in <see cref="BuildingActor.Parts"/>.</summary>
    public int Part;
    public int From, To;
    /// <summary>The outline's points and the outside openings, the lists themselves (the footprint's or the part's).</summary>
    public List<PathPoint> Points;
    public List<WallOpening> Openings;
    public FlatPath Path;
    public bool OutsideLeft;
    /// <summary>The outside walls' inside face (the area rooms fill) and outside face.</summary>
    public List<Vector2> Inner, Outer;
    /// <summary>Something stands on its roof (a part starting on the storey over it).</summary>
    public bool Covered;
    internal float Top;
    internal bool RoofRises, Sloped, OpenTop;
    /// <summary>Inside walls drawn along its outside walls: not built (they'd stand inside them); their doors and
    /// windows go in the outside wall.</summary>
    internal readonly List<InteriorWall> InOutsideWall = new();
    internal readonly List<FoundZone> RoofZones = new();
    public bool On(int storey) => storey >= From && storey < To;
    /// <summary>Whether a point is inside its outline (the outside walls' centre line).</summary>
    public bool Contains(Vector2 p) => PathMath.PointInPolygon(p, Path.Points);
}

/// <summary>A room found in a building, with its settings (if any) and the zones its floor is divided into.</summary>
public sealed class FoundRoom
{
    public int Storey;
    /// <summary>The part of the building it's in.</summary>
    public BuildingBlock Block;
    public FoundArea Area;
    public RoomInfo Info;
    public string Name => string.IsNullOrEmpty(Info?.Name) ? $"Room {Index + 1}" : Info.Name;
    public int Index;
    /// <summary>At least one: the whole room when no border divides it.</summary>
    public List<FoundZone> Zones = new();
    public bool Contains(Vector2 p) => Area.Contains(p);
}

/// <summary>A piece of a room's floor between its zone borders, with its heights (if any are set).</summary>
public sealed class FoundZone
{
    public FoundRoom Room;
    public FoundArea Area;
    public FloorZone Info;
    public int Index;
    public int Storey => Room.Storey;
    /// <summary>Whether it's the room's only zone (the whole room).</summary>
    public bool Whole => Room.Zones.Count == 1;
    /// <summary>A zone on a storey below whose room rises into this storey here (its ceiling above this storey's floor
    /// slab): this zone's heights come from it. Null for an ordinary zone.</summary>
    public FoundZone Below;
    /// <summary>With <see cref="Below"/>: that room rises right through this storey here, so there's no floor and its
    /// ceiling is this zone's; otherwise only its top does, and this zone's floor is the top of its ceiling.</summary>
    public bool Open;
    public bool Contains(Vector2 p) => Area.Contains(p);
}

/// <summary>
/// A whole building from a footprint: outside walls with storeys, a facade of windows, a flat roof with a parapet,
/// and inside walls per storey that make rooms on their own (each room gets a floor and ceiling, and can have its own
/// materials). Footprint edges can be bent; everything else follows.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Building")]
public partial class BuildingActor : BuilderActor
{
    [Property(Category = "Shape")] public List<PathPoint> Footprint = [new(0, 0), new(10, 0), new(10, 8), new(0, 8)];
    [Property(Category = "Shape", Min = 1, Max = 100)] public int Storeys = 1;
    [Property(Category = "Shape", Min = 1)] public float StoreyHeight = 3.5f;
    [Property(Category = "Shape", Min = 0.05)] public float WallThickness = 0.4f;
    [Property(Category = "Shape", Min = 0.02)] public float FloorThickness = 0.25f;
    /// <summary>Wall above the roof.</summary>
    [Property(Category = "Shape", Min = 0)] public float Parapet;
    /// <summary>Sloped roofs need a rectangular footprint (four straight edges at right angles); other footprints
    /// keep the flat roof and parapet. None: open to the sky (no roof, no parapet, no ceiling on the top storey).</summary>
    /// <summary>How many storeys the footprint rises (0: all of them). Storeys over it are empty but for
    /// <see cref="Parts"/> drawn on them.</summary>
    [Property(Category = "Shape", Min = 0)] public int FootprintStoreys;
    /// <summary>More of the building, each with its own outline and storeys (see <see cref="BuildingPart"/>).</summary>
    [Property(Category = "Shape")] public List<BuildingPart> Parts = new();
    [Property(Category = "Shape")] public RoofShape Roof = RoofShape.Flat;
    [Property(Category = "Shape", Min = 1, Max = 75)] public float RoofPitch = 30f;
    [Property(Category = "Shape", Min = 0)] public float RoofOverhang = 0.3f;

    /// <summary>A window in every bay of the outside walls (off: only the openings below).</summary>
    [Property(Category = "Facade")] public bool BayWindows;
    [Property(Category = "Facade")] public OpeningShape WindowShape = OpeningShape.Rectangle;
    /// <summary>0: no facade windows.</summary>
    [Property(Category = "Facade", Min = 0)] public float WindowWidth = 1.2f;
    [Property(Category = "Facade", Min = 0.1)] public float WindowHeight = 1.6f;
    [Property(Category = "Facade", Min = 0)] public float SillHeight = 0.9f;
    /// <summary>Each footprint edge is split into bays about this wide, one window in each.</summary>
    [Property(Category = "Facade", Min = 0.5)] public float BayWidth = 3f;
    [Property(Category = "Facade")] public bool GroundFloorWindows = true;
    /// <summary>Doors and extra windows in the outside wall: Position is along the footprint from its first point, Bottom
    /// from the ground. Facade windows that would overlap one are left out.</summary>
    [Property(Category = "Facade")] public List<WallOpening> Openings = new();

    [Property(Category = "Inside")] public List<InteriorWall> Interior = new();
    [Property(Category = "Inside")] public List<RoomInfo> Rooms = new();
    [Property(Category = "Inside")] public List<FloorHole> FloorHoles = new();
    [Property(Category = "Inside")] public List<FloorRamp> Ramps = new();
    /// <summary>Cuts and insets that divide rooms' floors into zones.</summary>
    [Property(Category = "Inside")] public List<ZoneBorder> Borders = new();
    /// <summary>Floor and ceiling heights per zone.</summary>
    [Property(Category = "Inside")] public List<FloorZone> Zones = new();

    [Property(Category = "Materials")] public string OutsideMaterial = "";
    [Property(Category = "Materials")] public string InsideMaterial = "";
    [Property(Category = "Materials")] public string FloorMaterial = "";
    [Property(Category = "Materials")] public string CeilingMaterial = "";
    [Property(Category = "Materials")] public string RoofMaterial = "";
    /// <summary>Wall tops and the insides of openings.</summary>
    [Property(Category = "Materials")] public string TrimMaterial = "";

    /// <summary>Every room gets lights on its ceiling (baked, shadowed by the walls, so they stay in their room).</summary>
    [Property(Category = "Lighting")] public bool RoomLights = true;
    [Property(Category = "Lighting")] public Vector3 RoomLightColor = new(1f, 0.9f, 0.76f);
    [Property(Category = "Lighting", Min = 0)] public float RoomLightIntensity = 1.5f;
    /// <summary>Roughly how far apart a room's lights are (a 4 m room gets one).</summary>
    [Property(Category = "Lighting", Min = 1)] public float RoomLightSpacing = 5f;

    int _cutaway = -1;

    /// <summary>Editor only, never saved: show the storeys up to this one and stop there (no ceiling over it, no
    /// storeys above, no roof; the outside walls capped at its ceiling), so its rooms can be seen from above. -1: the
    /// whole building. The building is always built whole (and baked whole); this only hides pieces of it.</summary>
    public int CutawayStorey
    {
        get => _cutaway;
        set
        {
            if (_cutaway == value) return;
            _cutaway = value;
            ShowPieces();
        }
    }

    // The mesh in pieces by height: piece t holds what's shown when cut away at storey t or above (piece k: storey k's
    // floors and walls; k + 1 also storey k's ceilings and the floor over them; StoreyCount: the roof), and CapPiece + k
    // the tops of the outside walls cut at storey k. Built faces go to AutoPiece and are sorted by height at the end.
    const int CapPiece = 1000, AutoPiece = 2000, CeilingPiece = 3000;

    public override bool PieceShown(int piece) =>
        _cutaway < 0 ? piece < CapPiece : piece >= CapPiece ? piece - CapPiece == _cutaway : piece <= _cutaway;

    /// <summary>Which storey's cut a point first shows in: above the top of storey k's walls it's hidden when cut at k.</summary>
    int PieceAt(float y) => Math.Clamp((int)MathF.Floor((y - 1e-3f + FloorThickness) / StoreyHeight), 0, StoreyCount);

    readonly List<FoundRoom> _rooms = new();
    /// <summary>Inside walls built up past their storey's ceiling beside a room rising into the storeys above: storey,
    /// centre line, half the thickness, its base and its top along it (heights in the building).</summary>
    sealed record TallWall(int Storey, Vector2 A, Vector2 B, float Half, float Base, Func<float, float> TopAt);
    readonly List<TallWall> _tallWalls = new();
    /// <summary>The flat roof's parts when rooms rise through it: split along their outlines, those over one
    /// (<see cref="FoundZone.Below"/>) stepped up to sit on its ceiling. Empty when nothing rises through.</summary>
    readonly List<FoundZone> _roofZones = new();
    /// <summary>The rooms the last build found, every storey.</summary>
    public IReadOnlyList<FoundRoom> FoundRooms => _rooms;

    readonly List<BuildingBlock> _blocks = new();
    /// <summary>The block being built (build-time helpers work on it).</summary>
    BuildingBlock _block;
    /// <summary>The parts of the building as the last build made them: the footprint first, then each part.</summary>
    public IReadOnlyList<BuildingBlock> Blocks => _blocks;
    public IEnumerable<BuildingBlock> BlocksOn(int storey) => _blocks.Where(b => b.On(storey));
    /// <summary>The block on a storey whose outline a point is inside (null: none).</summary>
    public BuildingBlock BlockAt(int storey, Vector2 p) => _blocks.FirstOrDefault(b => b.On(storey) && b.Contains(p));

    /// <summary>The footprint's outside walls' inside face (the area its rooms fill), from the last build.</summary>
    public IReadOnlyList<Vector2> InnerOutline { get; private set; } = [];

    /// <summary>How many storeys the building has: its <see cref="Storeys"/>, or more where a part goes higher.</summary>
    public int StoreyCount => Math.Max(1, Math.Max(Storeys, Parts.Count == 0 ? 0 : Parts.Max(p => p.Storey + Math.Max(1, p.Storeys))));
    /// <summary>The storey the footprint stops under.</summary>
    public int FootprintTop => FootprintStoreys > 0 ? Math.Min(FootprintStoreys, StoreyCount) : StoreyCount;

    /// <summary>The room at a point on a storey (null: none).</summary>
    public FoundRoom RoomAt(int storey, Vector2 p) => _rooms.FirstOrDefault(r => r.Storey == storey && r.Contains(p));

    /// <summary>The zone of a room's floor at a point on a storey (null: not in a room).</summary>
    public FoundZone ZoneAt(int storey, Vector2 p)
    {
        var room = RoomAt(storey, p);
        if (room == null) return null;
        return room.Zones.FirstOrDefault(z => z.Contains(p)) ?? (room.Zones.Count == 1 ? room.Zones[0] : null);
    }

    /// <summary>Which storey a height (in the actor's space) is on.</summary>
    public int StoreyAt(float y) => Math.Clamp((int)MathF.Floor(y / StoreyHeight), 0, StoreyCount - 1);

    sealed record PlacedWall(InteriorWall Wall, int Storey, Vector2 A, Vector2 B)
    {
        /// <summary>Doors and windows of walls drawn on top of this one (where they are), cut in it.</summary>
        public List<(Vector2 At, WallOpening O)> Borrowed { get; } = new();
    }

    protected override void AfterBuild(Transform transform)
    {
        if (!RoomLights || RoomLightIntensity <= 0f) return;
        var m = transform.ToMatrix();
        foreach (var room in _rooms)
        {
            if ((room.Block is { OpenTop: true } open && room.Storey == open.To - 1) || OpenToSky(room) || room.Info is { Empty: true }) continue;   // nothing to hang them from
            var spots = LightSpots(room);
            float reach = MathF.Max(4f, MathF.Sqrt(MathF.Abs(room.Area.Area) / MathF.Max(1, spots.Count)) * 1.6f + StoreyHeight);
            foreach (var p in spots)
            {
                // Under the ceiling of the zone it's over (its lowest, when it tapers).
                var zone = room.Zones.FirstOrDefault(z => z.Contains(p));
                if (zone is { Below: not null, Open: true }) continue;   // the room rising through lights it
                float ceiling = zone == null ? StoreyHeight - FloorThickness
                    : zone.Info is { TaperCeiling: true } ? CeilingRange(zone).Low : CeilingAt(zone, p);
                float y = room.Storey * StoreyHeight + ceiling - 0.25f;
                var light = SpawnGenerated<PointLight>(new Transform(Vector3.Transform(new Vector3(p.X, y, p.Y), m)), $"{Name} light");
                if (light == null) continue;
                light.Light.LightColor = RoomLightColor;
                light.Light.Intensity = RoomLightIntensity;
                light.Light.AttenuationRadius = reach * MathF.Max(0.01f, transform.Scale.X);
                light.Light.CastStaticShadows = true;
            }
        }
    }

    /// <summary>Where a room's ceiling lights go: a grid over it about <see cref="RoomLightSpacing"/> apart (or the
    /// count its settings ask for), each one inside it.</summary>
    List<Vector2> LightSpots(FoundRoom room)
    {
        int wanted = room.Info?.Lights ?? -1;
        var result = new List<Vector2>();
        if (wanted == 0 || room.Area.Outline.Count < 3) return result;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in room.Area.Outline)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        var size = max - min;
        int cols, rows;
        if (wanted < 0)
        {
            cols = Math.Max(1, (int)MathF.Round(size.X / RoomLightSpacing));
            rows = Math.Max(1, (int)MathF.Round(size.Y / RoomLightSpacing));
        }
        else
        {
            // That many in a grid shaped like the room.
            cols = Math.Max(1, (int)MathF.Round(MathF.Sqrt(wanted * size.X / MathF.Max(0.1f, size.Y))));
            rows = Math.Max(1, (int)MathF.Ceiling(wanted / (float)cols));
        }
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var p = min + new Vector2((c + 0.5f) / cols * size.X, (r + 0.5f) / rows * size.Y);
                if (room.Contains(p) && (wanted < 0 || result.Count < wanted)) result.Add(p);
            }
        if (result.Count == 0) result.Add(RoomMiddle(room.Area));
        return result;
    }

    /// <summary>A point well inside an area: its middle when that's inside, else the middle of its biggest
    /// triangle.</summary>
    public static Vector2 RoomMiddle(FoundArea area)
    {
        var mid = Centroid(area.Outline);
        if (area.Contains(mid)) return mid;
        var tris = Triangulator.Triangulate(area.Outline, area.Holes.Cast<IReadOnlyList<Vector2>>().ToList(), out var v);
        float best = -1;
        for (int i = 0; i + 2 < tris.Count; i += 3)
        {
            var a = v[tris[i]];
            var b = v[tris[i + 1]];
            var c = v[tris[i + 2]];
            float size = MathF.Abs(PathMath.Cross(b - a, c - a));
            if (size > best) (best, mid) = (size, (a + b + c) / 3f);
        }
        return mid;
    }

    protected override void Build(MeshBuilder mesh)
    {
        mesh.Piece = AutoPiece;
        BuildWhole(mesh);
        mesh.SplitPiece(AutoPiece, p => PieceAt(p.Y));
        for (int k = 0; k < StoreyCount; k++)
        {
            int storey = k;
            mesh.SplitPiece(CeilingPiece + k, p => Math.Max(storey + 1, PieceAt(p.Y + 2e-3f)));
        }
        mesh.Piece = 0;
    }

    int _storeysBuilt;

    public override void PostEditChange(RatProperty property)
    {
        // A storey added in the details starts empty (rooms are drawn on it): the footprint stays as high as it was.
        if (property?.Name == nameof(Storeys) && FootprintStoreys == 0 && _storeysBuilt > 0 && Storeys > _storeysBuilt)
            FootprintStoreys = _storeysBuilt;
        base.PostEditChange(property);
    }

    void BuildWhole(MeshBuilder mesh)
    {
        _storeysBuilt = StoreyCount;
        _rooms.Clear();
        _tallWalls.Clear();
        _roofZones.Clear();
        _blocks.Clear();
        InnerOutline = [];
        MakeBlocks();
        if (_blocks.Count == 0) return;
        if (_blocks[0].Part == -1) InnerOutline = _blocks[0].Inner;
        // Every block's rooms first (walls take materials from the rooms beside them), then each block built.
        var placed = new List<List<PlacedWall>>();
        foreach (var b in _blocks)
        {
            _block = b;
            var walls = PlaceInteriorWalls(b);
            placed.Add(walls);
            FindRooms(walls);
            _roofZones.AddRange(b.RoofZones);
        }
        for (int i = 0; i < _blocks.Count; i++)
        {
            _block = _blocks[i];
            BuildBlock(mesh, placed[i]);
        }
        _block = null;
    }

    /// <summary>The footprint (up to <see cref="FootprintTop"/>) and each part as blocks: their outlines, wall faces,
    /// what stands on them, and so what roof each gets.</summary>
    void MakeBlocks()
    {
        float half = WallThickness * 0.5f;
        void Add(int part, List<PathPoint> points, List<WallOpening> openings, int from, int to)
        {
            var path = PathMath.Flatten(points, true);
            if (path.Count < 3 || to <= from) return;
            // Which side is outside depends on which way the outline was drawn.
            bool outsideLeft = PathMath.SignedArea(path.Points) > 0;
            _blocks.Add(new BuildingBlock
            {
                Part = part, Points = points, Openings = openings, From = from, To = to, Path = path, OutsideLeft = outsideLeft,
                Inner = PathMath.Offset(path.Points, true, outsideLeft ? -half : half),
                Outer = PathMath.Offset(path.Points, true, outsideLeft ? half : -half),
            });
        }
        Add(-1, Footprint, Openings, 0, FootprintTop);
        for (int i = 0; i < Parts.Count; i++)
            Add(i, Parts[i].Points, Parts[i].Openings, Math.Max(0, Parts[i].Storey), Math.Max(0, Parts[i].Storey) + Math.Max(1, Parts[i].Storeys));
        bool warned = false;
        foreach (var b in _blocks)
        {
            b.Covered = _blocks.Any(o => o.From == b.To && Overlap(o.Path.Points, b.Path.Points));
            b.OpenTop = Roof == RoofShape.None && !b.Covered;
            if (Roof is not (RoofShape.Flat or RoofShape.None) && !b.Covered)
            {
                b.Sloped = IsRectangle(b.Points, out _);
                if (!b.Sloped && !warned) Log.Warn($"{this}: a {Roof} roof needs a rectangular outline; using a flat roof");
                warned |= !b.Sloped;
            }
            b.RoofRises = !b.OpenTop && !b.Sloped && !b.Covered;
            b.Top = b.To * StoreyHeight + (b.Sloped || b.OpenTop ? 0f : Parapet);
        }
    }

    /// <summary>Full-height gaps in a block's outside wall where a block built before it (on a storey both stand on)
    /// has its outside wall along the same line: that one wall stands between their rooms. In metres along its path,
    /// heights from its base.</summary>
    List<WallCut> SharedWithEarlier(BuildingBlock block)
    {
        var cuts = new List<WallCut>();
        float h = StoreyHeight, ground = block.From * h;
        var path = block.Path;
        foreach (var o in _blocks)
        {
            if (o == block) break;
            int lo = Math.Max(o.From, block.From), hi = Math.Min(o.To, block.To);
            if (hi <= lo) continue;
            float bottom = lo * h - ground, top = (hi == block.To ? block.Top : hi * h) - ground;
            for (int s = 0; s < path.Segments; s++)
            {
                Vector2 p = path.SegmentStart(s), q = path.SegmentEnd(s);
                float len = Vector2.Distance(p, q);
                if (len < 1e-3f) continue;
                var d = (q - p) / len;
                var other = o.Path.Points;
                for (int j = 0; j < other.Count; j++)
                {
                    Vector2 c = other[j], e = other[(j + 1) % other.Count];
                    if (MathF.Abs(PathMath.Cross(d, c - p)) > 2e-3f || MathF.Abs(PathMath.Cross(d, e - p)) > 2e-3f) continue;
                    float t0 = Vector2.Dot(c - p, d), t1 = Vector2.Dot(e - p, d);
                    float a = MathF.Max(MathF.Min(t0, t1), 0f), b = MathF.Min(MathF.Max(t0, t1), len);
                    if (b - a < 0.05f) continue;
                    // On through a corner where the other wall carries on past it, so no sliver of this one is left
                    // standing inside that one.
                    float u0 = path.SegmentU0(s);
                    float pad = WallThickness * 0.5f;
                    bool padStart = a < 1e-3f && MathF.Min(t0, t1) < -pad + 1e-3f, padEnd = b > len - 1e-3f && MathF.Max(t0, t1) > len + pad - 1e-3f;
                    cuts.Add(new WallCut(u0 + a - (padStart ? pad : 0), u0 + b + (padEnd ? pad : 0), bottom, top - bottom, OpeningShape.Rectangle));
                }
            }
        }
        return cuts;
    }

    /// <summary>Whether a room is open to the sky: its roof turned off (<see cref="RoomInfo.Roof"/>) or the room empty
    /// (<see cref="RoomInfo.Empty"/>), on the top storey of its block, under a flat roof with nothing standing on it there.</summary>
    bool OpenToSky(FoundRoom r) =>
        r.Info is { Roof: false } or { Empty: true } && r.Block is { } b && r.Storey == b.To - 1 && !b.Sloped && !b.OpenTop && b.RoofZones.Count == 0
        && !_blocks.Any(o => o.From == b.To && PathMath.PointInPolygon(RoomMiddle(r.Area), o.Outer));

    /// <summary>Whether two outlines share any area (one's corner inside the other, or their edges crossing).</summary>
    static bool Overlap(IReadOnlyList<Vector2> a, IReadOnlyList<Vector2> b)
    {
        if (a.Count < 3 || b.Count < 3) return false;
        if (PathMath.PointInPolygon(Centroid(a), b) || PathMath.PointInPolygon(Centroid(b), a)) return true;
        foreach (var p in a)
            if (PathMath.PointInPolygon(p, b) && DistanceToLoop(p, b) > 1e-3f) return true;
        foreach (var p in b)
            if (PathMath.PointInPolygon(p, a) && DistanceToLoop(p, a) > 1e-3f) return true;
        return false;
    }

    /// <summary>One block: its outside walls, inside walls, floors and ceilings, and its roof.</summary>
    void BuildBlock(MeshBuilder mesh, List<PlacedWall> walls)
    {
        var block = _block;
        var path = block.Path;
        bool outsideLeft = block.OutsideLeft;
        float half = WallThickness * 0.5f;
        var inner = block.Inner;
        int from = block.From, storeys = block.To;
        float h = StoreyHeight;
        float roof = block.To * h, ground = from * h;
        bool sloped = block.Sloped, open = block.OpenTop;
        (Vector2 centre, Vector2 axis, float width, float depth) rect = default;
        if (sloped) IsRectangle(block.Points, out rect);
        float top = block.Top;

        string RoomWall(Vector2 p, float y)
        {
            // Up where a room rises from below, its walls are still that room's.
            int at = StoreyAt(y);
            var room = ZoneAt(at, p) is { Below: { } below } ? below.Room : RoomAt(at, p);
            return string.IsNullOrEmpty(room?.Info?.WallMaterial) ? null : room.Info.WallMaterial;
        }

        // Outside wall: storeys and parapet in one run, split at each floor so rooms can have their own wall material.
        var outside = new WallSpec
        {
            Path = path, Height = top - ground, Thickness = WallThickness, Caps = false, Base = ground,
            LeftMaterial = outsideLeft ? OutsideMaterial : InsideMaterial,
            RightMaterial = outsideLeft ? InsideMaterial : OutsideMaterial,
            TopMaterial = TrimMaterial,
            // Its outer face is a room's wall where another block's room is on the other side (blocks meeting).
            FaceMaterial = (p, y, left) => left == outsideLeft
                ? NextDoor(p, y) is { } other ? (string.IsNullOrEmpty(other.Info?.WallMaterial) ? InsideMaterial : other.Info.WallMaterial) : null
                : y > roof && !(RaisedRoofNear(p, 0.05f) > y) ? OutsideMaterial : RoomWall(p, y),
            // Outside, the texture runs on unbroken; inside, it starts again at each floor (the parapet's inner face
            // carries on from the outside).
            TextureFloor = (y, left) => left == outsideLeft || y > roof ? 0f : StoreyAt(y) * h,
        };
        FoundRoom NextDoor(Vector2 p, float y) => _rooms.FirstOrDefault(r => r.Block != block && r.Storey == StoreyAt(y) && r.Contains(p));
        for (int k = from + 1; k <= storeys; k++)
        {
            if (k * h < top) outside.YBreaks.Add(k * h);
            if (k * h - FloorThickness < top) outside.YBreaks.Add(k * h - FloorThickness);   // where a cutaway stops it
        }
        var junctions = new List<(int storey, float u, float thickness)>();
        foreach (var w in walls.Where(w => !w.Wall.Open))
            foreach (var end in new[] { w.A, w.B })
                if (DistanceToLoop(end, inner) < 1e-3f)
                {
                    float u = PathMath.ProjectU(path, end, out _);
                    outside.UBreaks.Add(u);
                    junctions.Add((w.Storey, u, w.Wall.Thickness));
                }
        if (block.RoofZones.Any(z => z.Below != null))
        {
            // Up round a room rising through the roof (and the wall closing off its step), to its raised top.
            float reach = WallThickness + 0.05f;
            var tops = Profile(u =>
            {
                var c = PathMath.Sample(path, u, out var d);
                var inward = outsideLeft ? -PathMath.Left(d) : PathMath.Left(d);
                return MathF.Max(top, RaisedRoofNear(c + inward * (half + 0.02f), reach)) - ground;
            }, path.Length);
            outside.TopAt = u => TopAlong(tops, u);
            outside.Height = tops.Max(t => t.Top);
            outside.UBreaks.AddRange(tops.Select(t => t.U));
        }
        else if (block.Covered && top > roof + 1e-3f)
        {
            // No parapet under the walls of a block standing on this one (they carry straight on up).
            var above = _blocks.Where(o => o.From == block.To).ToList();
            var tops = Profile(u =>
            {
                var c = PathMath.Sample(path, u, out _);
                return (above.Any(o => DistanceToLoop(c, o.Path.Points) < 1e-3f) ? roof : top) - ground;
            }, path.Length);
            outside.TopAt = u => TopAlong(tops, u);
            outside.UBreaks.AddRange(tops.Select(t => t.U));
        }
        foreach (var o in block.Openings)
            if (o.Bottom >= ground - 0.01f && o.Bottom < roof - 0.01f) outside.Cuts.AddRange(WallCut.From(o, -ground));
        // Doors and windows of inside walls drawn along this wall go in it.
        foreach (var w in block.InOutsideWall)
        {
            var dir = Vector2.Normalize(w.End - w.Start);
            foreach (var o in w.Openings)
                for (int i = 0; i < Math.Max(1, o.Count); i++)
                {
                    float u = PathMath.ProjectU(path, w.Start + dir * (o.Position + i * o.Spacing), out _);
                    outside.Cuts.Add(new WallCut(u - o.Width * 0.5f, u + o.Width * 0.5f, w.Storey * h + o.Bottom - ground, o.Height, o.Shape));
                }
        }
        // Where a block built before this one has its outside wall on the same line, that wall is the one wall
        // between them: this one leaves a gap there, as high as they stand together.
        var sharedCuts = SharedWithEarlier(block);
        var bays = BayWindowCuts(block, outside.Cuts.Concat(sharedCuts).ToList(), junctions).ToList();
        outside.Cuts.AddRange(sharedCuts);
        outside.Cuts.AddRange(bays);
        WallGeometry.Build(mesh, outside);
        // The outside walls' tops where a cutaway stops them, shown only then.
        var outer = PathMath.Offset(path.Points, true, outsideLeft ? half : -half);
        for (int k = from; k < storeys; k++)
        {
            mesh.Piece = CapPiece + k;
            mesh.HorizontalPolygon(TrimMaterial, outer, [inner], (k + 1) * h - FloorThickness, true);
        }
        mesh.Piece = AutoPiece;

        // Inside walls, each from its storey's floor up to the ceiling (open ones only divide rooms). One up to the
        // ceiling beside a room that rises into the storeys above goes up with that room's ceiling. Where two meet
        // at a corner one carries on through it (see CornerJoins).
        var joins = CornerJoins(walls);
        foreach (var w in walls)
        {
            if (w.Wall.Open) continue;
            int k = w.Storey;
            var rising = w.Wall.Height > 0.01f ? null : RisingWallTop(w, walls);
            var (es, ee) = joins.GetValueOrDefault(w);
            var along = Vector2.Normalize(w.B - w.A);
            Vector2 a = w.A - along * es, bEnd = w.B + along * ee;
            var spec = new WallSpec
            {
                Path = PathMath.Flatten([new PathPoint(a.X, a.Y), new PathPoint(bEnd.X, bEnd.Y)], false),
                Height = WallHeight(w.Wall), Thickness = w.Wall.Thickness, Base = k * h,
                LeftMaterial = InsideMaterial, RightMaterial = InsideMaterial, TopMaterial = TrimMaterial,
                FaceMaterial = (p, y, _) => RoomWall(p, y),
                TextureFloor = (_, _) => k * h,
            };
            float length = Vector2.Distance(w.A, w.B);
            foreach (var other in walls)
                if (other != w && other.Storey == k && !other.Wall.Open)
                    foreach (var end in new[] { other.A, other.B })
                    {
                        var c = PathMath.ClosestOnSegment(end, w.A, w.B, out float t);
                        if (Vector2.Distance(c, end) < 1e-3f) spec.UBreaks.Add(es + t * length);
                    }
            // Openings and heights along it are measured from where it was drawn to start.
            foreach (var o in w.Wall.Openings) spec.Cuts.AddRange(WallCut.From(o).Select(c => c with { U0 = c.U0 + es, U1 = c.U1 + es }));
            if (w.Borrowed.Count > 0)
            {
                var drawn = Vector2.Normalize(w.Wall.End - w.Wall.Start);
                foreach (var (at, o) in w.Borrowed)
                {
                    float u = Vector2.Dot(at - w.Wall.Start, drawn) + es;
                    spec.Cuts.Add(new WallCut(u - o.Width * 0.5f, u + o.Width * 0.5f, o.Bottom, o.Height, o.Shape));
                }
            }
            if (rising != null) TallWallParts(mesh, w, spec, rising, es);
            WallGeometry.Build(mesh, spec);
        }

        // Floors and ceilings per zone of each room; floor holes cut both the floor and the ceiling below it.
        var holes = FloorHoles.Select(f => (f.Storey, Loop: PathMath.Flatten(f.Points, true).Points)).Where(f => f.Loop.Count >= 3).ToList();
        List<IReadOnlyList<Vector2>> HolesIn(FoundArea area, int storey) =>
            area.Holes.Cast<IReadOnlyList<Vector2>>()
                .Concat(holes.Where(f => f.Storey == storey && PathMath.PointInPolygon(Centroid(f.Loop), area.Outline)).Select(f => (IReadOnlyList<Vector2>)f.Loop))
                .ToList();
        static string Pick(string own, string fallback) => string.IsNullOrEmpty(own) ? fallback : own;
        var corners = new Dictionary<int, List<Vector2>>();
        foreach (var r in _rooms)
        {
            if (r.Block != block) continue;
            int k = r.Storey;
            if (!corners.TryGetValue(k, out var storeyCorners))
                corners[k] = storeyCorners = _rooms.Where(o => o.Storey == k).SelectMany(o => o.Zones)
                    .SelectMany(z => z.Area.Outline.Concat(z.Area.Holes.SelectMany(hh => hh))).ToList();
            float floor = k * h;
            string floorMaterial = Pick(r.Info?.FloorMaterial, FloorMaterial);
            string ceilingMaterial = Pick(r.Info?.CeilingMaterial, CeilingMaterial);
            string bulkhead = Pick(r.Info?.WallMaterial, InsideMaterial);
            bool ceilings = !(open && k == storeys - 1) && !OpenToSky(r);
            bool floorless = r.Info is { Empty: true } && k == 0;   // empty, on the ground: as outside
            foreach (var z in r.Zones)
            {
                mesh.Piece = k;
                var floorHoles = HolesIn(z.Area, k);
                if (!floorless)
                {
                    if (z is { Below: not null, Open: true }) { }   // the room from below rises through: no floor
                    else if (BuildTaper(mesh, floorMaterial, z, floorHoles, p => floor + EdgeFloorAt(z, p), true)) { }
                    else if (StepsOf(z) is { } st) BuildSteps(mesh, floorMaterial, z, floorHoles, floor, st);
                    else if (z.Below != null) OverRising(mesh, floorMaterial, z, floorHoles, p => floor + FloorHeightAt(z, p), true);
                    else mesh.HorizontalPolygon(floorMaterial, z.Area.Outline, floorHoles, p => floor + FloorHeightAt(z, p), true);
                    // The step up or down at its edges: seen from the zone next door, through doorways, round floor holes.
                    EdgeFaces(mesh, TrimMaterial, z, [z.Area.Outline, .. floorHoles], floor, ceiling: false, storeyCorners);
                }
                if (!ceilings) continue;
                mesh.Piece = CeilingPiece + k;   // gone when cut away at this storey (or the one it rises into)
                var ceilingHoles = HolesIn(z.Area, k + 1);
                if (z is { Below: not null, Open: true }) { }   // the rising room's ceiling is built by it
                else if (!BuildTaper(mesh, ceilingMaterial, z, ceilingHoles, p => floor + EdgeCeilingAt(z, p), false))
                    mesh.HorizontalPolygon(ceilingMaterial, z.Area.Outline, ceilingHoles, p => floor + CeilingAt(z, p), false);
                // A lowered ceiling's drop at its edge, seen from the taller zone next door and up its holes.
                EdgeFaces(mesh, bulkhead, z, [z.Area.Outline, .. ceilingHoles], floor, ceiling: true, storeyCorners);
            }
        }
        foreach (var ramp in Ramps)
            if (block.On(ramp.Storey) && BlockAt(ramp.Storey, (ramp.Start + ramp.End) * 0.5f) == block)
            {
                mesh.Piece = ramp.Storey;
                BuildRamp(mesh, ramp, ramp.Storey * h);
            }
        mesh.Piece = AutoPiece;
        foreach (var (storey, loop) in holes)
            if (storey >= Math.Max(1, from) && storey < storeys && PathMath.PointInPolygon(Centroid(loop), inner))
                FloorSlabActor.SlabSides(mesh, TrimMaterial, inner, [loop], storey * h - FloorThickness, storey * h, outerRing: false);
        if (open) return;

        // The top: a flat roof (stepped up over rooms rising through it, round blocks standing on it), or the loft
        // floor under a sloped one.
        var roofHoleLoops = holes.Where(f => f.Storey == storeys && PathMath.PointInPolygon(Centroid(f.Loop), inner)).Select(f => (IReadOnlyList<Vector2>)f.Loop).ToList();
        var sky = _rooms.Where(r => r.Block == block && OpenToSky(r)).ToList();
        if (block.Covered || (sky.Count > 0 && block.RoofZones.Count == 0))
        {
            // What's left of it round the walls of the blocks standing on it, and round the rooms open to the sky.
            var above = _blocks.Where(o => o.From == block.To && Overlap(o.Path.Points, block.Path.Points)).ToList();
            var lines = new List<(Vector2, Vector2)>();
            AddLoop(lines, inner);
            foreach (var o in above) AddLoop(lines, o.Outer);
            foreach (var r in sky)
                foreach (var loop in new[] { r.Area.Outline }.Concat(r.Area.Holes)) AddLoop(lines, loop);
            foreach (var a in RoomFinder.Find(lines))
            {
                var mid = RoomMiddle(a);
                if (!PathMath.PointInPolygon(mid, inner) || above.Any(o => PathMath.PointInPolygon(mid, o.Outer)) || sky.Any(r => r.Contains(mid))) continue;
                mesh.HorizontalPolygon(RoofMaterial, a.Outline,
                    a.Holes.Cast<IReadOnlyList<Vector2>>().Concat(roofHoleLoops.Where(l => a.Contains(Centroid(l)))).ToList(), roof, true);
            }
            // The roof's edge round an open room, down to the top of its walls (not against the outside walls).
            foreach (var r in sky)
                foreach (var loop in new[] { r.Area.Outline }.Concat(r.Area.Holes))
                    for (int i = 0; i < loop.Count; i++)
                    {
                        Vector2 p = loop[i], q = loop[(i + 1) % loop.Count];
                        var mid = (p + q) * 0.5f;
                        if (Vector2.DistanceSquared(p, q) < 1e-8f || DistanceToLoop(mid, inner) < 2e-3f) continue;
                        var side = PathMath.Left(PathMath.Dir(p, q));
                        var into = r.Contains(mid + side * 0.01f) ? side : -side;
                        mesh.Quad(TrimMaterial, PathMath.To3(p, roof - FloorThickness), PathMath.To3(q, roof - FloorThickness), PathMath.To3(q, roof), PathMath.To3(p, roof),
                            new Vector3(into.X, 0, into.Y));
                    }
        }
        else if (block.RoofZones.Count == 0)
            mesh.HorizontalPolygon(sloped ? CeilingMaterial : RoofMaterial, inner, roofHoleLoops, roof, true);
        else
        {
            foreach (var z in block.RoofZones)
            {
                var roofHoles = HolesIn(z.Area, storeys);
                if (z.Below == null) mesh.HorizontalPolygon(RoofMaterial, z.Area.Outline, roofHoles, roof, true);
                else OverRising(mesh, RoofMaterial, z, roofHoles, p => roof + FloorHeightAt(z, p), true);
            }
            RaisedRoofSides(mesh, roof);
        }
        if (sloped)
        {
            // Over the outside faces of the walls, turned to the footprint's first edge.
            var saved = mesh.Local;
            float angle = MathF.Atan2(-rect.axis.Y, rect.axis.X);
            mesh.Local = Matrix4x4.CreateRotationY(angle) * Matrix4x4.CreateTranslation(rect.centre.X, roof, rect.centre.Y) * saved;
            RoofGeometry.Build(mesh, Roof, rect.width + WallThickness, rect.depth + WallThickness, RoofPitch, RoofOverhang, 0.15f,
                new RoofMaterials(RoofMaterial, TrimMaterial, TrimMaterial, OutsideMaterial));
            mesh.Local = saved;
        }
    }

    /// <summary>How far a zone's floor is raised (+) or sunk (-) at its seed, kept below its ceiling and, above the
    /// ground, out of the room underneath.</summary>
    public float FloorLift(FoundZone zone) =>
        zone.Below != null ? FloorHeightAt(zone, RoomMiddle(zone.Area)) : ClampFloorHeight(zone, zone.Info?.FloorHeight ?? 0f);

    /// <summary>A zone's floor height at a point (from the storey's floor), its slope included (as a smooth slope even
    /// when it's built as steps).</summary>
    public float FloorHeightAt(FoundZone zone, Vector2 p)
    {
        // Over a room rising from below: no floor (the bottom of the slab), or the top of that room's ceiling.
        if (zone.Below is { } below)
            return zone.Open ? -FloorThickness : CeilingSurfaceAt(below, p) - (zone.Storey - below.Storey) * StoreyHeight + FloorThickness;
        var info = zone.Info;
        if (info == null) return 0f;
        return ClampFloorHeight(zone, info.FloorHeight + Vector2.Dot(info.FloorSlope, p - info.Seed));
    }

    /// <summary>The height of what's actually built at a point of a zone: the tread there, for steps.</summary>
    public float FloorSurfaceAt(FoundZone zone, Vector2 p) => StepsOf(zone) is { } st ? st.TreadAt(FloorHeightAt(zone, p)) : FloorHeightAt(zone, p);

    /// <summary>The lowest and highest a zone's floor gets (from the storey's floor).</summary>
    public (float Low, float High) FloorRange(FoundZone zone)
    {
        if ((zone.Info == null && zone.Below == null) || zone.Area.Outline.Count == 0) return (0f, 0f);
        float lo = float.MaxValue, hi = float.MinValue;
        bool taper = zone.Below == null && zone.Info.Taper;
        var points = taper ? zone.Area.Outline.Concat(zone.Area.Holes.SelectMany(hh => hh)) : zone.Area.Outline;
        foreach (var p in points)
        {
            float y = taper ? EdgeFloorAt(zone, p) : FloorHeightAt(zone, p);
            lo = MathF.Min(lo, y);
            hi = MathF.Max(hi, y);
        }
        return (lo, hi);
    }

    /// <summary>A zone's floor height at a point on its edge: its own floor, except that a tapering zone meets the
    /// floor of the zone inside it along that zone's edge.</summary>
    public float EdgeFloorAt(FoundZone zone, Vector2 p)
    {
        if (zone.Below == null && zone.Info is { Taper: true })
            foreach (var hole in zone.Area.Holes)
                if (DistanceToLoop(p, hole) < 2e-3f && InnerZone(zone, hole) is { } inner)
                    return FloorSurfaceAt(inner, p);
        return FloorSurfaceAt(zone, p);
    }

    /// <summary>The zone filling one of a zone's holes (an inset inside it), if a zone does.</summary>
    static FoundZone InnerZone(FoundZone zone, IReadOnlyList<Vector2> hole)
    {
        float area = MathF.Abs(PathMath.SignedArea(hole));
        return zone.Room.Zones.FirstOrDefault(o => o != zone
            && MathF.Abs(MathF.Abs(PathMath.SignedArea(o.Area.Outline)) - area) < area * 0.01f + 1e-3f
            && PathMath.PointInPolygon(RoomMiddle(o.Area), hole));
    }

    /// <summary>A tapering zone's floor (<paramref name="up"/>) or ceiling: like Blender's inset, each corner joined
    /// to the matching corner of the zone inside, so each side is one flat sloping face (or, for other shapes,
    /// triangles over its edge heights <paramref name="Y"/>). False when it doesn't taper (or has nothing inside it to
    /// taper to).</summary>
    bool BuildTaper(MeshBuilder mesh, string material, FoundZone z, List<IReadOnlyList<Vector2>> holes, Func<Vector2, float> Y, bool up)
    {
        bool taper = up ? z.Info is { Taper: true } : z.Info is { TaperCeiling: true };
        if (!taper || !z.Area.Holes.Any(hh => InnerZone(z, hh) != null)) return false;
        var o = z.Area.Outline;
        if (z.Area.Holes.Count == 1 && holes.Count == 1 && MatchCorners(o, z.Area.Holes[0]) is { } map)
            TaperFaces(mesh, material, o, z.Area.Holes[0], map, Y, up);
        else mesh.HorizontalPolygon(material, o, holes, Y, up);
        return true;
    }

    /// <summary>A taper's faces: each side of the outline joined to the matching side of the loop inside it, a quad over
    /// the heights <paramref name="Y"/> at its corners (split a-b-c, a-c-d: see <see cref="TaperAt"/>).</summary>
    static void TaperFaces(MeshBuilder mesh, string material, IReadOnlyList<Vector2> o, IReadOnlyList<Vector2> inner, int[] map, Func<Vector2, float> Y, bool up)
    {
        for (int i = 0; i < o.Count; i++)
        {
            var a = o[i];
            var b = o[(i + 1) % o.Count];
            var c = inner[map[(i + 1) % o.Count]];
            var d = inner[map[i]];
            mesh.Quad(material, PathMath.To3(a, Y(a)), PathMath.To3(b, Y(b)), PathMath.To3(c, Y(c)), PathMath.To3(d, Y(d)), up ? Vector3.UnitY : -Vector3.UnitY);
        }
    }

    /// <summary>The height of a taper's faces at a point between its outline and the loop inside it: on the triangle of
    /// <see cref="TaperFaces"/> it's over when the corners pair up, otherwise between the nearest points of the two
    /// loops, by how near each is.</summary>
    static float TaperAt(FoundArea area, Vector2 p, Func<Vector2, float> Y)
    {
        var o = area.Outline;
        if (area.Holes.Count == 1 && MatchCorners(o, area.Holes[0]) is { } map)
        {
            var inner = area.Holes[0];
            for (int i = 0; i < o.Count; i++)
            {
                var a = o[i];
                var b = o[(i + 1) % o.Count];
                var c = inner[map[(i + 1) % o.Count]];
                var d = inner[map[i]];
                if (Barycentric(p, a, b, c) is { } w) return w.X * Y(a) + w.Y * Y(b) + w.Z * Y(c);
                if (Barycentric(p, a, c, d) is { } v) return v.X * Y(a) + v.Y * Y(c) + v.Z * Y(d);
            }
        }
        var outer = ClosestOnLoop(p, o);
        var nearest = area.Holes.Select(hh => ClosestOnLoop(p, hh)).OrderBy(q => Vector2.DistanceSquared(q, p)).FirstOrDefault(outer);
        float dOut = Vector2.Distance(p, outer), dIn = Vector2.Distance(p, nearest);
        return dOut + dIn < 1e-6f ? Y(outer) : (Y(outer) * dIn + Y(nearest) * dOut) / (dOut + dIn);
    }

    /// <summary>A point's weights over a triangle's corners, if it's in it (or within a hair of it).</summary>
    static Vector3? Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float den = PathMath.Cross(b - a, c - a);
        if (MathF.Abs(den) < 1e-9f) return null;
        float wb = PathMath.Cross(p - a, c - a) / den, wc = PathMath.Cross(b - a, p - a) / den, wa = 1 - wb - wc;
        const float e = -1e-4f;
        return wa >= e && wb >= e && wc >= e ? new Vector3(wa, wb, wc) : null;
    }

    static Vector2 ClosestOnLoop(Vector2 p, IReadOnlyList<Vector2> loop)
    {
        var best = loop.Count > 0 ? loop[0] : p;
        float bestD = float.MaxValue;
        for (int i = 0; i < loop.Count; i++)
        {
            var c = PathMath.ClosestOnSegment(p, loop[i], loop[(i + 1) % loop.Count], out _);
            float d = Vector2.DistanceSquared(c, p);
            if (d < bestD) (best, bestD) = (c, d);
        }
        return best;
    }

    /// <summary>The height a zone's ceiling is built at, at a point in it (from the storey's floor): on a tapering
    /// ceiling's sloping faces; otherwise <see cref="CeilingAt(FoundZone, Vector2)"/>. What rises through the storeys
    /// and roof over it goes by this.</summary>
    public float CeilingSurfaceAt(FoundZone zone, Vector2 p)
    {
        if (zone.Below != null || zone.Info is not { TaperCeiling: true } || !zone.Area.Holes.Any(hh => InnerZone(zone, hh) != null))
            return CeilingAt(zone, p);
        return TaperAt(zone.Area, p, q => EdgeCeilingAt(zone, q));
    }

    /// <summary>A surface whose heights come from the ceiling of a room rising from below (the floor over it, or the
    /// roof): over a tapering ceiling, built from the same faces so it follows it exactly; otherwise over its points.</summary>
    void OverRising(MeshBuilder mesh, string material, FoundZone z, List<IReadOnlyList<Vector2>> holes, Func<Vector2, float> Y, bool up)
    {
        if (z.Below?.Info is { TaperCeiling: true } && holes.Count == 1 && z.Area.Holes.Count == 1 && MatchCorners(z.Area.Outline, z.Area.Holes[0]) is { } map)
            TaperFaces(mesh, material, z.Area.Outline, z.Area.Holes[0], map, Y, up);
        else mesh.HorizontalPolygon(material, z.Area.Outline, holes, Y, up);
    }

    /// <summary>A zone's ceiling height at a point on its edge: its own, except that a zone with a tapering ceiling
    /// meets the ceiling of the zone inside it along that zone's edge.</summary>
    public float EdgeCeilingAt(FoundZone zone, Vector2 p)
    {
        if (zone.Below == null && zone.Info is { TaperCeiling: true })
            foreach (var hole in zone.Area.Holes)
                if (DistanceToLoop(p, hole) < 2e-3f && InnerZone(zone, hole) is { } inner)
                    return CeilingAt(inner, p);
        return CeilingAt(zone, p);
    }

    /// <summary>The lowest and highest a zone's ceiling gets (from the storey's floor): sloping, or tapering to the
    /// zones inside it.</summary>
    public (float Low, float High) CeilingRange(FoundZone zone)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        var points = zone.Below == null && zone.Info is { TaperCeiling: true } ? zone.Area.Outline.Concat(zone.Area.Holes.SelectMany(hh => hh)) : zone.Area.Outline;
        foreach (var p in points)
        {
            float y = EdgeCeilingAt(zone, p);
            lo = MathF.Min(lo, y);
            hi = MathF.Max(hi, y);
        }
        return lo > hi ? (CeilingAt(zone), CeilingAt(zone)) : (lo, hi);
    }

    /// <summary>For each corner of an outline, the matching corner of a loop inside it (each the nearest, going round
    /// the same way); null if they don't pair up.</summary>
    static int[] MatchCorners(IReadOnlyList<Vector2> outer, IReadOnlyList<Vector2> inner)
    {
        int n = outer.Count;
        if (inner.Count != n || n < 3) return null;
        var map = new int[n];
        for (int i = 0; i < n; i++)
        {
            float best = float.MaxValue;
            for (int j = 0; j < n; j++)
            {
                float d = Vector2.DistanceSquared(outer[i], inner[j]);
                if (d < best) (best, map[i]) = (d, j);
            }
        }
        int step = (map[1] - map[0] + n) % n;
        if (step != 1 && step != n - 1) return null;
        for (int i = 0; i < n; i++)
            if ((map[(i + 1) % n] - map[i] + n) % n != step) return null;
        return map;
    }

    /// <summary>A zone's ceiling height from the storey's floor: its own (if set), kept at least a metre over its
    /// floor and no higher than the storey's.</summary>
    public float CeilingAt(FoundZone zone) =>
        zone.Below != null ? CeilingAt(zone, RoomMiddle(zone.Area))
        : zone.Info == null ? StoreyHeight - FloorThickness : CeilingAt(zone, zone.Info.Seed);

    /// <summary>A zone's ceiling height at a point (from the storey's floor), its slope included: kept a metre over the
    /// floor there (over its highest point, for a flat ceiling) and no higher than the top storey's ceiling. Above
    /// the storey's own ceiling the room rises into the storeys over it, which open up over it.</summary>
    public float CeilingAt(FoundZone zone, Vector2 p)
    {
        float full = StoreyHeight - FloorThickness;
        if (zone.Below is { } below)
        {
            // Open: the room from below's ceiling; over its top: this storey's (or the zone's own, lower).
            if (zone.Open) return CeilingSurfaceAt(below, p) - (zone.Storey - below.Storey) * StoreyHeight;
            return zone.Info is { } own && (own.CeilingHeight > 0.01f || own.CeilingSlope.LengthSquared() > 1e-8f) ? MathF.Min(full, CeilingPlane(own, p)) : full;
        }
        var info = zone.Info;
        if (info == null || (info.CeilingHeight <= 0.01f && info.CeilingSlope.LengthSquared() < 1e-8f)) return full;
        float floor = info.CeilingSlope.LengthSquared() < 1e-8f || info.Taper ? FloorRange(zone).High : FloorHeightAt(zone, p);
        float top = info.TaperCeiling ? full : CeilingTop(zone);
        return MathF.Min(top, MathF.Max(CeilingPlane(info, p), floor + 1f));
    }

    /// <summary>The roof's underside over the footprint, from a storey's floor (the top storey's ceiling).</summary>
    public float RoofUnderside(int storey) => (FootprintTop - storey) * StoreyHeight - FloorThickness;

    /// <summary>The underside of the roof over a zone's block, from its storey's floor.</summary>
    public float RoofUnderside(FoundZone zone) => ((zone.Room.Block?.To ?? FootprintTop) - zone.Storey) * StoreyHeight - FloorThickness;

    /// <summary>Whether a room's ceiling can go up through the footprint's roof (the roof stepping up over it): a flat
    /// roof can; a sloped one sits right on the top storey, an open top has no roof, and a roof something stands on
    /// stays put.</summary>
    public bool RoofRises => _blocks.Count > 0 && _blocks[0].Part == -1 ? _blocks[0].RoofRises : Roof == RoofShape.Flat;

    /// <summary>Whether the roof over a zone's block can rise over it (see <see cref="RoofRises"/>).</summary>
    public bool RoofRisesOver(FoundZone zone) => zone.Room.Block?.RoofRises ?? RoofRises;

    /// <summary>How far over the roof's underside a room can rise through a flat roof.</summary>
    public const float MaxAboveRoof = 10f;

    /// <summary>The highest a ceiling on a storey can go (from its floor): up through a flat roof by
    /// <see cref="MaxAboveRoof"/> (the roof steps up over that room), otherwise the roof's underside.</summary>
    public float CeilingTop(int storey) => RoofUnderside(storey) + (RoofRises ? MaxAboveRoof : 0f);

    /// <summary>The highest a zone's ceiling can go (from its floor), under or through its own block's roof.</summary>
    public float CeilingTop(FoundZone zone) => RoofUnderside(zone) + (RoofRisesOver(zone) ? MaxAboveRoof : 0f);

    /// <summary>Whether a zone's room rises above its storey's ceiling (into the storeys over it).</summary>
    public bool RisesAbove(FoundZone zone) => zone.Below == null && CeilingRange(zone).High > StoreyHeight - FloorThickness + 1e-3f;

    /// <summary>A zone's ceiling plane at a point, before it's kept between its floor and the storey's ceiling (a
    /// ceiling height of 0 is the storey's own).</summary>
    public float CeilingPlane(FloorZone info, Vector2 p) =>
        (info.CeilingHeight > 0.01f ? info.CeilingHeight : StoreyHeight - FloorThickness) + Vector2.Dot(info.CeilingSlope, p - info.Seed);

    /// <summary>Highest a step is built (a comfortable stair; a character steps up it).</summary>
    public const float MaxStepRise = 0.19f;

    /// <summary>How a sloping zone is cut into steps: <see cref="Count"/> treads, each <see cref="Rise"/> above the last,
    /// the first one rise above <see cref="Low"/>, so the low edge steps up from the floor below it and the top tread
    /// is level with the high edge. Edges between treads are where the smooth slope crosses
    /// <see cref="Low"/> + i * <see cref="Rise"/>; along <see cref="Slope"/> that's the dot product <see cref="Offset"/>
    /// + height.</summary>
    public readonly record struct StepPlan(Vector2 Slope, float Offset, float Low, float Rise, int Count)
    {
        public float TreadAt(float smooth) => Low + (Math.Clamp((int)MathF.Floor((smooth - Low) / Rise + 1e-4f), 0, Count - 1) + 1) * Rise;
        /// <summary>The dot product with <see cref="Slope"/> where step <paramref name="i"/> (1..Count-1) begins.</summary>
        public float Line(int i) => Offset + Low + i * Rise;
    }

    /// <summary>The steps a zone is built as (null: it isn't stepped, or isn't sloping).</summary>
    public StepPlan? StepsOf(FoundZone zone)
    {
        if (zone.Below != null) return null;
        var info = zone.Info;
        if (info is not { Steps: true, Taper: false } || info.FloorSlope.LengthSquared() < 1e-8f) return null;   // a taper isn't stepped
        var (lo, hi) = FloorRange(zone);
        if (hi - lo < 0.02f) return null;
        int n = Math.Max(1, (int)MathF.Ceiling((hi - lo) / MaxStepRise - 1e-3f));
        // dot(slope, p) = height - FloorHeight + dot(slope, seed).
        return new StepPlan(info.FloorSlope, Vector2.Dot(info.FloorSlope, info.Seed) - info.FloorHeight, lo, (hi - lo) / n, n);
    }

    /// <summary>A stepped zone's treads (the zone cut into strips across its slope) and the risers between them.</summary>
    void BuildSteps(MeshBuilder mesh, string material, FoundZone zone, List<IReadOnlyList<Vector2>> holes, float floor, StepPlan st)
    {
        var g = st.Slope;
        for (int i = 0; i < st.Count; i++)
        {
            IReadOnlyList<Vector2> strip = zone.Area.Outline;
            List<IReadOnlyList<Vector2>> stripHoles = holes;
            if (i > 0) (strip, stripHoles) = (ClipHalf(strip, g, st.Line(i), true), stripHoles.Select(hh => (IReadOnlyList<Vector2>)ClipHalf(hh, g, st.Line(i), true)).ToList());
            if (i < st.Count - 1) (strip, stripHoles) = (ClipHalf(strip, g, st.Line(i + 1), false), stripHoles.Select(hh => (IReadOnlyList<Vector2>)ClipHalf(hh, g, st.Line(i + 1), false)).ToList());
            if (strip.Count < 3 || MathF.Abs(PathMath.SignedArea(strip)) < 1e-4f) continue;
            stripHoles = stripHoles.Where(hh => hh.Count >= 3 && MathF.Abs(PathMath.SignedArea(hh)) > 1e-4f).ToList();
            float y = floor + st.Low + (i + 1) * st.Rise;
            mesh.HorizontalPolygon(material, strip, stripHoles, y, true);
            if (i == 0) continue;
            // The riser up to it, across the zone where the step line runs.
            var down = -new Vector3(g.X, 0, g.Y);
            var loops = new List<IReadOnlyList<Vector2>> { zone.Area.Outline };
            loops.AddRange(holes);
            var span = LineSpans(loops, g, st.Line(i));
            for (int j = 0; j + 1 < span.Count; j += 2)
                mesh.Quad(TrimMaterial, PathMath.To3(span[j], y - st.Rise), PathMath.To3(span[j + 1], y - st.Rise), PathMath.To3(span[j + 1], y), PathMath.To3(span[j], y), down);
        }
    }

    /// <summary>The part of a polygon on one side of the line dot(g, p) = c (above: the side g points to).</summary>
    static List<Vector2> ClipHalf(IReadOnlyList<Vector2> poly, Vector2 g, float c, bool keepAbove)
    {
        var result = new List<Vector2>();
        int n = poly.Count;
        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            float da = Vector2.Dot(g, a) - c, db = Vector2.Dot(g, b) - c;
            if (!keepAbove) (da, db) = (-da, -db);
            if (da >= 0) result.Add(a);
            if ((da >= 0) != (db >= 0)) result.Add(a + (b - a) * (da / (da - db)));
        }
        return result;
    }

    /// <summary>Where the line dot(g, p) = c crosses the loops, in order along it: pairs are the spans inside.</summary>
    public static List<Vector2> LineSpans(IEnumerable<IReadOnlyList<Vector2>> loops, Vector2 g, float c)
    {
        var along = new Vector2(-g.Y, g.X);
        var hits = new List<Vector2>();
        foreach (var loop in loops)
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Count];
                float da = Vector2.Dot(g, a) - c, db = Vector2.Dot(g, b) - c;
                if ((da >= 0) != (db >= 0)) hits.Add(a + (b - a) * (da / (da - db)));
            }
        return hits.OrderBy(p => Vector2.Dot(p, along)).ToList();
    }

    /// <summary>A room floor height kept in range for its storey (see <see cref="RoomInfo.FloorHeight"/>).</summary>
    public float ClampFloorHeight(int storey, float height) => ClampFloorHeight(storey, RoofUnderside(storey), height);

    /// <summary>A zone's floor height kept in range for its storey in its block.</summary>
    public float ClampFloorHeight(FoundZone zone, float height) => ClampFloorHeight(zone.Storey, RoofUnderside(zone), height);

    float ClampFloorHeight(int storey, float roofUnderside, float height)
    {
        // Up to a metre under the top storey's ceiling: a floor that high takes its room up into the storeys above.
        float max = roofUnderside - 1f;
        float min = storey == 0 ? -StoreyHeight : -(FloorThickness - 0.02f);
        return Math.Clamp(height, MathF.Min(0, min), MathF.Max(0, max));
    }

    /// <summary>How tall an inside wall is built: its own height, at most up to the ceiling.</summary>
    public float WallHeight(InteriorWall wall)
    {
        float full = StoreyHeight - FloorThickness;
        return wall.Height > 0.01f ? MathF.Min(wall.Height, full) : full;
    }

    /// <summary>Where exactly two solid inside walls meet end to end at a corner (an L): how far each is built past
    /// (or short of) where it was drawn to, at its start and its end. Stopping both at the shared point would leave a
    /// notch at the outside of the corner, so the first carries on through the corner; at a right angle the second
    /// stops against its face (no face lies over another), at other angles it stops at the point, inside the first.
    /// Straight runs, T junctions and crossings are left alone: there the walls already cover the meeting.</summary>
    static Dictionary<PlacedWall, (float Start, float End)> CornerJoins(List<PlacedWall> walls)
    {
        var joins = new Dictionary<PlacedWall, (float Start, float End)>();
        var solid = walls.Where(w => !w.Wall.Open && Vector2.DistanceSquared(w.A, w.B) > 1e-4f).ToList();
        void Add(PlacedWall w, bool atEnd, float by)
        {
            var (s, e) = joins.GetValueOrDefault(w);
            joins[w] = atEnd ? (s, e + by) : (s + by, e);
        }
        for (int i = 0; i < solid.Count; i++)
            foreach (bool iEnd in new[] { false, true })
            {
                var w = solid[i];
                var p = iEnd ? w.B : w.A;
                var meeting = new List<(PlacedWall W, bool End)>();
                bool through = false;
                foreach (var o in solid)
                {
                    if (o == w || o.Storey != w.Storey) continue;
                    if (Vector2.Distance(o.A, p) < 1e-3f) meeting.Add((o, false));
                    else if (Vector2.Distance(o.B, p) < 1e-3f) meeting.Add((o, true));
                    else if (Vector2.Distance(PathMath.ClosestOnSegment(p, o.A, o.B, out _), p) < 1e-3f) through = true;
                }
                if (through || meeting.Count != 1) continue;
                var (other, oEnd) = meeting[0];
                if (solid.IndexOf(other) < i) continue;   // each corner once
                // Directions away from the corner along each.
                var dw = Vector2.Normalize(iEnd ? w.A - w.B : w.B - w.A);
                var dol = Vector2.Normalize(oEnd ? other.A - other.B : other.B - other.A);
                float cos = Vector2.Dot(dw, dol), sin = MathF.Sqrt(MathF.Max(0f, 1f - cos * cos));
                if (sin < 0.3f) continue;   // nearly straight on (or folded back)
                float tw = w.Wall.Thickness * 0.5f, to = other.Wall.Thickness * 0.5f;
                if (MathF.Abs(cos) < 0.05f)
                {
                    Add(w, iEnd, to);
                    Add(other, oEnd, -tw);
                }
                else Add(w, iEnd, to / sin + tw * MathF.Abs(cos) / sin);
            }
        return joins;
    }

    /// <summary>How high an inside wall up to the ceiling stands along its length (from its storey's floor, at the
    /// points where that bends or steps) where a room beside it rises past the storey's ceiling: up to the top of the
    /// slab over that room (so it meets the floor over it), or to the roof's underside; where a wall drawn on a storey
    /// above carries on along the same line, up to that one's floor. Null where nothing rises.</summary>
    List<(float U, float Top)> RisingWallTop(PlacedWall w, List<PlacedWall> walls)
    {
        float full = StoreyHeight - FloorThickness, roof = (_block.To - w.Storey) * StoreyHeight - FloorThickness;
        float length = Vector2.Distance(w.A, w.B);
        if (length < 0.05f) return null;
        var dir = (w.B - w.A) / length;
        var side = PathMath.Left(dir) * (w.Wall.Thickness * 0.5f + 0.02f);
        float end = MathF.Min(0.05f, length * 0.5f);
        float At(float u)
        {
            var c = w.A + dir * Math.Clamp(u, end, length - end);
            float top = full;
            foreach (var p in new[] { c + side, c - side })
                if (ZoneAt(w.Storey, p) is { } z && CeilingSurfaceAt(z, p) is var ceiling && ceiling > full + 1e-3f)
                    top = MathF.Max(top, MathF.Abs(ceiling - roof) < 1e-3f ? roof : ceiling + FloorThickness);   // under the roof, or through it
            foreach (var o in walls)
                if (o.Storey > w.Storey && !o.Wall.Open && Vector2.Distance(PathMath.ClosestOnSegment(c, o.A, o.B, out _), c) < 0.01f)
                    top = MathF.Max(full, MathF.Min(top, (o.Storey - w.Storey) * StoreyHeight));
            return top;
        }
        var pts = Profile(At, length);
        return pts.All(s => s.Top <= full + 1e-3f) ? null : pts;
    }

    /// <summary>A height along a line, sampled every 10 cm and refined where it bends or steps (a sloping ceiling
    /// coming through, a corner of a rising room) to a few mm, then straight runs merged.</summary>
    static List<(float U, float Top)> Profile(Func<float, float> At, float length)
    {
        int n = Math.Max(1, (int)MathF.Ceiling(length / 0.1f));
        var samples = Enumerable.Range(0, n + 1).Select(i => length * i / n).Select(u => (U: u, Top: At(u))).ToList();
        var pts = new List<(float U, float Top)> { samples[0] };
        void Refine((float U, float Top) a, (float U, float Top) b)
        {
            float um = (a.U + b.U) * 0.5f, ym = At(um);
            if (b.U - a.U > 0.004f && MathF.Abs(ym - (a.Top + b.Top) * 0.5f) > 0.002f)
            {
                Refine(a, (um, ym));
                Refine((um, ym), b);
            }
            else pts.Add(b);
        }
        for (int i = 1; i < samples.Count; i++) Refine(samples[i - 1], samples[i]);
        for (int i = pts.Count - 2; i > 0; i--)
        {
            var (a, m, b) = (pts[i - 1], pts[i], pts[i + 1]);
            float t = (m.U - a.U) / (b.U - a.U);
            if (MathF.Abs(a.Top + (b.Top - a.Top) * t - m.Top) < 1e-3f) pts.RemoveAt(i);
        }
        return pts;
    }

    static float TopAlong(List<(float U, float Top)> pts, float u)
    {
        if (u <= pts[0].U) return pts[0].Top;
        for (int i = 1; i < pts.Count; i++)
            if (u <= pts[i].U)
            {
                var (a, b) = (pts[i - 1], pts[i]);
                return b.U - a.U < 1e-6f ? b.Top : a.Top + (b.Top - a.Top) * (u - a.U) / (b.U - a.U);
            }
        return pts[^1].Top;
    }

    /// <summary>Sets an inside wall rising with a room up to its top, split at each floor it passes (for the
    /// cutaway), with its top at each storey's ceiling shown when cut there; and keeps it so the storeys above leave out
    /// the slab edges it stands against.</summary>
    void TallWallParts(MeshBuilder mesh, PlacedWall w, WallSpec spec, List<(float U, float Top)> pts, float startShift)
    {
        int k = w.Storey;
        float h = StoreyHeight, b = k * h;
        spec.TopAt = u => TopAlong(pts, u - startShift);
        spec.Height = pts.Max(p => p.Top);
        spec.UBreaks.AddRange(pts.Select(p => p.U + startShift));
        for (int j = k + 1; j * h - FloorThickness < b + spec.Height; j++)
        {
            spec.YBreaks.Add(j * h - FloorThickness);
            if (j * h < b + spec.Height) spec.YBreaks.Add(j * h);
        }
        float length = Vector2.Distance(w.A, w.B), half = w.Wall.Thickness * 0.5f;
        var dir = (w.B - w.A) / length;
        var side = PathMath.Left(dir) * half;
        for (int j = k; (j + 1) * h - FloorThickness < b + spec.Height - 1e-3f; j++)
        {
            float level = (j + 1) * h - FloorThickness;
            mesh.Piece = CapPiece + j;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                if (pts[i].Top + b < level + 1e-3f || pts[i + 1].Top + b < level + 1e-3f) continue;
                Vector2 p = w.A + dir * pts[i].U, q = w.A + dir * pts[i + 1].U;
                mesh.Quad(TrimMaterial, PathMath.To3(p + side, level), PathMath.To3(q + side, level), PathMath.To3(q - side, level), PathMath.To3(p - side, level), Vector3.UnitY);
            }
        }
        mesh.Piece = AutoPiece;
        _tallWalls.Add(new TallWall(k, w.A, w.B, half, b, u => b + TopAlong(pts, u)));
    }

    /// <summary>Along p-q on a storey, the wall standing there, if p-q runs along one: the outside walls' inner face,
    /// or an inside wall rising from a storey below. <paramref name="outward"/> points from the zone to the edge.</summary>
    WallCover? WallAlong(int storey, Vector2 p, Vector2 q, Vector2 outward, float floor)
    {
        var inner = _block.Inner;
        if (inner.Count >= 3 && DistanceToLoop(p, inner) < 1e-3f && DistanceToLoop(q, inner) < 1e-3f && DistanceToLoop((p + q) * 0.5f, inner) < 1e-3f)
        {
            var span = new WallSpan(_block.From * StoreyHeight - floor, _block.Top - floor);
            return new WallCover(span, span, new Vector3(outward.X, 0, outward.Y));
        }
        foreach (var t in _tallWalls)
        {
            if (t.Storey >= storey) continue;
            var cp = PathMath.ClosestOnSegment(p, t.A, t.B, out float tp);
            var cq = PathMath.ClosestOnSegment(q, t.A, t.B, out float tq);
            if (Vector2.Distance(cp, p) > t.Half + 3e-3f || Vector2.Distance(cq, q) > t.Half + 3e-3f) continue;
            float length = Vector2.Distance(t.A, t.B);
            var mid = (p + q) * 0.5f;
            var toward = PathMath.ClosestOnSegment(mid, t.A, t.B, out _) - mid;   // from the face to the wall's middle
            return new WallCover(new(t.Base - floor, t.TopAt(tp * length) - floor), new(t.Base - floor, t.TopAt(tq * length) - floor),
                Vector2.Dot(toward, outward) >= 0 ? new Vector3(outward.X, 0, outward.Y) : new Vector3(-outward.X, 0, -outward.Y));
        }
        return null;
    }

    /// <summary>From how high to how high a wall stands at a point.</summary>
    readonly record struct WallSpan(float Lo, float Hi)
    {
        public static readonly WallSpan None = new(float.PositiveInfinity, float.PositiveInfinity);
        public static WallSpan Lerp(WallSpan a, WallSpan b, float t) => a.Lo == b.Lo && a.Hi == b.Hi ? a : new(a.Lo + (b.Lo - a.Lo) * t, a.Hi + (b.Hi - a.Hi) * t);
    }

    /// <summary>A wall standing along a zone's edge: over what heights at each end, and which way it is from the edge.
    /// A face there facing out of it lies on its face (and would flicker with it), so it's left out; one facing into
    /// it is kept (it's only seen through a door or window in it).</summary>
    readonly record struct WallCover(WallSpan P, WallSpan Q, Vector3 Toward);

    /// <summary>The vertical faces along a zone's edges where its floor (or ceiling) meets a different height. Next to
    /// another zone only the higher floor (the lower ceiling) builds the face, from the other zone's height, facing it
    /// (so nothing pokes through a tapered or sloping neighbour). Against a wall, a doorway or a floor hole the face
    /// runs to the storey's floor (its ceiling): a raised floor faces out, a sunken one faces in (the wall of the dip),
    /// a lowered ceiling faces out. Edges are split where other zones' corners touch them and at step lines.</summary>
    void EdgeFaces(MeshBuilder mesh, string material, FoundZone z, IReadOnlyList<IReadOnlyList<Vector2>> loops, float floor, bool ceiling, List<Vector2> corners)
    {
        float full = StoreyHeight - FloorThickness;
        var steps = ceiling ? null : StepsOf(z);
        // Ceilings above this storey's are the storey above's business (it opens up over them).
        float Mine(Vector2 p) => ceiling ? MathF.Min(full, EdgeCeilingAt(z, p)) : EdgeFloorAt(z, p);
        float Theirs(FoundZone n, Vector2 p) => ceiling ? MathF.Min(full, EdgeCeilingAt(n, p)) : EdgeFloorAt(n, p);
        bool overRoom = !ceiling && z is { Below: not null, Open: false };
        foreach (var loop in loops)
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Count];
                if (Vector2.DistanceSquared(a, b) < 1e-8f) continue;
                var ts = new List<float> { 0f, 1f };
                foreach (var c in corners)
                {
                    var q = PathMath.ClosestOnSegment(c, a, b, out float t);
                    if (t > 1e-4f && t < 1 - 1e-4f && Vector2.DistanceSquared(q, c) < 1e-6f) ts.Add(t);
                }
                if (steps is { } st)
                {
                    float da = Vector2.Dot(st.Slope, a), db = Vector2.Dot(st.Slope, b);
                    for (int s = 1; s < st.Count; s++)
                        if ((da - st.Line(s)) * (db - st.Line(s)) < 0) ts.Add((st.Line(s) - da) / (db - da));
                }
                ts.Sort();
                for (int j = 0; j + 1 < ts.Count; j++)
                {
                    if (ts[j + 1] - ts[j] < 1e-5f) continue;
                    var p = Vector2.Lerp(a, b, ts[j]);
                    var q = Vector2.Lerp(a, b, ts[j + 1]);
                    var mid = (p + q) * 0.5f;
                    var side = PathMath.Left(PathMath.Dir(p, q));
                    var outward = z.Contains(mid + side * 0.01f) ? -side : side;
                    var next = ZoneAt(z.Storey, mid + outward * 0.01f);
                    if (next != null && next.Area == z.Area) next = null;   // a floor hole in this zone
                    float e0 = Mine(p), e1 = Mine(q);
                    if (steps != null) e0 = e1 = Mine(mid);
                    var o3 = new Vector3(outward.X, 0, outward.Y);
                    var cover = WallAlong(z.Storey, p, q, outward, floor);
                    if (overRoom)
                    {
                        // The top of a room rising from below: its roof's edge, over that room's ceiling and the floor
                        // next door, and (beside an ordinary floor or a wall) the slab's edge seen from inside it.
                        float t0 = next != null ? Theirs(next, p) : 0f, t1 = next != null ? Theirs(next, q) : 0f;
                        float c0 = e0 - FloorThickness, c1 = e1 - FloorThickness;
                        EdgePiece(mesh, material, p, q, MathF.Max(t0, c0), MathF.Max(t1, c1), e0, e1, floor, cover, d => d > 0 ? o3 : null);
                        if (next == null || next.Below == null)
                            EdgePiece(mesh, material, p, q, -FloorThickness, -FloorThickness, MathF.Min(t0, c0), MathF.Min(t1, c1), floor, cover, d => d > 0 ? -o3 : null);
                        continue;
                    }
                    if (next != null)
                    {
                        float n0 = Theirs(next, p), n1 = Theirs(next, q);
                        if (!ceiling && StepsOf(next) != null) n0 = n1 = Theirs(next, mid);
                        // Only the side that stands out builds it.
                        EdgePiece(mesh, material, p, q, n0, n1, e0, e1, floor, cover, d => (ceiling ? d < 0 : d > 0) ? o3 : null);
                    }
                    else if (ceiling) EdgePiece(mesh, material, p, q, full, full, e0, e1, floor, cover, d => d < 0 ? o3 : null);
                    else EdgePiece(mesh, material, p, q, 0, 0, e0, e1, floor, cover, d => d > 0 ? o3 : -o3);
                }
            }
    }

    /// <summary>A vertical face along p-q from base heights to edge heights (both from <paramref name="floor"/>), split
    /// where they cross; <paramref name="facing"/> says which way each part faces from the sign of edge - base (null:
    /// leave it out). Where a wall stands (<paramref name="cover"/>, at p and q) it's left out.</summary>
    static void EdgePiece(MeshBuilder mesh, string material, Vector2 p, Vector2 q, float b0, float b1, float e0, float e1, float floor, WallCover? cover, Func<float, Vector3?> facing)
    {
        var (c0, c1) = cover is { } c ? (c.P, c.Q) : (WallSpan.None, WallSpan.None);
        void One(Vector2 u, Vector2 v, float bu, float bv, float eu, float ev, WallSpan cu, WallSpan cv, float sign)
        {
            if (facing(sign) is not { } f) return;
            if (cover is { } w && Vector3.Dot(f, w.Toward) > 0) cu = cv = WallSpan.None;   // facing into the wall: kept
            float ulo = MathF.Min(bu, eu), uhi = MathF.Max(bu, eu), vlo = MathF.Min(bv, ev), vhi = MathF.Max(bv, ev);
            Part(ulo, MathF.Min(uhi, cu.Lo), vlo, MathF.Min(vhi, cv.Lo));   // under the wall
            Part(MathF.Max(ulo, cu.Hi), uhi, MathF.Max(vlo, cv.Hi), vhi);   // over it
            void Part(float ua, float ub, float va, float vb)
            {
                if (ub - ua < 0.005f && vb - va < 0.005f) return;
                ub = MathF.Max(ua, ub);
                vb = MathF.Max(va, vb);
                mesh.Quad(material, PathMath.To3(u, floor + ua), PathMath.To3(v, floor + va), PathMath.To3(v, floor + vb), PathMath.To3(u, floor + ub), f);
            }
        }
        float d0 = e0 - b0, d1 = e1 - b1;
        if (d0 * d1 < 0)
        {
            float t = d0 / (d0 - d1);
            var m = Vector2.Lerp(p, q, t);
            float ym = b0 + (b1 - b0) * t;
            var cm = WallSpan.Lerp(c0, c1, t);
            One(p, m, b0, ym, e0, ym, c0, cm, d0);
            One(m, q, ym, b1, ym, e1, cm, c1, d1);
        }
        else One(p, q, b0, b1, e0, e1, c0, c1, d0 + d1);
    }

    /// <summary>A ramp or steps from the storey's floor <paramref name="floor"/>: the top, both sides and the high end,
    /// down to the lower of its two ends.</summary>
    void BuildRamp(MeshBuilder mesh, FloorRamp ramp, float floor)
    {
        var d = ramp.End - ramp.Start;
        float length = d.Length();
        if (length < 0.05f || ramp.Width < 0.05f) return;
        var dir = d / length;
        var side = new Vector2(-dir.Y, dir.X) * (ramp.Width * 0.5f);
        float y0 = floor + ramp.StartHeight, y1 = floor + ramp.EndHeight;
        float bottom = MathF.Min(y0, y1);
        string top = string.IsNullOrEmpty(FloorMaterial) ? TrimMaterial : FloorMaterial;
        Vector3 P(float u, float s, float y)
        {
            var q = ramp.Start + dir * u + side * s;
            return new Vector3(q.X, y, q.Y);
        }
        var up = Vector3.UnitY;
        var along = new Vector3(dir.X, 0, dir.Y);
        var across = new Vector3(side.X, 0, side.Y);
        // The side profile in (along, height).
        var profile = new List<Vector2> { new(0, bottom) };
        float rise = y1 - y0;
        int steps = ramp.Steps ? Math.Max(1, (int)MathF.Ceiling(MathF.Abs(rise) / 0.19f)) : 0;
        if (steps == 0 || MathF.Abs(rise) < 0.01f)
        {
            mesh.Quad(top, P(0, -1, y0), P(length, -1, y1), P(length, 1, y1), P(0, 1, y0), up);
            profile.Add(new Vector2(0, y0));
            profile.Add(new Vector2(length, y1));
        }
        else
        {
            // Going up from the low end: each tread one run long, the riser at its far edge.
            float run = length / steps, stepRise = rise / steps;
            for (int i = 0; i < steps; i++)
            {
                float u0 = i * run, u1 = (i + 1) * run;
                // Climbing towards End (rise > 0) the first tread is at y0 + one rise; down towards End it's y0.
                float y = rise > 0 ? y0 + (i + 1) * stepRise : y0 + i * stepRise;
                float yPrev = rise > 0 ? y - stepRise : y + stepRise;
                mesh.Quad(top, P(u0, -1, y), P(u1, -1, y), P(u1, 1, y), P(u0, 1, y), up);
                if (rise > 0)
                {
                    mesh.Quad(TrimMaterial, P(u0, -1, yPrev), P(u0, 1, yPrev), P(u0, 1, y), P(u0, -1, y), -along);
                    profile.Add(new Vector2(u0, y));
                    profile.Add(new Vector2(u1, y));
                }
                else
                {
                    float yNext = y + stepRise;
                    mesh.Quad(TrimMaterial, P(u1, -1, yNext), P(u1, 1, yNext), P(u1, 1, y), P(u1, -1, y), along);
                    profile.Add(new Vector2(u0, y));
                    profile.Add(new Vector2(u1, y));
                }
            }
        }
        profile.Add(new Vector2(length, bottom));
        for (int i = profile.Count - 1; i > 0; i--)
            if (Vector2.DistanceSquared(profile[i], profile[i - 1]) < 1e-8f) profile.RemoveAt(i);
        if (profile.Count >= 3)
        {
            var origin = new Vector3(ramp.Start.X, 0, ramp.Start.Y);
            mesh.VerticalPolygon(TrimMaterial, profile, origin + across, along, across);
            mesh.VerticalPolygon(TrimMaterial, profile, origin - across, along, -across);
        }
        // The high end's face (the low end meets the floor).
        if (y1 > bottom + 0.005f) mesh.Quad(TrimMaterial, P(length, -1, bottom), P(length, 1, bottom), P(length, 1, y1), P(length, -1, y1), along);
        if (y0 > bottom + 0.005f) mesh.Quad(TrimMaterial, P(0, -1, bottom), P(0, 1, bottom), P(0, 1, y0), P(0, -1, y0), -along);
    }

    /// <summary>Inside walls on real storeys, their ends pulled onto the outside walls' inner face or onto another
    /// inside wall when close, so they close rooms off without exact placement.</summary>
    List<PlacedWall> PlaceInteriorWalls(BuildingBlock block)
    {
        float snap = MathF.Max(WallThickness, 0.3f);
        var inner = block.Inner;
        var result = new List<PlacedWall>();
        // A wall belongs to the block on its storey that its middle is in.
        bool Mine(InteriorWall w) => block.On(w.Storey) && BlockAt(w.Storey, (w.Start + w.End) * 0.5f) is var at && (at == block || (at == null && block.Part == -1));
        block.InOutsideWall.Clear();
        float onWall = WallThickness * 0.5f + 0.02f;
        foreach (var w in Interior)
        {
            if (!Mine(w) || Vector2.Distance(w.Start, w.End) < 0.01f) continue;
            // Drawn along the outside wall: it would stand inside it. Its openings go in that wall instead.
            if (DistanceToLoop(w.Start, block.Path.Points) <= onWall && DistanceToLoop(w.End, block.Path.Points) <= onWall
                && DistanceToLoop((w.Start + w.End) * 0.5f, block.Path.Points) <= onWall)
            {
                block.InOutsideWall.Add(w);
                continue;
            }
            Vector2 Snap(Vector2 p)
            {
                Vector2 best = p;
                float bestD = snap;
                for (int i = 0; i < inner.Count; i++)
                {
                    var c = PathMath.ClosestOnSegment(p, inner[i], inner[(i + 1) % inner.Count], out _);
                    float d = Vector2.Distance(c, p);
                    if (d < bestD) (best, bestD) = (c, d);
                }
                if (best != p) return best;
                foreach (var o in Interior)
                {
                    if (o == w || o.Storey != w.Storey || !Mine(o)) continue;
                    // Not onto a wall lying along it right there (one drawn over it): that holds the end where it is.
                    if (Vector2.DistanceSquared(o.Start, o.End) > 1e-8f
                        && MathF.Abs(PathMath.Cross(PathMath.Dir(w.Start, w.End), PathMath.Dir(o.Start, o.End))) < 1e-3f
                        && Vector2.Distance(PathMath.ClosestOnSegment(p, o.Start, o.End, out _), p) < 1e-3f) continue;
                    var c = PathMath.ClosestOnSegment(p, o.Start, o.End, out _);
                    float d = Vector2.Distance(c, p);
                    if (d < bestD) (best, bestD) = (c, d);
                }
                return best;
            }
            result.Add(new PlacedWall(w, w.Storey, Snap(w.Start), Snap(w.End)));
        }
        // A solid wall lying wholly on an earlier one (the same line, within it) is that wall twice over: it isn't
        // built, and its doors and windows are cut in the one that is.
        for (int i = result.Count - 1; i > 0; i--)
        {
            var w = result[i];
            if (w.Wall.Open) continue;
            for (int j = 0; j < i; j++)
            {
                var o = result[j];
                if (o.Wall.Open || o.Storey != w.Storey) continue;
                if (Vector2.Distance(PathMath.ClosestOnSegment(w.A, o.A, o.B, out _), w.A) > 2e-3f
                    || Vector2.Distance(PathMath.ClosestOnSegment(w.B, o.A, o.B, out _), w.B) > 2e-3f) continue;
                var dir = Vector2.Normalize(w.Wall.End - w.Wall.Start);
                foreach (var op in w.Wall.Openings)
                    for (int c = 0; c < Math.Max(1, op.Count); c++)
                        o.Borrowed.Add((w.Wall.Start + dir * (op.Position + c * op.Spacing), op));
                o.Borrowed.AddRange(w.Borrowed);
                result.RemoveAt(i);
                break;
            }
        }
        return result;
    }

    void FindRooms(List<PlacedWall> walls)
    {
        var block = _block;
        var inner = block.Inner;
        int storeys = block.To;
        for (int k = block.From; k < storeys; k++)
        {
            var borders = Borders.Where(z => z.Storey == k && z.Points.Count >= 2)
                .Select(z => (Points: PathMath.Flatten(z.Points, z.Closed).Points, z.Closed)).Where(z => z.Points.Count >= 2).ToList();
            var rising = _rooms.Where(r => r.Block == block).SelectMany(r => r.Zones).Where(z => z.Storey < k && RisesAbove(z)).ToList();
            borders.AddRange(RisingBorders(rising, k));
            var lines = new List<(Vector2, Vector2)>();
            for (int i = 0; i < inner.Count; i++) lines.Add((inner[i], inner[(i + 1) % inner.Count]));
            lines.AddRange(walls.Where(w => w.Storey == k).Select(w => (w.A, w.B)));
            var storeyWalls = walls.Where(w => w.Storey == k).ToList();
            // Rooms are found on the inside walls' centre lines; their floors stop at the wall faces.
            float Depth(Vector2 a, Vector2 b)
            {
                var mid = (a + b) * 0.5f;
                float d = 0;
                foreach (var w in storeyWalls)
                    if (!w.Wall.Open && Vector2.Distance(PathMath.ClosestOnSegment(mid, w.A, w.B, out _), mid) < 1e-3f) d = MathF.Max(d, w.Wall.Thickness * 0.5f);
                return d;
            }
            var areas = RoomFinder.Find(lines);
            foreach (var a in areas)
            {
                a.Outline = Inset(a.Outline, Depth);
                a.Holes = a.Holes.Select(h => Inset(h, Depth)).ToList();
                a.Area = PathMath.SignedArea(a.Outline) - a.Holes.Sum(h => MathF.Abs(PathMath.SignedArea(h)));
            }
            areas = areas.OrderBy(a => MathF.Round(Centroid(a.Outline).Y, 2)).ThenBy(a => MathF.Round(Centroid(a.Outline).X, 2)).ToList();
            int first = _rooms.Count(r => r.Storey == k);   // numbered on from the blocks before
            for (int i = 0; i < areas.Count; i++)
            {
                var room = new FoundRoom { Storey = k, Block = block, Area = areas[i], Index = first + i };
                room.Info = Rooms.FirstOrDefault(r => r.Storey == k && areas[i].Contains(r.Seed));
                FindZones(room, borders);
                foreach (var z in room.Zones) MarkRising(z, rising);
                _rooms.Add(room);
            }
        }

        // Over the top storey: the roof, divided where rooms rise through it (it steps up over them).
        if (!block.RoofRises) return;
        var through = _rooms.Where(r => r.Block == block).SelectMany(r => r.Zones).Where(z => z.Below == null && CeilingRange(z).High > RoofUnderside(z) + 1e-3f).ToList();
        if (through.Count == 0) return;
        var edges = new List<(Vector2, Vector2)>();
        for (int i = 0; i < inner.Count; i++) edges.Add((inner[i], inner[(i + 1) % inner.Count]));
        var whole = RoomFinder.Find(edges).OrderByDescending(a => a.Area).FirstOrDefault();
        if (whole == null) return;
        var top = new FoundRoom { Storey = storeys, Block = block, Area = whole };
        FindZones(top, RisingBorders(through, storeys).ToList());
        foreach (var z in top.Zones)
        {
            MarkRising(z, through);
            z.Open = false;   // nothing over the roof: always its top
        }
        block.RoofZones.AddRange(top.Zones);
    }

    /// <summary>The top of the roof stepped up over a room rising through it near a point (within
    /// <paramref name="reach"/> of that part of the roof), from the ground; -infinity where there's none.</summary>
    float RaisedRoofNear(Vector2 p, float reach)
    {
        float best = float.NegativeInfinity;
        foreach (var z in _block?.RoofZones ?? _roofZones)
        {
            if (z.Below == null) continue;
            var at = p;
            if (!z.Contains(p))
            {
                float d = float.MaxValue;
                foreach (var loop in new[] { z.Area.Outline }.Concat(z.Area.Holes))
                    for (int i = 0; i < loop.Count; i++)
                    {
                        var c = PathMath.ClosestOnSegment(p, loop[i], loop[(i + 1) % loop.Count], out _);
                        float dd = Vector2.Distance(c, p);
                        if (dd < d) (d, at) = (dd, c);
                    }
                if (d > reach) continue;
            }
            best = MathF.Max(best, z.Storey * StoreyHeight + FloorHeightAt(z, at));
        }
        return best;
    }

    /// <summary>Where the roof steps up over a room rising through it, a wall closes the step off: along each edge of
    /// the raised part next to lower roof (not along the outside walls, nor along an inside wall already rising with
    /// the room), from the roof's underside to the raised roof, standing on the lower side. Joined runs are one path,
    /// so their corners meet.</summary>
    void RaisedRoofSides(MeshBuilder mesh, float roof)
    {
        float half = WallThickness * 0.5f, bottom = roof - FloorThickness;
        foreach (var z in _block.RoofZones)
        {
            if (z.Below == null) continue;
            float TopAt(Vector2 p) => roof + FloorHeightAt(z, p);
            string inside = string.IsNullOrEmpty(z.Below.Room.Info?.WallMaterial) ? InsideMaterial : z.Below.Room.Info.WallMaterial;
            float textureFloor = z.Below.Storey * StoreyHeight;
            foreach (var loop in new[] { z.Area.Outline }.Concat(z.Area.Holes))
            {
                int n = loop.Count;
                var build = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    Vector2 p = loop[i], q = loop[(i + 1) % n];
                    if (Vector2.DistanceSquared(p, q) < 1e-8f) continue;
                    var mid = (p + q) * 0.5f;
                    var side = PathMath.Left(PathMath.Dir(p, q));
                    var outward = z.Contains(mid + side * 0.01f) ? -side : side;
                    if (WallAlong(_block.To, p, q, outward, bottom) != null) continue;   // an outside wall, or an inside wall rising with it
                    var next = _block.RoofZones.FirstOrDefault(o => o != z && o.Contains(mid + outward * 0.01f));
                    if (next == null) continue;   // a hatch in the roof
                    if ((next.Below != null ? roof + FloorHeightAt(next, mid) : roof) >= TopAt(mid) - 0.01f) continue;   // as high next door
                    build[i] = true;
                }
                if (!build.Any(x => x)) continue;
                var runs = new List<(List<Vector2> Points, bool Closed)>();
                if (build.All(x => x)) runs.Add((loop.ToList(), true));
                else
                    for (int i = 0; i < n; i++)
                    {
                        if (!build[i] || build[(i - 1 + n) % n]) continue;
                        var pts = new List<Vector2> { loop[i] };
                        for (int j = i; build[j % n] && pts.Count <= n; j++) pts.Add(loop[(j + 1) % n]);
                        runs.Add((pts, false));
                    }
                foreach (var (pts, closed) in runs)
                {
                    var path = PathMath.Flatten(pts.Select(v => new PathPoint(v.X, v.Y)).ToList(), closed);
                    if (path.Count < 2) continue;
                    var dir = PathMath.Dir(pts[0], pts[1]);
                    bool zoneLeft = z.Contains((pts[0] + pts[1]) * 0.5f + PathMath.Left(dir) * 0.01f);
                    var tops = Profile(u => TopAt(PathMath.Sample(path, u, out _)) - bottom, path.Length);
                    var spec = new WallSpec
                    {
                        Path = path, Thickness = WallThickness, Offset = zoneLeft ? -half : half, Base = bottom, Caps = !closed,
                        Height = tops.Max(t => t.Top), TopAt = u => TopAlong(tops, u),
                        LeftMaterial = zoneLeft ? inside : OutsideMaterial, RightMaterial = zoneLeft ? OutsideMaterial : inside,
                        TopMaterial = TrimMaterial,
                        TextureFloor = (_, left) => left == zoneLeft ? textureFloor : 0f,
                    };
                    spec.UBreaks.AddRange(tops.Select(t => t.U));
                    WallGeometry.Build(mesh, spec);
                }
            }
        }
    }

    /// <summary>The lines on storey <paramref name="k"/> that the rooms rising into it from below divide it along: each
    /// one's outline, and where its sloping ceiling comes up through the floor slab and up to this storey's ceiling.</summary>
    IEnumerable<(List<Vector2> Points, bool Closed)> RisingBorders(List<FoundZone> rising, int k)
    {
        float full = StoreyHeight - FloorThickness;
        foreach (var z in rising)
        {
            float rise = (k - z.Storey) * StoreyHeight - FloorThickness;   // its ceiling height at this storey's slab
            if (CeilingRange(z).High <= rise + 1e-3f) continue;
            yield return (z.Area.Outline.ToList(), true);
            foreach (var hole in z.Area.Holes) yield return (hole.ToList(), true);
            if (z.Info is not { } info || info.TaperCeiling || info.CeilingSlope.LengthSquared() < 1e-8f) continue;
            // Lines where the plane crosses the slab's underside and this storey's ceiling.
            var g = info.CeilingSlope;
            float c0 = CeilingPlane(info, Vector2.Zero);
            foreach (float at in new[] { rise, rise + full })
            {
                var hits = LineSpans([z.Area.Outline, .. z.Area.Holes], g, at - c0);
                for (int i = 0; i + 1 < hits.Count; i += 2) yield return ([hits[i], hits[i + 1]], false);
            }
        }
    }

    /// <summary>Marks a zone that a room from below rises into (the one rising highest there, if several).</summary>
    void MarkRising(FoundZone zone, List<FoundZone> rising)
    {
        if (rising.Count == 0) return;
        var mid = RoomMiddle(zone.Area);
        float best = 1e-3f;
        foreach (var r in rising)
        {
            if (!r.Contains(mid)) continue;
            // How far the top of its ceiling comes up past this storey's floor.
            float top = CeilingSurfaceAt(r, mid) - (zone.Storey - r.Storey) * StoreyHeight + FloorThickness;
            if (top <= best) continue;
            best = top;
            zone.Below = r;
            zone.Open = top >= StoreyHeight - 1e-3f;   // up to this storey's ceiling or past it
        }
    }

    /// <summary>Divides a room's floor by the borders that lie in it. A cut's ends reach a little past where they were
    /// drawn (onto a zone's edge), so cuts drawn edge to edge always divide.</summary>
    void FindZones(FoundRoom room, List<(List<Vector2> Points, bool Closed)> borders)
    {
        var outline = room.Area.Outline;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in outline)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        var lines = new List<(Vector2, Vector2)>();
        foreach (var (pts, closed) in borders)
        {
            var bmin = new Vector2(float.MaxValue);
            var bmax = new Vector2(float.MinValue);
            foreach (var p in pts)
            {
                bmin = Vector2.Min(bmin, p);
                bmax = Vector2.Max(bmax, p);
            }
            if (bmax.X < min.X - 0.05f || bmin.X > max.X + 0.05f || bmax.Y < min.Y - 0.05f || bmin.Y > max.Y + 0.05f) continue;
            int segments = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < segments; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                if (!closed && Vector2.DistanceSquared(a, b) > 1e-8f)
                {
                    var d = Vector2.Normalize(b - a) * 0.02f;
                    if (i == 0) a -= d;
                    if (i == segments - 1) b += d;
                }
                lines.Add((a, b));
            }
        }
        var areas = new List<FoundArea>();
        if (lines.Count > 0)
        {
            AddLoop(lines, outline);
            foreach (var hole in room.Area.Holes) AddLoop(lines, hole);
            areas = RoomFinder.Find(lines).Where(a => room.Contains(RoomMiddle(a))).ToList();
            areas = areas.OrderBy(a => MathF.Round(Centroid(a.Outline).Y, 2)).ThenBy(a => MathF.Round(Centroid(a.Outline).X, 2)).ToList();
        }
        if (areas.Count == 0) areas.Add(room.Area);
        for (int i = 0; i < areas.Count; i++)
            room.Zones.Add(new FoundZone
            {
                Room = room, Area = areas[i], Index = i,
                Info = Zones.FirstOrDefault(z => z.Storey == room.Storey && areas[i].Contains(z.Seed)),
            });
    }

    static void AddLoop(List<(Vector2, Vector2)> lines, IReadOnlyList<Vector2> loop)
    {
        for (int i = 0; i < loop.Count; i++) lines.Add((loop[i], loop[(i + 1) % loop.Count]));
    }

    /// <summary>One window per bay on each footprint edge and storey, skipping any that would hit a door, another
    /// opening, or an inside wall meeting the outside wall.</summary>
    IEnumerable<WallCut> BayWindowCuts(BuildingBlock block, List<WallCut> existing, List<(int storey, float u, float thickness)> junctions)
    {
        if (!BayWindows || WindowWidth <= 0.01f) yield break;
        var path = block.Path;
        float h = StoreyHeight;
        float height = MathF.Min(WindowHeight, h - FloorThickness - SillHeight - 0.1f);
        if (height < 0.2f) yield break;
        for (int e = 0; e < block.Points.Count; e++)
        {
            float u0 = float.MaxValue, u1 = float.MinValue;
            for (int s = 0; s < path.Segments; s++)
                if (path.Edge[s] == e)
                {
                    u0 = MathF.Min(u0, path.SegmentU0(s));
                    u1 = MathF.Max(u1, path.SegmentU1(s));
                }
            if (u1 <= u0) continue;
            int bays = (int)((u1 - u0) / BayWidth);
            if (bays < 1) continue;
            float bay = (u1 - u0) / bays;
            if (WindowWidth > bay - 0.3f) continue;
            for (int k = Math.Max(block.From, GroundFloorWindows ? 0 : 1); k < block.To; k++)
                for (int i = 0; i < bays; i++)
                {
                    float c = u0 + (i + 0.5f) * bay;
                    var cut = new WallCut(c - WindowWidth * 0.5f, c + WindowWidth * 0.5f, (k - block.From) * h + SillHeight, height, WindowShape);
                    bool Overlaps(WallCut o) =>
                        o.U0 < cut.U1 + 0.2f && o.U1 > cut.U0 - 0.2f && o.Bottom < cut.Bottom + cut.Height && o.Bottom + o.Height > cut.Bottom;
                    if (existing.Any(Overlaps)) continue;
                    if (junctions.Any(j => j.storey == k && MathF.Abs(j.u - c) < WindowWidth * 0.5f + j.thickness * 0.5f + 0.1f)) continue;
                    yield return cut;
                }
        }
    }

    /// <summary>Moves each edge of a loop (inside on its right) inwards by its own depth, corners re-joined.</summary>
    static List<Vector2> Inset(List<Vector2> loop, Func<Vector2, Vector2, float> depth)
    {
        int n = loop.Count;
        var result = new List<Vector2>(n);
        for (int i = 0; i < n; i++)
        {
            var prev = loop[(i - 1 + n) % n];
            var p = loop[i];
            var next = loop[(i + 1) % n];
            var d0 = PathMath.Dir(prev, p);
            var d1 = PathMath.Dir(p, next);
            var o0 = -PathMath.Left(d0) * depth(prev, p);
            var o1 = -PathMath.Left(d1) * depth(p, next);
            float den = PathMath.Cross(d0, d1);
            if (MathF.Abs(den) < 1e-6f)
                result.Add(p + (o0.LengthSquared() >= o1.LengthSquared() ? o0 : o1));
            else
                result.Add(p + o0 + d0 * (PathMath.Cross(o1 - o0, d1) / den));
        }
        return result;
    }

    /// <summary>Whether the footprint is a rectangle: four straight edges at right angles.</summary>
    static bool IsRectangle(List<PathPoint> outline, out (Vector2 centre, Vector2 axis, float width, float depth) rect)
    {
        rect = default;
        if (outline.Count != 4 || outline.Any(p => MathF.Abs(p.Bend) > 1e-4f)) return false;
        var p = outline.Select(q => q.Position).ToArray();
        for (int i = 0; i < 4; i++)
        {
            var a = PathMath.Dir(p[i], p[(i + 1) % 4]);
            var b = PathMath.Dir(p[(i + 1) % 4], p[(i + 2) % 4]);
            if (MathF.Abs(Vector2.Dot(a, b)) > 1e-3f) return false;
        }
        rect = ((p[0] + p[1] + p[2] + p[3]) * 0.25f, PathMath.Dir(p[0], p[1]), Vector2.Distance(p[0], p[1]), Vector2.Distance(p[1], p[2]));
        return true;
    }

    static float DistanceToLoop(Vector2 p, IReadOnlyList<Vector2> loop)
    {
        float best = float.MaxValue;
        for (int i = 0; i < loop.Count; i++)
            best = MathF.Min(best, Vector2.Distance(p, PathMath.ClosestOnSegment(p, loop[i], loop[(i + 1) % loop.Count], out _)));
        return best;
    }

    static Vector2 Centroid(IReadOnlyList<Vector2> loop)
    {
        var sum = Vector2.Zero;
        foreach (var p in loop) sum += p;
        return loop.Count > 0 ? sum / loop.Count : sum;
    }
}
