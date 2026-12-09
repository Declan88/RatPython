using System.Numerics;
using Rat.Building;
using Rat.Framework;

namespace Rat.Editor;

/// <summary>What the mouse does inside a building.</summary>
public enum InteriorTool { Select, Wall, Room, Door, Window, Hole, Ramp, Cut, Inset, Zone }

public enum PartKind { None, Wall, Room, Hole, Opening, OutsideOpening, Corner, Ramp, Border, WallEnd, BorderPoint }

/// <summary>One thing inside a building: an inside wall (<see cref="Index"/> into Interior), a room and the zone of its
/// floor at <see cref="At"/> (a point, since rooms and zones are found rather than stored), a floor hole (Index into
/// FloorHoles), a door or window in an inside wall (Index: the wall, <see cref="Sub"/>: the opening) or in the outside
/// wall (Index into the block's openings, Sub: the block, -1 for the footprint, else its part), a corner of a block's
/// outline (Index into it, Sub: the block as for outside openings), a ramp (Index into Ramps), a zone
/// border (Index into Borders), one end of an inside wall (Index: the wall, Sub: 0 start, 1 end) or one point of a
/// zone border (Index: the border, Sub: the point). Corners, ends and points are picked to move several at once.</summary>
public readonly record struct Part(PartKind Kind, int Index = -1, int Sub = -1, Vector2 At = default)
{
    public static readonly Part None = new(PartKind.None);
}

/// <summary>
/// Editing a building from the inside (approved design): one storey at a time, seen from above with the storeys over
/// it cut away. Walls drawn here belong to the building and that storey; every closed area they make is a room by
/// itself. This keeps the state (which building, which storey, the tool, the selected part) and makes the edits, each
/// one undo step; <see cref="InteriorView"/> turns mouse input in the viewport into them.
/// </summary>
public sealed class InteriorEditor
{
    readonly EditorContext _ctx;

    public BuildingActor Building { get; private set; }
    public int Storey { get; private set; }
    public InteriorTool Tool = InteriorTool.Select;

    readonly List<Part> _selection = new();
    /// <summary>Everything picked (box select, Shift+click); the last one is <see cref="Selected"/>.</summary>
    public IReadOnlyList<Part> Selection => _selection;

    /// <summary>The part last picked (whose handles and settings show). Setting it picks only that.</summary>
    public Part Selected
    {
        get => _selection.Count > 0 ? _selection[^1] : Part.None;
        set
        {
            _selection.Clear();
            if (value.Kind != PartKind.None) _selection.Add(value);
        }
    }

    /// <summary>The zone a room part stands for (null for other parts).</summary>
    public FoundZone ZoneOf(Part p) => p.Kind == PartKind.Room && Active ? Building.ZoneAt(Storey, p.At) : null;

    /// <summary>Whether two parts are the same thing (two points in one zone are the same zone).</summary>
    public bool Same(Part a, Part b) => a.Kind == b.Kind && (a.Kind == PartKind.Room
        ? ZoneOf(a) is { } za && ZoneOf(b) is { } zb && za.Area == zb.Area
        : a.Index == b.Index && a.Sub == b.Sub);

    public bool IsSelected(Part p) => _selection.Any(s => Same(s, p));

    /// <summary>Adds a part to the selection (it becomes <see cref="Selected"/>), or with <paramref name="toggle"/> takes
    /// it out if it's already in.</summary>
    public void AddToSelection(Part p, bool toggle = false)
    {
        if (p.Kind == PartKind.None) return;
        int i = _selection.FindIndex(s => Same(s, p));
        if (i >= 0)
        {
            _selection.RemoveAt(i);
            if (toggle) return;
        }
        _selection.Add(p);
    }
    /// <summary>Thickness of new inside walls: the building's own wall thickness, unless one has been set here
    /// (<see cref="WallThicknessSet"/>).</summary>
    public float WallThickness
    {
        get => _wallThickness ?? Building?.WallThickness ?? 0.4f;
        set => _wallThickness = value;
    }
    float? _wallThickness;
    /// <summary>Whether new walls have a thickness of their own rather than the building's.</summary>
    public bool WallThicknessSet => _wallThickness != null;
    /// <summary>New walls go back to the building's wall thickness.</summary>
    public void MatchBuildingThickness() => _wallThickness = null;
    /// <summary>Width of new doors, once one has been set here (<see cref="DoorWidthSet"/>): until then inside doors
    /// are 0.9 m and outside doors 1.1 m.</summary>
    public float DoorWidth
    {
        get => _doorWidth ?? 0.9f;
        set => _doorWidth = Math.Clamp(value, 0.3f, 6f);
    }
    float? _doorWidth;
    public bool DoorWidthSet => _doorWidth != null;
    /// <summary>New doors go back to their usual widths.</summary>
    public void DefaultDoorWidth() => _doorWidth = null;
    /// <summary>New walls are open: lines that divide rooms (for their own floor and ceiling heights) without building
    /// anything.</summary>
    public bool OpenWalls;
    /// <summary>Entered, left, or moved to another storey.</summary>
    public event Action Changed;

    public InteriorEditor(EditorContext ctx)
    {
        _ctx = ctx;
        // Picking something else in the Outliner leaves the building.
        ctx.Selection.Changed += () =>
        {
            if (Building != null && ctx.Selection.Primary != Building) Leave();
        };
    }

    public bool Active => Building is { IsPendingKill: false } && Building.World == _ctx.World;

    public void Enter(BuildingActor building, int storey = 0)
    {
        if (building == null) return;
        if (Building != building) Leave();
        if (_ctx.Selection.Count != 1 || _ctx.Selection.Primary != building) _ctx.Selection.Set(building);
        Building = building;
        Storey = Math.Clamp(storey, 0, StoreyCount - 1);
        Selected = Part.None;
        Tool = InteriorTool.Select;
        _cutAway = true;   // the view starts looking down at the plan
        Rebuild();
        _ctx.Notify($"Inside {building.Name}, {StoreyName(Storey).ToLowerInvariant()}. Esc leaves the building");
        TakeInWalledAreas();
        Changed?.Invoke();
    }

    public void Leave()
    {
        var b = Building;
        if (b == null) return;
        Building = null;
        Selected = Part.None;
        if (!b.IsPendingKill && b.World == _ctx.World) b.CutawayStorey = -1;
        Changed?.Invoke();
    }

    /// <summary>Drops the building without rebuilding it (its level is closing).</summary>
    public void Forget()
    {
        Building = null;
        Selected = Part.None;
    }

    public void SetStorey(int storey)
    {
        if (!Active) return;
        storey = Math.Clamp(storey, 0, StoreyCount - 1);
        if (storey == Storey) return;
        Storey = storey;
        Selected = Part.None;
        Rebuild();
        Changed?.Invoke();
    }

    /// <summary>Whether the storeys above (and the roof) are hidden: when looking down from above the storey. The view
    /// sets it as the camera moves; the building isn't rebuilt for it, so a bake stays.</summary>
    public bool CutAway
    {
        get => _cutAway;
        set
        {
            _cutAway = value;
            ShowCut();
        }
    }
    bool _cutAway = true;

    void Rebuild() => ShowCut();

    void ShowCut()
    {
        if (Active) Building.CutawayStorey = _cutAway ? Storey : -1;
    }

    /// <summary>Keeps the state valid after undo, redo or Details edits (the building gone, fewer storeys, a part
    /// removed). Call once a frame.</summary>
    public void Validate()
    {
        if (Building != null && !Active)
        {
            Forget();
            Changed?.Invoke();
            return;
        }
        if (!Active) return;
        if (Storey >= StoreyCount) SetStorey(StoreyCount - 1);
        ShowCut();
        var b = Building;
        _selection.RemoveAll(s => !(s.Kind switch
        {
            PartKind.Wall => s.Index < b.Interior.Count && b.Interior[s.Index].Storey == Storey,
            PartKind.Opening => s.Index < b.Interior.Count && s.Sub < b.Interior[s.Index].Openings.Count,
            PartKind.OutsideOpening => OpeningsOf(b, s.Sub) is { } os && s.Index < os.Count,
            PartKind.Hole => s.Index < b.FloorHoles.Count,
            PartKind.Ramp => s.Index < b.Ramps.Count && b.Ramps[s.Index].Storey == Storey,
            PartKind.Border => s.Index < b.Borders.Count && b.Borders[s.Index].Storey == Storey,
            PartKind.Room => b.RoomAt(Storey, s.At) != null,
            PartKind.Corner => OutlineOf(b, s.Sub) is { } pts && s.Index < pts.Count && b.BlocksOn(Storey).Any(k => k.Part == s.Sub),
            PartKind.WallEnd => s.Index < b.Interior.Count && b.Interior[s.Index].Storey == Storey,
            PartKind.BorderPoint => s.Index < b.Borders.Count && b.Borders[s.Index].Storey == Storey && s.Sub < b.Borders[s.Index].Points.Count,
            _ => false,
        }));
    }

    // ---------------------------------------------------------------- names

    public int StoreyCount => Building == null ? 1 : Building.StoreyCount;

    public static string StoreyShort(int k) => k == 0 ? "Ground" : Ordinal(k);
    public static string StoreyName(int k) => k == 0 ? "Ground floor" : $"{Ordinal(k)} floor";

    static string Ordinal(int n) => n % 100 is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch
    {
        1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th",
    };

    // ---------------------------------------------------------------- plan geometry (the building's own space: x, z)

    /// <summary>Height of this storey's floor in the building's space.</summary>
    public float FloorHeight => Storey * Building.StoreyHeight;
    /// <summary>Where the plan is drawn and picked: the tops of this storey's walls (where the cutaway stops).</summary>
    /// <summary>Where the storey is cut away: just under the ceiling.</summary>
    public float CutHeight => FloorHeight + Building.StoreyHeight - Building.FloorThickness;
    /// <summary>Set by the view when the camera looks at an angle (tilted or free) rather than straight down: then the
    /// mouse works on the floor, where it's pointing, instead of on the cut.</summary>
    public bool OnFloor;
    /// <summary>The height the plan is drawn and picked at: the cut looking straight down (the same either way, but
    /// on top of the walls), the storey's floor otherwise, so what's drawn lands where the mouse points.</summary>
    public float PlanHeight => OnFloor ? FloorHeight + 0.01f : CutHeight;

    public Matrix4x4 LocalToWorld => Building.ActorTransform.ToMatrix();
    public Vector3 ToWorld(Vector2 p, float y) => Vector3.Transform(new Vector3(p.X, y, p.Y), LocalToWorld);

    /// <summary>Where a world ray crosses the plan (false: it doesn't, or behind).</summary>
    public bool PlanPoint(Vector3 origin, Vector3 direction, out Vector2 p)
    {
        p = default;
        if (!Matrix4x4.Invert(LocalToWorld, out var inv)) return false;
        var o = Vector3.Transform(origin, inv);
        var d = Vector3.TransformNormal(direction, inv);
        if (MathF.Abs(d.Y) < 1e-6f) return false;
        float t = (PlanHeight - o.Y) / d.Y;
        if (t <= 0) return false;
        var hit = o + d * t;
        p = new Vector2(hit.X, hit.Z);
        return true;
    }

    /// <summary>The indices of this storey's inside walls.</summary>
    public IEnumerable<int> StoreyWalls()
    {
        for (int i = 0; i < Building.Interior.Count; i++)
            if (Building.Interior[i].Storey == Storey) yield return i;
    }

    /// <summary>Every line walls can end on: the outside walls' middle line (wall -1: on the grid like the outline, and
    /// an inside wall ending there is built to the outside wall's face) and this storey's inside walls.</summary>
    public List<(Vector2 A, Vector2 B, int Wall)> Segments(int skipWall = -1)
    {
        var list = new List<(Vector2, Vector2, int)>();
        foreach (var block in Building.BlocksOn(Storey))
        {
            var line = block.Path.Points;
            for (int i = 0; i < line.Count; i++) list.Add((line[i], line[(i + 1) % line.Count], -1));
        }
        foreach (int i in StoreyWalls())
            if (i != skipWall) list.Add((Building.Interior[i].Start, Building.Interior[i].End, i));
        return list;
    }

    public FlatPath OutsidePath => PathMath.Flatten(Building.Footprint, true);

    /// <summary>Whether a point is within an outside wall on this storey (between its middle line and its faces): a
    /// piece of inside wall there would be built inside it.</summary>
    public bool InOutsideWall(Vector2 p) => Building.BlocksOn(Storey).Any(k => DistanceToLoop(p, k.Path.Points) <= Building.WallThickness * 0.5f + 0.01f);

    // ---------------------------------------------------------------- the building's blocks

    /// <summary>A block's outline: the footprint's (part -1) or a part's (null: no such part).</summary>
    public static List<PathPoint> OutlineOf(BuildingActor b, int part) => part < 0 ? b.Footprint : part < b.Parts.Count ? b.Parts[part].Points : null;
    /// <summary>The doors and windows in a block's outside walls (null: no such part).</summary>
    public static List<WallOpening> OpeningsOf(BuildingActor b, int part) => part < 0 ? b.Openings : part < b.Parts.Count ? b.Parts[part].Openings : null;
    public FlatPath OutsidePathOf(int part) => PathMath.Flatten(OutlineOf(Building, part) ?? [], true);
    /// <summary>The blocks standing on this storey.</summary>
    public List<BuildingBlock> StoreyBlocks => Building.BlocksOn(Storey).ToList();
    /// <summary>Outside walls, as <see cref="AddOpening"/>'s wall: -2 - the block's part (-1: the footprint's).</summary>
    public static int OutsideWall(int part) => -2 - part;
    public static int OutsidePart(int wall) => -2 - wall;

    /// <summary>A new storey on top: empty (rooms drawn on it stand on the storey below), or with
    /// <paramref name="copy"/> the top storey again: the blocks reaching it go up one more (doors and windows too), and
    /// its inside walls are copied up.</summary>
    public void AddStorey(bool copy)
    {
        if (!Active) return;
        int top = Building.StoreyCount;
        float h = Building.StoreyHeight;
        Edit(copy ? "Add storey (copy)" : "Add storey", x =>
        {
            int footTop = x.FootprintTop;
            x.FootprintStoreys = footTop;
            x.Storeys = top + 1;
            if (!copy) return;
            static WallOpening Up(WallOpening o, float by) => new()
            {
                Position = o.Position, Bottom = o.Bottom + by, Width = o.Width, Height = o.Height, Shape = o.Shape, Count = o.Count, Spacing = o.Spacing,
            };
            void CopyUp(List<WallOpening> openings) =>
                openings.AddRange(openings.Where(o => o.Bottom >= (top - 1) * h - 0.01f && o.Bottom < top * h - 0.01f).Select(o => Up(o, h)).ToList());
            if (footTop == top)
            {
                x.FootprintStoreys = top + 1;
                CopyUp(x.Openings);
            }
            foreach (var p in x.Parts)
                if (p.Storey + Math.Max(1, p.Storeys) == top)
                {
                    p.Storeys = top - p.Storey + 1;
                    CopyUp(p.Openings);
                }
            foreach (var w in x.Interior.Where(w => w.Storey == top - 1).ToList())
            {
                var copyWall = new InteriorWall { Storey = top, Start = w.Start, End = w.End, Thickness = w.Thickness, Height = w.Height, Open = w.Open };
                copyWall.Openings.AddRange(w.Openings.Select(o => Up(o, 0)));
                x.Interior.Add(copyWall);
            }
        });
        SetStorey(top);
        _ctx.Notify(copy ? $"{StoreyName(top)} added: a copy of the one below" : $"{StoreyName(top)} added, empty: draw rooms on it (each stands on the storey below)");
    }

    /// <summary>Which storey an outside opening is on (by its bottom).</summary>
    public int StoreyOf(WallOpening o) => Building.StoreyAt(o.Bottom + 0.01f);

    public IEnumerable<FoundRoom> Rooms => Building.FoundRooms.Where(r => r.Storey == Storey);

    /// <summary>The centres of an opening and its repeats along the wall.</summary>
    public static IEnumerable<float> Centres(WallOpening o)
    {
        for (int i = 0; i < Math.Max(1, o.Count); i++) yield return o.Position + i * o.Spacing;
    }

    /// <summary>The part under a point of the plan: a door or window first, then a wall, a ramp, a floor hole, a room.</summary>
    public Part HitTest(Vector2 p, float tolerance)
    {
        var b = Building;
        foreach (int i in StoreyWalls())
        {
            var w = b.Interior[i];
            float length = Vector2.Distance(w.Start, w.End);
            var c = PathMath.ClosestOnSegment(p, w.Start, w.End, out float t);
            if (length < 1e-3f || Vector2.Distance(c, p) > w.Thickness * 0.5f + tolerance) continue;
            for (int j = 0; j < w.Openings.Count; j++)
                if (Centres(w.Openings[j]).Any(u => MathF.Abs(t * length - u) <= w.Openings[j].Width * 0.5f))
                    return new Part(PartKind.Opening, i, j);
        }
        foreach (var block in StoreyBlocks)
        {
            var path = block.Path;
            float u = PathMath.ProjectU(path, p, out float d);
            if (d > b.WallThickness * 0.5f + tolerance) continue;
            var os = block.Openings;
            for (int j = 0; j < os.Count; j++)
                if (StoreyOf(os[j]) == Storey && Centres(os[j]).Any(c => MathF.Abs(u - c) <= os[j].Width * 0.5f))
                    return new Part(PartKind.OutsideOpening, j, block.Part);
        }
        int best = -1;
        float bestD = float.MaxValue;
        foreach (int i in StoreyWalls())
        {
            var w = b.Interior[i];
            float d = Vector2.Distance(PathMath.ClosestOnSegment(p, w.Start, w.End, out _), p);
            if (d <= w.Thickness * 0.5f + tolerance && d < bestD) (best, bestD) = (i, d);
        }
        if (best >= 0) return new Part(PartKind.Wall, best);
        best = -1;
        bestD = float.MaxValue;
        for (int i = 0; i < b.Borders.Count; i++)
        {
            if (b.Borders[i].Storey != Storey) continue;
            float d = DistanceToBorder(i, p);
            if (d <= tolerance + 0.03f && d < bestD) (best, bestD) = (i, d);
        }
        if (best >= 0) return new Part(PartKind.Border, best);
        for (int i = b.Ramps.Count - 1; i >= 0; i--)
            if (b.Ramps[i].Storey == Storey && PathMath.PointInPolygon(p, RampCorners(b.Ramps[i])))
                return new Part(PartKind.Ramp, i);
        for (int i = 0; i < b.FloorHoles.Count; i++)
            if (b.FloorHoles[i].Storey == Storey && PathMath.PointInPolygon(p, PathMath.Flatten(b.FloorHoles[i].Points, true).Points))
                return new Part(PartKind.Hole, i);
        if (b.RoomAt(Storey, p) != null) return new Part(PartKind.Room, At: p);
        return Part.None;
    }

    /// <summary>A zone border's points (flattened), and whether it's a loop.</summary>
    public (List<Vector2> Points, bool Closed) BorderLine(int i) => (PathMath.Flatten(Building.Borders[i].Points, Building.Borders[i].Closed).Points, Building.Borders[i].Closed);

    float DistanceToBorder(int i, Vector2 p)
    {
        var (pts, closed) = BorderLine(i);
        float best = float.MaxValue;
        int segments = closed ? pts.Count : pts.Count - 1;
        for (int k = 0; k < segments; k++)
            best = MathF.Min(best, Vector2.Distance(p, PathMath.ClosestOnSegment(p, pts[k], pts[(k + 1) % pts.Count], out _)));
        return best;
    }

    /// <summary>A ramp's outline on the plan: start left, end left, end right, start right.</summary>
    public static Vector2[] RampCorners(FloorRamp r)
    {
        var d = r.End - r.Start;
        var dir = d.LengthSquared() > 1e-8f ? Vector2.Normalize(d) : Vector2.UnitX;
        var side = new Vector2(-dir.Y, dir.X) * (r.Width * 0.5f);
        return [r.Start + side, r.End + side, r.End - side, r.Start - side];
    }

    /// <summary>How high the floor is at a point of this storey (its room's raised or sunken floor; 0 between rooms).</summary>
    public float FloorAt(Vector2 p) => Building.ZoneAt(Storey, p) is { } zone ? Building.FloorSurfaceAt(zone, p) : 0f;

    /// <summary>An area outline's edge: its middle, the unit normal pointing into the area, and how far the area reaches
    /// that way (to its far side).</summary>
    public static (Vector2 Mid, Vector2 Inward, float Depth) EdgeFrame(FoundArea area, int edge)
    {
        var o = area.Outline;
        var a = o[edge];
        var b = o[(edge + 1) % o.Count];
        var mid = (a + b) * 0.5f;
        var n = PathMath.Left(PathMath.Dir(a, b));
        if (!PathMath.PointInPolygon(mid + n * 0.01f, o)) n = -n;
        float depth = 0;
        foreach (var p in o) depth = MathF.Max(depth, Vector2.Dot(p - mid, n));
        return (mid, n, depth);
    }

    /// <summary>A point well inside a zone, for its tag and its settings' seed.</summary>
    public static Vector2 ZonePoint(FoundZone zone) => zone.Whole ? LabelPoint(zone.Room.Area) : BuildingActor.RoomMiddle(zone.Area);

    /// <summary>A point well inside an area, for its label.</summary>
    public static Vector2 LabelPoint(FoundArea area) => BuildingActor.RoomMiddle(area);

    // ---------------------------------------------------------------- edits (one undo step each)

    /// <summary>Runs <paramref name="change"/> on the building as one undo step and rebuilds it; then, in the same step,
    /// <paramref name="after"/> on the rebuilt building (with its new rooms and zones), and with
    /// <paramref name="inherit"/> the zones divided by the change hand their heights on (see <see cref="InheritZones"/>).</summary>
    public void Edit(string name, Action<BuildingActor> change, Action<BuildingActor> after = null, bool inherit = false)
    {
        var b = Building;
        var before = inherit ? ZoneSnapshot() : null;
        _ctx.Undo.Begin(name);
        try
        {
            _ctx.Undo.Modify(b);
            change(b);
            b.RerunConstruction();
            if (inherit) InheritZones(before);
            if (after != null)
            {
                after(b);
                b.RerunConstruction();
            }
        }
        finally
        {
            _ctx.Undo.End();
        }
    }

    /// <summary>Opens an undo step that stays open while a drag or a run of walls goes on (<see cref="EndChange"/>
    /// closes it).</summary>
    public void BeginChange(string name)
    {
        _ctx.Undo.Begin(name);
        _ctx.Undo.Modify(Building);
    }

    public void EndChange() => _ctx.Undo.End();

    public InteriorWall NewWall(Vector2 a, Vector2 b) => new() { Storey = Storey, Start = a, End = b, Thickness = WallThickness, Open = OpenWalls };

    /// <summary>A rectangular room between two corners: walls along its sides, leaving out the parts already walled
    /// (by the outside walls or other inside walls), so drawing a room in a corner adds just two walls. Drawn outside
    /// the building against its outside wall, the building grows to take it in (<see cref="AddWing"/>).</summary>
    public void AddRoom(Vector2 a, Vector2 c)
    {
        var min = Vector2.Min(a, c);
        var max = Vector2.Max(a, c);
        if (AddOutside(min, max)) return;
        var existing = Segments().Select(s => (s.A, s.B)).ToList();
        // Sides drawn within a wall's thickness of a wall's line go onto it: one wall between rooms, not two clipping.
        float near = WallThickness + 0.01f;
        float[] side = [min.X, max.X, min.Y, max.Y];
        for (int k = 0; k < 4; k++)
        {
            bool alongZ = k < 2;
            float best = near, to = side[k];
            float lo = alongZ ? min.Y : min.X, hi = alongZ ? max.Y : max.X;
            foreach (var (p, q) in existing)
            {
                if (alongZ ? MathF.Abs(p.X - q.X) > 1e-3f : MathF.Abs(p.Y - q.Y) > 1e-3f) continue;
                // Only a wall running beside this side, not one off past its end.
                float s0 = alongZ ? MathF.Min(p.Y, q.Y) : MathF.Min(p.X, q.X), s1 = alongZ ? MathF.Max(p.Y, q.Y) : MathF.Max(p.X, q.X);
                if (s1 < lo + 0.05f || s0 > hi - 0.05f) continue;
                float line = alongZ ? p.X : p.Y, d = MathF.Abs(line - side[k]);
                if (d < best) (best, to) = (d, line);
            }
            side[k] = to;
        }
        if (side[1] - side[0] < 0.3f || side[3] - side[2] < 0.3f) return;
        min = new Vector2(side[0], side[2]);
        max = new Vector2(side[1], side[3]);
        Vector2[] corners = [min, new(max.X, min.Y), max, new(min.X, max.Y)];
        var added = new List<InteriorWall>();
        for (int i = 0; i < 4; i++)
            foreach (var (p, q) in Uncovered(corners[i], corners[(i + 1) % 4], existing))
                if (!InOutsideWall((p + q) * 0.5f)) added.Add(NewWall(p, q));
        // A solid room shuts itself off: open walls along its sides are made solid there (split where they run on).
        var opened = OpenStretches(corners);
        var centre = (min + max) * 0.5f;
        if (added.Count == 0 && opened.Count == 0)
        {
            _ctx.Notify("That room is already walled off");
            Selected = new Part(PartKind.Room, At: centre);
            return;
        }
        Edit("Draw room", b =>
        {
            foreach (var (wall, lo, hi) in opened.OrderByDescending(o => o.Wall))
            {
                var w = b.Interior[wall];
                Vector2 At(float t) => Vector2.Lerp(w.Start, w.End, t);
                var pieces = new List<InteriorWall>();
                if (lo > 1e-3f) pieces.Add(Piece(w, w.Start, At(lo), true));
                pieces.Add(Piece(w, At(lo), At(hi), false));
                if (hi < 1 - 1e-3f) pieces.Add(Piece(w, At(hi), w.End, true));
                b.Interior.RemoveAt(wall);
                b.Interior.InsertRange(wall, pieces);
            }
            b.Interior.AddRange(added);
        }, inherit: true);
        Selected = Building.RoomAt(Storey, centre) != null ? new Part(PartKind.Room, At: centre) : Part.None;
        if (opened.Count > 0) _ctx.Notify(added.Count > 0 ? "Room walled off (open walls along its sides are solid now)" : "Room walled off: the open walls along its sides are solid now");
    }

    /// <summary>The stretch a–b of wall w as a wall of its own, with the doors and windows that fall in it.</summary>
    static InteriorWall Piece(InteriorWall w, Vector2 a, Vector2 b, bool open)
    {
        var piece = new InteriorWall { Storey = w.Storey, Start = a, End = b, Thickness = w.Thickness, Height = w.Height, Open = open };
        float from = Vector2.Distance(w.Start, a), to = Vector2.Distance(w.Start, b);
        foreach (var o in w.Openings)
            if (o.Position >= from - 1e-3f && o.Position < to - 1e-3f)
                piece.Openings.Add(new WallOpening { Position = o.Position - from, Bottom = o.Bottom, Width = o.Width, Height = o.Height, Shape = o.Shape, Count = o.Count, Spacing = o.Spacing });
        return piece;
    }

    /// <summary>This storey's open walls lying along a solid room's sides (none while new walls are open): which wall,
    /// and the stretch of it (0–1 from its start) on the room's side.</summary>
    List<(int Wall, float Lo, float Hi)> OpenStretches(Vector2[] corners)
    {
        var result = new List<(int, float, float)>();
        if (OpenWalls) return result;
        const float tolerance = 0.03f;
        foreach (int i in StoreyWalls())
        {
            var w = Building.Interior[i];
            float len = Vector2.Distance(w.Start, w.End);
            if (!w.Open || len < 1e-3f) continue;
            var d = (w.End - w.Start) / len;
            for (int k = 0; k < 4; k++)
            {
                Vector2 a = corners[k], c = corners[(k + 1) % 4];
                if (MathF.Abs(PathMath.Cross(d, a - w.Start)) > tolerance || MathF.Abs(PathMath.Cross(d, c - w.Start)) > tolerance) continue;
                float ta = Vector2.Dot(a - w.Start, d), tc = Vector2.Dot(c - w.Start, d);
                float lo = MathF.Max(MathF.Min(ta, tc), 0f), hi = MathF.Min(MathF.Max(ta, tc), len);
                if (hi - lo < 0.05f) continue;
                // Snap pieces shorter than 5 cm left at either end onto the end.
                if (lo < 0.05f) lo = 0;
                if (len - hi < 0.05f) hi = len;
                result.Add((i, lo / len, hi / len));
                break;
            }
        }
        return result;
    }

    /// <summary>A room drawn outside the building on this storey (true: dealt with; false: it's inside a block, for
    /// walls to wall it off). Clear of the building, it's a part of it on its own, on this storey only (over the storey
    /// below, above the ground). Against it (a side along an outside wall), this storey's outline takes it in, joining
    /// every part it touches: only on this storey (a part going higher is split by storeys), and the stretches of
    /// outside wall between become inside walls, so the rooms stay apart until one's deleted or made open. Sides drawn
    /// within a wall's thickness of an outside wall's line go onto it, so rooms drawn from a corner line up. Doors and
    /// windows stay where they were; ones in a stretch that's now inside move into its inside wall.</summary>
    bool AddOutside(Vector2 min, Vector2 max)
    {
        var b = Building;
        var blocks = StoreyBlocks;
        float snap = MathF.Max(b.WallThickness, 0.3f) + 0.01f;
        Vector2[] Rect() => [min, new(max.X, min.Y), max, new(min.X, max.Y)];
        var inBlock = blocks.FirstOrDefault(k => k.Contains((min + max) * 0.5f));
        if (inBlock != null)
        {
            if (Rect().All(p => inBlock.Contains(p) || DistanceToLoop(p, inBlock.Path.Points) <= snap)) return false;
            _ctx.Notify("A room can't stick out through the outside wall: draw it outside, against the wall, to add it on");
            return true;
        }
        // Sides onto the lines of straight outside walls close by.
        float[] side = [min.X, max.X, min.Y, max.Y];   // x = side[0..1], z = side[2..3]
        for (int k = 0; k < 4; k++)
        {
            bool alongZ = k < 2;   // a line x = c
            float best = snap, to = side[k];
            foreach (var block in blocks)
            {
                var pts = block.Points;
                for (int i = 0; i < pts.Count; i++)
                {
                    if (MathF.Abs(pts[i].Bend) > 1e-4f) continue;
                    Vector2 p = pts[i].Position, q = pts[(i + 1) % pts.Count].Position;
                    if (alongZ ? MathF.Abs(p.X - q.X) > 1e-3f : MathF.Abs(p.Y - q.Y) > 1e-3f) continue;
                    float line = alongZ ? p.X : p.Y, d = MathF.Abs(line - side[k]);
                    if (d < best) (best, to) = (d, line);
                }
            }
            side[k] = to;
        }
        min = new Vector2(side[0], side[2]);
        max = new Vector2(side[1], side[3]);
        if (max.X - min.X < 0.3f || max.Y - min.Y < 0.3f) return true;
        var rect = Rect();
        var centre = (min + max) * 0.5f;
        if (blocks.Any(k => Overlaps(rect, k.Path.Points)))
        {
            _ctx.Notify("A room can't overlap the building: draw it beside it, against an outside wall, to add it on");
            return true;
        }
        if (Storey > 0 && !b.BlocksOn(Storey - 1).Any(k => k.Contains(centre)))
        {
            _ctx.Notify("A room upstairs stands on the storey below: draw it over the building");
            return true;
        }
        var shape = rect.Select(v => new PathPoint(v.X, v.Y)).ToList();
        var touching = blocks.Where(k => SharedLength(rect, k.Path.Points) >= 0.3f).Select(k => k.Part).ToList();
        if (touching.Count == 0)
        {
            int storey = Storey;
            Edit("Add room", x =>
            {
                x.Parts.Add(new BuildingPart { Points = shape, Storey = storey, Storeys = 1 });
                if (x.FootprintStoreys == 0 && storey >= x.Storeys) x.FootprintStoreys = x.FootprintTop;
                x.Storeys = Math.Max(x.Storeys, storey + 1);
            }, inherit: true);
            Selected = Building.RoomAt(Storey, centre) != null ? new Part(PartKind.Room, At: centre) : Part.None;
            _ctx.Notify($"A room on its own, part of {b.Name} on this storey: draw a room between it and the rest to join them up");
            return true;
        }
        // One outline for this storey round the room and every part it touches.
        var loop = shape;
        var shared = new List<(Vector2 A, Vector2 B)>();
        foreach (int part in touching)
        {
            var joined = JoinOutlines(loop, OutlineOf(b, part));
            if (joined == null)
            {
                _ctx.Notify("That room doesn't join the building into one outline (it touches at a corner, or closes round a gap): draw it along a wall");
                return true;
            }
            loop = joined.Value.Loop;
            shared.AddRange(joined.Value.Shared);
        }
        shared = MergeRuns(shared);
        JoinOn(loop, shared, touching);
        Selected = Building.RoomAt(Storey, centre) != null ? new Part(PartKind.Room, At: centre) : Part.None;
        _ctx.Notify(touching.Count > 1
            ? "Joined up on this storey: the walls between are inside walls now (delete one, or tick Open, to open the rooms up)"
            : "Added on this storey only: the wall between is an inside wall now (delete it, or tick Open, to open the rooms up)");
        return true;
    }

    /// <summary>Makes <paramref name="loop"/> this storey's outline in place of the touched parts' (each cut down to
    /// this storey first), with inside walls along the stretches they shared and the doors and windows moved over.</summary>
    void JoinOn(List<PathPoint> loop, List<(Vector2 A, Vector2 B)> shared, List<int> touching)
    {
        int k = Storey;
        float half = Building.WallThickness * 0.5f;
        bool open = OpenWalls;
        Edit("Add room", x =>
        {
            float h = x.StoreyHeight;
            var slices = touching.Select(p => Isolate(x, p, k)).Distinct().OrderBy(p => p).ToList();
            int target = slices[0];   // the footprint, if it's one, else the first part (the others are after it)
            var openings = new List<(WallOpening O, Vector2 At)>();
            foreach (int s in slices)
            {
                var path = PathMath.Flatten(OutlineOf(x, s), true);
                foreach (var o in OpeningsOf(x, s)) openings.Add((o, PathMath.Sample(path, o.Position, out _)));
            }
            foreach (int s in slices.Skip(1).OrderByDescending(s => s)) x.Parts.RemoveAt(s);
            var outline = OutlineOf(x, target);
            outline.Clear();
            outline.AddRange(loop);
            var targetOpenings = OpeningsOf(x, target);
            targetOpenings.Clear();
            var newPath = PathMath.Flatten(loop, true);
            bool outsideLeft = PathMath.SignedArea(newPath.Points) > 0;
            var inner = PathMath.Offset(newPath.Points, true, outsideLeft ? -half : half);
            foreach (var (s, en) in shared)
            {
                var dir = Vector2.Normalize(en - s);
                // The inside wall's ends go onto the inner face of the walls it meets, along its own line.
                Vector2 Onto(Vector2 p)
                {
                    Vector2 best = p;
                    float bestD = half * 2 + 0.05f;
                    for (int i = 0; i < inner.Count; i++)
                    {
                        Vector2 a = inner[i], c = inner[(i + 1) % inner.Count];
                        float ca = PathMath.Cross(dir, a - s), cc = PathMath.Cross(dir, c - s);
                        if (ca * cc > 0 || MathF.Abs(ca - cc) < 1e-6f) continue;
                        var hit = Vector2.Lerp(a, c, ca / (ca - cc));
                        float d = Vector2.Distance(hit, p);
                        if (d < bestD) (best, bestD) = (hit, d);
                    }
                    return best;
                }
                // Only where there isn't a wall there already (one left from before, or drawn on that line).
                Vector2 a0 = Onto(s), a1 = Onto(en);
                var existing = x.Interior.Where(w => w.Storey == k).Select(w => (w.Start, w.End)).ToList();
                var added = InteriorEditor.Uncovered(a0, a1, existing).Select(p => new InteriorWall { Storey = k, Start = p.Item1, End = p.Item2, Thickness = x.WallThickness, Open = open }).ToList();
                x.Interior.AddRange(added);
                // Doors and windows on that stretch go in whichever wall now stands there.
                foreach (var (o, at) in openings.ToList())
                {
                    if (Vector2.Distance(PathMath.ClosestOnSegment(at, s, en, out _), at) >= 1e-3f) continue;
                    var host = x.Interior.FirstOrDefault(w => w.Storey == k && Vector2.Distance(w.Start, w.End) > 1e-3f
                        && Vector2.Distance(PathMath.ClosestOnSegment(at, w.Start, w.End, out _), at) < 0.05f);
                    openings.Remove((o, at));
                    if (host == null) continue;
                    host.Openings.Add(new WallOpening
                    {
                        Position = Vector2.Dot(at - host.Start, Vector2.Normalize(host.End - host.Start)), Bottom = o.Bottom - k * h, Width = o.Width, Height = o.Height,
                        Shape = o.Shape, Count = o.Count, Spacing = o.Spacing,
                    });
                }
            }
            foreach (var (o, at) in openings)
            {
                o.Position = PathMath.ProjectU(newPath, at, out _);
                targetOpenings.Add(o);
            }
        }, inherit: true);
    }

    /// <summary>Cuts a block down to storey <paramref name="k"/>: what it had below and above stays as parts of their
    /// own (doors and windows going with their storeys). The block on storey k after: -1 for the footprint, or a
    /// part.</summary>
    static int Isolate(BuildingActor x, int part, int k)
    {
        float h = x.StoreyHeight;
        List<WallOpening> Take(List<WallOpening> from, int lo, int hi)
        {
            var taken = from.Where(o => o.Bottom >= lo * h - 0.01f && o.Bottom < hi * h - 0.01f).ToList();
            foreach (var o in taken) from.Remove(o);
            return taken;
        }
        int Add(List<PathPoint> pts, int from, int count, List<WallOpening> openings)
        {
            x.Parts.Add(new BuildingPart { Points = pts.ToList(), Storey = from, Storeys = count, Openings = openings });
            return x.Parts.Count - 1;
        }
        if (part < 0)
        {
            int top = x.FootprintTop;
            if (top <= 1) return -1;
            x.Storeys = Math.Max(x.Storeys, top);
            int slice = -1;
            if (k + 1 < top) Add(x.Footprint, k + 1, top - k - 1, Take(x.Openings, k + 1, top));
            if (k > 0) slice = Add(x.Footprint, k, 1, Take(x.Openings, k, k + 1));
            x.FootprintStoreys = k > 0 ? k : 1;
            return slice;
        }
        var p = x.Parts[part];
        int start = p.Storey, end = p.Storey + Math.Max(1, p.Storeys);
        if (end - start <= 1) return part;
        if (k + 1 < end) Add(p.Points, k + 1, end - k - 1, Take(p.Openings, k + 1, end));
        if (k > start)
        {
            int s = Add(p.Points, k, 1, Take(p.Openings, k, k + 1));
            p.Storeys = k - start;
            return s;
        }
        p.Storeys = 1;
        return part;
    }

    /// <summary>Two outlines touching along straight stretches of their edges as one outline (bends kept), and the
    /// stretches they shared; null when they don't share a stretch or don't make one loop (touching at a corner only,
    /// or closing round a gap).</summary>
    public static (List<PathPoint> Loop, List<(Vector2 A, Vector2 B)> Shared)? JoinOutlines(List<PathPoint> a, List<PathPoint> b, bool subtract = false)
    {
        // Taking b away from a: b run backwards, so the edges they share run the same way and cancel the same.
        var edges = new List<(Vector2 P, Vector2 Q, float Bend)>();
        foreach (var loop in new[] { Wound(a), subtract ? Reversed(Wound(b)) : Wound(b) })
            for (int i = 0; i < loop.Count; i++) edges.Add((loop[i].Position, loop[(i + 1) % loop.Count].Position, loop[i].Bend));
        // Straight edges split at every corner lying on them.
        var corners = edges.Select(e => e.P).ToList();
        var split = new List<(Vector2 P, Vector2 Q, float Bend)>();
        foreach (var e in edges)
        {
            var d = e.Q - e.P;
            float len2 = d.LengthSquared();
            if (len2 < 1e-8f) continue;
            if (MathF.Abs(e.Bend) > 1e-4f)
            {
                split.Add(e);
                continue;
            }
            var ts = corners.Select(c => (C: c, T: Vector2.Dot(c - e.P, d) / len2))
                .Where(c => c.T > 1e-4f && c.T < 1 - 1e-4f && Vector2.Distance(e.P + d * c.T, c.C) < 1e-3f)
                .Select(c => c.T).OrderBy(t => t).ToList();
            var prev = e.P;
            foreach (float t in ts)
            {
                var m = e.P + d * t;
                if (Vector2.Distance(m, prev) < 1e-3f) continue;
                split.Add((prev, m, 0f));
                prev = m;
            }
            split.Add((prev, e.Q, 0f));
        }
        // Edges running back over each other are where the two meet.
        var keep = Enumerable.Repeat(true, split.Count).ToArray();
        var shared = new List<(Vector2 A, Vector2 B)>();
        for (int i = 0; i < split.Count; i++)
            for (int j = i + 1; j < split.Count && keep[i]; j++)
                if (keep[j] && MathF.Abs(split[i].Bend) < 1e-4f && MathF.Abs(split[j].Bend) < 1e-4f
                    && Vector2.Distance(split[i].P, split[j].Q) < 1e-3f && Vector2.Distance(split[i].Q, split[j].P) < 1e-3f)
                {
                    keep[i] = keep[j] = false;
                    shared.Add((split[i].P, split[i].Q));
                }
        if (shared.Count == 0) return null;
        var rest = split.Where((_, i) => keep[i]).ToList();
        if (rest.Count < 3) return null;
        // Walk what's left round, from edge to edge.
        var result = new List<PathPoint>();
        var used = new bool[rest.Count];
        int cur = 0;
        while (true)
        {
            used[cur] = true;
            result.Add(new PathPoint(rest[cur].P.X, rest[cur].P.Y, rest[cur].Bend));
            int next = -1;
            for (int j = 0; j < rest.Count && next < 0; j++)
                if (!used[j] && Vector2.Distance(rest[j].P, rest[cur].Q) < 1e-3f) next = j;
            if (next < 0) break;
            cur = next;
        }
        if (used.Any(u => !u) || Vector2.Distance(rest[cur].Q, rest[0].P) >= 1e-3f) return null;
        return (Tidy(result), shared);
    }

    /// <summary>An outline going round the way with positive area (bends turned with it).</summary>
    static List<PathPoint> Wound(List<PathPoint> loop) =>
        PathMath.SignedArea(PathMath.Flatten(loop, true).Points) > 0 ? loop.ToList() : Reversed(loop);

    /// <summary>An outline going round the other way (bends turned with it).</summary>
    static List<PathPoint> Reversed(List<PathPoint> loop)
    {
        int n = loop.Count;
        var result = new List<PathPoint>(n);
        for (int j = 0; j < n; j++)
        {
            // Edge j of the reversed loop is edge n-2-j of the old one (the last: edge n-1), run backwards.
            var p = loop[n - 1 - j].Position;
            float bend = -loop[j == n - 1 ? n - 1 : n - 2 - j].Bend;
            result.Add(new PathPoint(p.X, p.Y, bend));
        }
        return result;
    }

    /// <summary>Joins pieces of line meeting end to end in a straight line into one.</summary>
    static List<(Vector2 A, Vector2 B)> MergeRuns(List<(Vector2 A, Vector2 B)> pieces)
    {
        var list = pieces.ToList();
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < list.Count && !merged; i++)
                for (int j = i + 1; j < list.Count && !merged; j++)
                {
                    var (a, b) = list[i];
                    var (c, d) = list[j];
                    var dir = Vector2.Normalize(b - a);
                    if (MathF.Abs(PathMath.Cross(dir, c - a)) > 1e-3f || MathF.Abs(PathMath.Cross(dir, d - a)) > 1e-3f) continue;
                    var ends = new[] { a, b, c, d };
                    bool touch = Vector2.Distance(b, c) < 1e-3f || Vector2.Distance(b, d) < 1e-3f || Vector2.Distance(a, c) < 1e-3f || Vector2.Distance(a, d) < 1e-3f;
                    if (!touch) continue;
                    var lo = ends.OrderBy(v => Vector2.Dot(v, dir)).First();
                    var hi = ends.OrderBy(v => Vector2.Dot(v, dir)).Last();
                    list[i] = (lo, hi);
                    list.RemoveAt(j);
                    merged = true;
                }
        }
        return list;
    }

    /// <summary>How much of a drawn rectangle's sides lie along an outline's edges.</summary>
    static float SharedLength(IReadOnlyList<Vector2> rect, IReadOnlyList<Vector2> loop)
    {
        float total = 0;
        for (int i = 0; i < rect.Count; i++)
        {
            Vector2 a = rect[i], b = rect[(i + 1) % rect.Count];
            float len = Vector2.Distance(a, b);
            if (len < 1e-3f) continue;
            var d = (b - a) / len;
            for (int j = 0; j < loop.Count; j++)
            {
                Vector2 p = loop[j], q = loop[(j + 1) % loop.Count];
                if (MathF.Abs(PathMath.Cross(d, p - a)) > 1e-3f || MathF.Abs(PathMath.Cross(d, q - a)) > 1e-3f) continue;
                float tp = Vector2.Dot(p - a, d), tq = Vector2.Dot(q - a, d);
                total += MathF.Max(0, MathF.Min(MathF.Max(tp, tq), len) - MathF.Max(MathF.Min(tp, tq), 0));
            }
        }
        return total;
    }

    /// <summary>Whether a drawn rectangle shares any area with an outline (touching along an edge doesn't count).</summary>
    static bool Overlaps(IReadOnlyList<Vector2> rect, IReadOnlyList<Vector2> loop)
    {
        if (loop.Count < 3 || rect.Count < 3) return false;
        if (rect.Any(p => PathMath.PointInPolygon(p, loop) && DistanceToLoop(p, loop) > 1e-3f)) return true;
        if (loop.Any(p => PathMath.PointInPolygon(p, rect) && DistanceToLoop(p, rect) > 1e-3f)) return true;
        // Lying right on top of each other (no corner inside, no crossing): a point well inside one, inside the other.
        if (PathMath.PointInPolygon(Inside(rect), loop) || PathMath.PointInPolygon(Inside(loop), rect)) return true;
        for (int i = 0; i < rect.Count; i++)
            for (int j = 0; j < loop.Count; j++)
            {
                Vector2 a = rect[i], b = rect[(i + 1) % rect.Count], c = loop[j], d = loop[(j + 1) % loop.Count];
                float d1 = PathMath.Cross(b - a, c - a), d2 = PathMath.Cross(b - a, d - a), d3 = PathMath.Cross(d - c, a - c), d4 = PathMath.Cross(d - c, b - c);
                if (d1 * d2 < -1e-6f && d3 * d4 < -1e-6f) return true;   // crossing through
            }
        return false;
    }

    static Vector2 Inside(IReadOnlyList<Vector2> loop) => BuildingActor.RoomMiddle(new FoundArea { Outline = loop.ToList() });

    // ---------------------------------------------------------------- moving whole rooms

    /// <summary>What dragging a room moves: a whole block (<see cref="Part"/>: its part, -1 the footprint) when the
    /// room fills it, or else (Part null) the room's own walls; and everything inside it that goes along: inside
    /// walls, zone and room settings, borders, floor holes and ramps (indices into the building's lists).</summary>
    public sealed record RoomMove(int? Part, int[] Storeys, List<int> Walls, List<int> Zones, List<int> Rooms, List<int> Borders, List<int> Holes, List<int> Ramps)
    {
        /// <summary>Where the room was picked (to keep it picked as it moves).</summary>
        public Vector2 At;
    }

    /// <summary>What a drag on the room at a point would move; null (and says why) when the room can't move on its
    /// own: it shares walls with the rooms round it, or it's against the outside walls of a block with other rooms.</summary>
    public RoomMove MoveOf(Vector2 at)
    {
        var b = Building;
        var room = b.RoomAt(Storey, at);
        if (room?.Block == null) return null;
        var block = room.Block;
        bool alone = Enumerable.Range(block.From, block.To - block.From).All(k => b.FoundRooms.Count(r => r.Storey == k && r.Block == block) <= 1);
        if (alone)
        {
            // The whole block, all its storeys, and what's in it.
            var area = block.Path.Points;
            bool In(int storey, Vector2 p) => block.On(storey) && PathMath.PointInPolygon(p, area);
            return Contents(block.Part, Enumerable.Range(block.From, block.To - block.From).ToArray(), In, null, at);
        }
        // A room standing free in a bigger one: its own walls and what's in it.
        var outline = room.Area.Outline;
        if (outline.Any(p => DistanceToLoop(p, block.Inner) < 0.01f))
        {
            _ctx.Notify("This room is against the outside walls, with other rooms beside it: drag the walls or the building's corners to change it");
            return null;
        }
        var own = new List<int>();
        foreach (int i in StoreyWalls())
        {
            var w = b.Interior[i];
            // Along its edge, half the wall's thickness out (the ends at its corners, that far out both ways).
            float reach = w.Thickness * 0.5f + 0.05f, corner = w.Thickness * 0.75f + 0.05f;
            if (DistanceToLoop(w.Start, outline) <= corner && DistanceToLoop(w.End, outline) <= corner && DistanceToLoop((w.Start + w.End) * 0.5f, outline) <= reach)
                own.Add(i);
        }
        foreach (int i in StoreyWalls())
        {
            if (own.Contains(i)) continue;
            var w = b.Interior[i];
            if (room.Contains((w.Start + w.End) * 0.5f)) continue;   // inside it: goes along
            foreach (int j in own)
            {
                var o = b.Interior[j];
                float reach = o.Thickness * 0.5f + w.Thickness * 0.5f + 0.05f;
                if (Vector2.Distance(PathMath.ClosestOnSegment(w.Start, o.Start, o.End, out _), w.Start) <= reach
                    || Vector2.Distance(PathMath.ClosestOnSegment(w.End, o.Start, o.End, out _), w.End) <= reach)
                {
                    _ctx.Notify("This room shares walls with the rooms round it: drag its walls to change it");
                    return null;
                }
            }
        }
        bool Inside(int storey, Vector2 p) => storey == Storey && room.Contains(p);
        return Contents(null, [Storey], Inside, own, at);
    }

    RoomMove Contents(int? part, int[] storeys, Func<int, Vector2, bool> inside, List<int> walls, Vector2 at)
    {
        var b = Building;
        static List<int> Where<T>(List<T> list, Func<T, bool> keep) => Enumerable.Range(0, list.Count).Where(i => keep(list[i])).ToList();
        var w = walls ?? new List<int>();
        w.AddRange(Where(b.Interior, x => inside(x.Storey, (x.Start + x.End) * 0.5f)).Where(i => !w.Contains(i)));
        return new RoomMove(part, storeys, w,
            Where(b.Zones, z => inside(z.Storey, z.Seed)),
            Where(b.Rooms, r => inside(r.Storey, r.Seed)),
            Where(b.Borders, z => z.Points.Count > 0 && inside(z.Storey, z.Points[0].Position)),
            Where(b.FloorHoles, f => f.Points.Count > 0 && inside(f.Storey, PathMath.Flatten(f.Points, true).Points.Aggregate(Vector2.Zero, (s, p) => s + p) / Math.Max(1, f.Points.Count))),
            Where(b.Ramps, r => inside(r.Storey, (r.Start + r.End) * 0.5f))) { At = at };
    }

    /// <summary>A drag's offset with the moved block's straight edges pulled onto other blocks' edge lines close by
    /// (so it can be put right against one, to join it).</summary>
    public Vector2 SnapRoomMove(RoomMove m, Positions from, Vector2 delta)
    {
        if (m.Part is not { } part || part + 1 >= from.Outlines.Count) return delta;
        var moved = from.Outlines[part + 1];
        float snap = MathF.Max(Building.WallThickness, 0.3f);
        float bestX = snap, bestZ = snap;
        Vector2 fix = Vector2.Zero;
        foreach (var other in StoreyBlocks)
        {
            if (other.Part == part) continue;
            var pts = other.Points;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 p = pts[i].Position, q = pts[(i + 1) % pts.Count].Position;
                for (int j = 0; j < moved.Count; j++)
                {
                    Vector2 a = moved[j].Position + delta, c = moved[(j + 1) % moved.Count].Position + delta;
                    if (MathF.Abs(p.X - q.X) < 1e-3f && MathF.Abs(a.X - c.X) < 1e-3f && MathF.Abs(p.X - a.X) < bestX)
                        (bestX, fix.X) = (MathF.Abs(p.X - a.X), p.X - a.X);
                    if (MathF.Abs(p.Y - q.Y) < 1e-3f && MathF.Abs(a.Y - c.Y) < 1e-3f && MathF.Abs(p.Y - a.Y) < bestZ)
                        (bestZ, fix.Y) = (MathF.Abs(p.Y - a.Y), p.Y - a.Y);
                }
            }
        }
        return delta + fix;
    }

    /// <summary>Puts what a room drag moves <paramref name="delta"/> from where it was in <paramref name="from"/>.</summary>
    public void MoveRoom(RoomMove m, Positions from, Vector2 delta)
    {
        var b = Building;
        static PathPoint Shift(PathPoint p, Vector2 d) => new(p.Position.X + d.X, p.Position.Y + d.Y, p.Bend);
        if (m.Part is { } part && OutlineOf(b, part) is { } outline && part + 1 < from.Outlines.Count)
        {
            var was = from.Outlines[part + 1];
            for (int i = 0; i < outline.Count && i < was.Count; i++) outline[i] = Shift(was[i], delta);
        }
        foreach (int i in m.Walls.Where(i => i < b.Interior.Count && i < from.Walls.Count))
        {
            b.Interior[i].Start = from.Walls[i].A + delta;
            b.Interior[i].End = from.Walls[i].B + delta;
        }
        foreach (int i in m.Zones.Where(i => i < b.Zones.Count && i < from.ZoneSeeds.Count)) b.Zones[i].Seed = from.ZoneSeeds[i] + delta;
        foreach (int i in m.Rooms.Where(i => i < b.Rooms.Count && i < from.RoomSeeds.Count)) b.Rooms[i].Seed = from.RoomSeeds[i] + delta;
        foreach (int i in m.Borders.Where(i => i < b.Borders.Count && i < from.Borders.Count)) b.Borders[i].Points = from.Borders[i].Select(p => Shift(p, delta)).ToList();
        foreach (int i in m.Holes.Where(i => i < b.FloorHoles.Count && i < from.Holes.Count)) b.FloorHoles[i].Points = from.Holes[i].Select(p => Shift(p, delta)).ToList();
        foreach (int i in m.Ramps.Where(i => i < b.Ramps.Count && i < from.Ramps.Count))
        {
            b.Ramps[i].Start = from.Ramps[i].A + delta;
            b.Ramps[i].End = from.Ramps[i].B + delta;
        }
        b.RerunConstruction();
        Selected = new Part(PartKind.Room, At: m.At + delta);
    }

    /// <summary>After a room drag: a block put over another goes back where it was (true); one put against another on
    /// this storey joins it, the walls between becoming inside walls.</summary>
    public bool SettleRoom(RoomMove m, Positions from, Vector2 delta)
    {
        if (m.Part is not { } part || OutlineOf(Building, part) is not { } outline) return false;
        var loop = PathMath.Flatten(outline, true).Points;
        foreach (int k in m.Storeys)
            if (Building.BlocksOn(k).Any(o => o.Part != part && Overlaps(loop, o.Path.Points)))
            {
                _ctx.Undo.Undo();
                _ctx.Notify("It can't go over another part of the building: put it beside one, against its wall, to join them");
                return true;
            }
        var touching = StoreyBlocks.Where(o => o.Part != part && SharedLength(loop, o.Path.Points) >= 0.3f).Select(o => o.Part).ToList();
        if (touching.Count == 0) return false;
        var joined = outline.ToList();
        var shared = new List<(Vector2 A, Vector2 B)>();
        foreach (int o in touching)
        {
            var j = JoinOutlines(joined, OutlineOf(Building, o));
            if (j == null) return false;   // touching at a corner only: left as it is
            joined = j.Value.Loop;
            shared.AddRange(j.Value.Shared);
        }
        var at = m.At + delta;
        JoinOn(joined, MergeRuns(shared), [part, .. touching]);
        Selected = Building.RoomAt(Storey, at) != null ? new Part(PartKind.Room, At: at) : Part.None;
        _ctx.Notify("Joined on to the building on this storey: the walls between are inside walls now (delete one, or tick Open, to open the rooms up)");
        return false;
    }

    // ---------------------------------------------------------------- snapping to the grid

    /// <summary>Puts every picked part on the grid (at its size, even with snapping off), one undo step: walls by both
    /// ends, wall ends, corners, border points and ramps by their points; floor holes, zone borders and whole rooms
    /// moved (keeping their shape) so their first corner is on it; doors and windows slid along their wall so their
    /// middles are on it.</summary>
    public void SnapSelectionToGrid()
    {
        if (!Active || _selection.Count == 0)
        {
            _ctx.Notify("Pick something to put on the grid");
            return;
        }
        float g = MathF.Max(1e-3f, _ctx.Settings.GridSize);
        float On(float v) => MathF.Round(v / g) * g;
        Vector2 Grid(Vector2 p) => new(On(p.X), On(p.Y));
        static PathPoint Shift(PathPoint p, Vector2 d) => new(p.Position.X + d.X, p.Position.Y + d.Y, p.Bend);
        // Along a wall: the middle onto a grid line across it (straight across the plan's axes), else whole steps.
        float Along(Vector2 start, Vector2 end, float u)
        {
            float len = Vector2.Distance(start, end);
            return len < 1e-4f ? u : OnGridAlong(start, (end - start) / len, u, g);
        }
        var parts = _selection.ToList();
        var rooms = parts.Where(p => p.Kind == PartKind.Room).Select(p => (p.At, Move: MoveOf(p.At))).Where(r => r.Move != null).ToList();
        var from = TakePositions();
        _ctx.Undo.Begin("Snap to grid");
        try
        {
            Edit("Snap to grid", b =>
            {
                foreach (var p in parts)
                    switch (p.Kind)
                    {
                        case PartKind.Wall when p.Index < b.Interior.Count:
                            b.Interior[p.Index].Start = Grid(b.Interior[p.Index].Start);
                            b.Interior[p.Index].End = Grid(b.Interior[p.Index].End);
                            break;
                        case PartKind.WallEnd when p.Index < b.Interior.Count:
                            if (p.Sub == 0) b.Interior[p.Index].Start = Grid(b.Interior[p.Index].Start);
                            else b.Interior[p.Index].End = Grid(b.Interior[p.Index].End);
                            break;
                        case PartKind.Corner when OutlineOf(b, p.Sub) is { } pts && p.Index < pts.Count:
                            pts[p.Index] = new PathPoint(On(pts[p.Index].Position.X), On(pts[p.Index].Position.Y), pts[p.Index].Bend);
                            break;
                        case PartKind.BorderPoint when p.Index < b.Borders.Count && p.Sub < b.Borders[p.Index].Points.Count:
                        {
                            var pts = b.Borders[p.Index].Points.ToList();
                            pts[p.Sub] = new PathPoint(On(pts[p.Sub].Position.X), On(pts[p.Sub].Position.Y), pts[p.Sub].Bend);
                            b.Borders[p.Index].Points = pts;
                            break;
                        }
                        case PartKind.Border when p.Index < b.Borders.Count && b.Borders[p.Index].Points.Count > 0:
                        {
                            var first = b.Borders[p.Index].Points[0].Position;
                            b.Borders[p.Index].Points = b.Borders[p.Index].Points.Select(q => Shift(q, Grid(first) - first)).ToList();
                            break;
                        }
                        case PartKind.Hole when p.Index < b.FloorHoles.Count && b.FloorHoles[p.Index].Points.Count > 0:
                        {
                            var first = b.FloorHoles[p.Index].Points[0].Position;
                            b.FloorHoles[p.Index].Points = b.FloorHoles[p.Index].Points.Select(q => Shift(q, Grid(first) - first)).ToList();
                            break;
                        }
                        case PartKind.Ramp when p.Index < b.Ramps.Count:
                            b.Ramps[p.Index].Start = Grid(b.Ramps[p.Index].Start);
                            b.Ramps[p.Index].End = Grid(b.Ramps[p.Index].End);
                            break;
                        case PartKind.Opening when p.Index < b.Interior.Count && p.Sub < b.Interior[p.Index].Openings.Count:
                        {
                            var w = b.Interior[p.Index];
                            var o = w.Openings[p.Sub];
                            o.Position = Along(w.Start, w.End, o.Position);
                            break;
                        }
                        case PartKind.OutsideOpening when OpeningsOf(b, p.Sub) is { } os && p.Index < os.Count:
                        {
                            var path = PathMath.Flatten(OutlineOf(b, p.Sub), true);
                            var o = os[p.Index];
                            var at = PathMath.Sample(path, o.Position, out var dir);
                            float u = Along(at, at + dir, 0f);
                            o.Position = Math.Clamp(o.Position + u, o.Width * 0.5f, path.Length - o.Width * 0.5f);
                            break;
                        }
                    }
            });
            // Whole rooms: moved so the first corner of what moves (its outline, or its first wall) is on the grid.
            foreach (var (at, move) in rooms)
            {
                Vector2? first = move.Part is { } part && part + 1 < from.Outlines.Count && from.Outlines[part + 1].Count > 0 ? from.Outlines[part + 1][0].Position
                    : move.Walls.Count > 0 && move.Walls[0] < from.Walls.Count ? from.Walls[move.Walls[0]].A : null;
                if (first is not { } f) continue;
                var delta = Grid(f) - f;
                if (delta.LengthSquared() < 1e-10f) continue;
                Edit("Snap to grid", _ => MoveRoom(move, from, delta));
            }
        }
        finally
        {
            _ctx.Undo.End();
        }
        _ctx.Notify(parts.Count == 1 ? $"On the {g:0.##} m grid" : $"{parts.Count} parts on the {g:0.##} m grid");
    }

    // ---------------------------------------------------------------- rooms walled off outside

    /// <summary>Areas walled off outside the building on this storey (inside walls closing an area against its outside
    /// walls, or on their own) become part of it, as if drawn with the room tool: the walls round them are its outside
    /// walls now. Run when walls are drawn or moved, and on going in (so older levels come right). True if any did.</summary>
    public bool TakeInWalledAreas()
    {
        if (!Active) return false;
        bool any = false;
        for (int guard = 0; guard < 16; guard++)
        {
            var b = Building;
            var blocks = StoreyBlocks;
            var lines = new List<(Vector2, Vector2)>();
            foreach (var block in blocks)
            {
                var pts = block.Path.Points;
                for (int i = 0; i < pts.Count; i++) lines.Add((pts[i], pts[(i + 1) % pts.Count]));
            }
            foreach (int i in StoreyWalls())
            {
                var w = b.Interior[i];
                if (!w.Open && Vector2.Distance(w.Start, w.End) > 1e-3f) lines.Add((w.Start, w.End));
            }
            var area = RoomFinder.Find(lines).FirstOrDefault(a => a.Holes.Count == 0 && a.Outline.Count >= 3
                && !blocks.Any(k => k.Contains(BuildingActor.RoomMiddle(a))) && MathF.Abs(a.Area) > 0.25f);
            if (area == null) break;
            if (Storey > 0 && !b.BlocksOn(Storey - 1).Any(k => k.Contains(BuildingActor.RoomMiddle(area)))) break;   // upstairs, over nothing
            if (!TakeIn(area.Outline)) break;
            any = true;
        }
        if (any) _ctx.Notify("The area your walls closed off outside the building is part of it now: its walls are outside walls, with a roof over it");
        return any;
    }

    bool TakeIn(List<Vector2> loop)
    {
        var b = Building;
        int k = Storey;
        var shape = Tidy(loop.Select(v => new PathPoint(v.X, v.Y)).ToList());
        var touching = StoreyBlocks.Where(o => SharedLength(loop, o.Path.Points) >= 0.3f).Select(o => o.Part).ToList();
        var joined = shape;
        var shared = new List<(Vector2 A, Vector2 B)>();
        foreach (int part in touching)
        {
            var j = JoinOutlines(joined, OutlineOf(b, part));
            if (j == null) return false;
            joined = j.Value.Loop;
            shared.AddRange(j.Value.Shared);
        }
        _ctx.Undo.Begin("Take in walled room");
        try
        {
            // Its walls are outside walls now.
            Edit("Take in walled room", x =>
            {
                for (int i = x.Interior.Count - 1; i >= 0; i--)
                {
                    var w = x.Interior[i];
                    if (w.Storey != k || w.Open) continue;
                    var keep = OffLine(w, loop);
                    if (keep == null) continue;
                    x.Interior.RemoveAt(i);
                    x.Interior.InsertRange(i, keep);
                }
                if (touching.Count == 0)
                {
                    x.Parts.Add(new BuildingPart { Points = shape, Storey = k, Storeys = 1 });
                    x.Storeys = Math.Max(x.Storeys, k + 1);
                }
            }, inherit: true);
            if (touching.Count > 0) JoinOn(joined, MergeRuns(shared), touching);
        }
        finally
        {
            _ctx.Undo.End();
        }
        return true;
    }

    // ---------------------------------------------------------------- deleting whole rooms

    /// <summary>Rooms picked when Delete was pressed (points in them), waiting for the menu that asks how: made empty
    /// space, merged into a room next door, or removed from the building. Null when nothing is being asked.</summary>
    public List<Vector2> RoomsToDelete { get; private set; }
    public void CancelRoomDelete() => RoomsToDelete = null;

    /// <summary>Whether every room at these points is empty space (<see cref="RoomInfo.Empty"/>).</summary>
    public bool AllEmpty(IEnumerable<Vector2> points) =>
        points.Select(p => Building.RoomAt(Storey, p)).All(r => r?.Info is { Empty: true });

    /// <summary>Makes the rooms at these points empty space, or rooms again: their walls stay, but no floor (on the ground
    /// storey), no lights, and the roof open over them (on the top storey). One undo step.</summary>
    public bool EmptyRooms(IReadOnlyList<Vector2> points, bool empty = true)
    {
        var b = Building;
        int k = Storey;
        var rooms = points.Select(p => b.RoomAt(k, p)).Where(r => r != null && (r.Info?.Empty ?? false) != empty).Distinct().ToList();
        if (rooms.Count == 0) return false;
        var seeds = rooms.Select(r => (Room: r, Seed: LabelPoint(r.Area))).ToList();
        string what = rooms.Count == 1 ? rooms[0].Name : $"{rooms.Count} rooms";
        Edit(empty ? $"Empty {what}" : $"Fill {what}", x =>
        {
            foreach (var (room, seed) in seeds)
            {
                var info = x.Rooms.FirstOrDefault(r => r.Storey == k && room.Contains(r.Seed));
                if (info == null) x.Rooms.Add(info = new RoomInfo { Storey = k, Seed = seed });
                info.Empty = empty;
            }
        });
        _ctx.Notify(empty ? $"{what} {(rooms.Count == 1 ? "is" : "are")} empty space now: the walls stay (Empty in the room's details brings it back)"
            : $"{what} {(rooms.Count == 1 ? "is a room" : "are rooms")} again");
        return true;
    }

    /// <summary>The rooms next door a room can merge into (sharing wall with it on this storey), the most shared first,
    /// with how much wall: the stretches of it, on the walls' middle lines.</summary>
    public List<(FoundRoom Room, float Length, List<(Vector2 A, Vector2 B)> Shared)> MergeTargets(Vector2 at)
    {
        var b = Building;
        var room = b.RoomAt(Storey, at);
        if (room?.Block is not { } block || RoomLine(room, block) is not { } line) return [];
        var loop = line.Select(p => p.Position).ToList();
        return b.FoundRooms.Where(r => r != room && r.Storey == Storey && r.Block == block)
            .Select(r => (Room: r, Shared: RoomLine(r, block) is { } l ? SharedStretches(loop, l.Select(p => p.Position).ToList()) : []))
            .Select(r => (r.Room, Length: r.Shared.Sum(s => Vector2.Distance(s.A, s.B)), r.Shared))
            .Where(r => r.Length > 0.1f).OrderByDescending(r => r.Length).ToList();
    }

    /// <summary>Merges the room at a point into the room next door at another: the walls between them go (cut right
    /// where other walls meet them), its other walls stay; what was in it goes, and the room merged into keeps its
    /// name and settings.</summary>
    public bool MergeRoom(Vector2 at, Vector2 into)
    {
        var b = Building;
        var room = b.RoomAt(Storey, at);
        var target = b.RoomAt(Storey, into);
        if (room == null || target == null || room == target) return false;
        var next = MergeTargets(at).FirstOrDefault(t => t.Room == target);
        if (next.Room == null)
        {
            _ctx.Notify($"{room.Name} shares no wall with {target.Name}");
            return false;
        }
        string name = target.Name;
        int k = Storey;
        Edit($"Merge {room.Name} into {name}", x => ClearRoom(x, room, k, next.Shared, false));
        Selected = Building.RoomAt(k, into) != null ? new Part(PartKind.Room, At: into) : Part.None;
        _ctx.Notify($"{room.Name} merged into {name} (the walls between them are gone)");
        return true;
    }

    /// <summary>Why the room at a point can't be removed from the building (null: it can; see <see cref="RemoveRoom"/>).</summary>
    public string WhyNotRemove(Vector2 at) => Remove(at, apply: false);

    /// <summary>Removes the room at a point from the building, on this storey, with its walls and everything in it: a
    /// room filling a part of its own takes that part (on this storey); one against the outside walls with rooms beside
    /// it cuts the outline back round it (the walls it shared become outside walls); one standing free inside another
    /// takes its walls away (its floor joins that room's). Refused, with why, where none of those fits (one with rooms
    /// all round it: make it empty or merge it instead).</summary>
    public bool RemoveRoom(Vector2 at)
    {
        var why = Remove(at, apply: true);
        if (why != null) _ctx.Notify(why);
        return why == null;
    }

    string Remove(Vector2 at, bool apply)
    {
        var b = Building;
        var room = b.RoomAt(Storey, at);
        if (room?.Block is not { } block) return "There's no room there";
        int k = Storey;
        var line = RoomLine(room, block);
        if (line == null) return "That room's outline couldn't be worked out: delete its walls instead";
        var allRound = Edges(line.Select(p => p.Position).ToList());
        bool alone = b.FoundRooms.Count(r => r.Storey == k && r.Block == block) == 1;
        bool againstOutside = room.Area.Outline.Any(p => DistanceToLoop(p, block.Inner) < 0.01f);
        bool free = !againstOutside && b.FoundRooms.Any(r => r != room && r.Storey == k && r.Area.Holes.Any(hh => PathMath.PointInPolygon(BuildingActor.RoomMiddle(room.Area), hh)));
        string undo = $"Remove {room.Name}";

        if (alone)
        {
            if (block.Part < 0 && k == 0) return "That's the whole ground floor of the building: delete the building itself (leave it and press Delete)";
            if (!apply) return null;
            Edit(undo, x =>
            {
                ClearRoom(x, room, k, allRound, true);
                int slice = Isolate(x, block.Part, k);
                if (slice >= 0) x.Parts.RemoveAt(slice);
                else x.FootprintStoreys = Math.Max(1, k);   // the footprint's top storey (k > 0): it stops under it
            });
            Selected = Part.None;
            _ctx.Notify($"{room.Name} removed (that part of the building, on this storey)");
            return null;
        }
        if (free)
        {
            if (!apply) return null;
            Edit(undo, x => ClearRoom(x, room, k, allRound, true));
            Selected = Part.None;
            _ctx.Notify($"{room.Name} removed: its floor is part of the room round it now");
            return null;
        }
        if (!againstOutside) return "That room has rooms all round it, so the building can't go round it: make it empty space or merge it instead";
        // Against the outside walls: this storey's outline is cut back round it.
        var cut = JoinOutlines(OutlineOf(b, block.Part), line, subtract: true);
        if (cut == null) return "Removing that room would split the building in two (or leave it touching at a corner): make it empty space or merge it instead";
        if (!apply) return null;
        var loop = cut.Value.Loop;
        Edit(undo, x =>
        {
            ClearRoom(x, room, k, allRound, true);
            int slice = Isolate(x, block.Part, k);
            var oldPath = PathMath.Flatten(OutlineOf(x, slice), true);
            var openings = OpeningsOf(x, slice).Select(o => (O: o, At: PathMath.Sample(oldPath, o.Position, out _))).ToList();
            var outline = OutlineOf(x, slice);
            outline.Clear();
            outline.AddRange(loop);
            var newPath = PathMath.Flatten(loop, true);
            var kept = OpeningsOf(x, slice);
            kept.Clear();
            foreach (var (o, p) in openings)
            {
                float u = PathMath.ProjectU(newPath, p, out float d);
                if (d > 1e-3f || room.Contains(p)) continue;   // in the walls that went
                o.Position = u;
                kept.Add(o);
            }
        });
        Selected = Part.None;
        _ctx.Notify($"{room.Name} removed: the building's outline goes round where it was, on this storey");
        return null;
    }

    /// <summary>What goes with a room on its storey: its settings, borders, holes and ramps in it, walls in it, and the
    /// stretches of walls along it given (past: on through the corners, where the walls round it all go).</summary>
    static void ClearRoom(BuildingActor x, FoundRoom room, int k, List<(Vector2 A, Vector2 B)> along, bool past)
    {
        bool Inside(Vector2 p) => room.Contains(p);
        x.Zones.RemoveAll(z => z.Storey == k && Inside(z.Seed));
        x.Rooms.RemoveAll(r => r.Storey == k && Inside(r.Seed));
        x.Borders.RemoveAll(z => z.Storey == k && z.Points.Count > 0 && Inside(z.Points[0].Position));
        x.FloorHoles.RemoveAll(f => f.Storey == k && f.Points.Count > 0 && Inside(Centre(f.Points.Select(p => p.Position).ToList())));
        x.Ramps.RemoveAll(r => r.Storey == k && Inside((r.Start + r.End) * 0.5f));
        for (int i = x.Interior.Count - 1; i >= 0; i--)
        {
            var w = x.Interior[i];
            if (w.Storey != k) continue;
            if (Inside((w.Start + w.End) * 0.5f))
            {
                x.Interior.RemoveAt(i);
                continue;
            }
            // Along its outline: that stretch goes, the rest stays (it may divide other rooms).
            var keep = OffStretches(w, along, past);
            if (keep == null) continue;
            x.Interior.RemoveAt(i);
            x.Interior.InsertRange(i, keep);
        }
    }

    /// <summary>A room's outline on the walls' middle lines (out from its floor's edge by half of whatever wall stands
    /// there: an outside wall, an inside wall, or nothing at an open wall or border); null if it can't be made.</summary>
    List<PathPoint> RoomLine(FoundRoom room, BuildingBlock block)
    {
        var b = Building;
        var loop = room.Area.Outline;
        int n = loop.Count;
        if (n < 3) return null;
        float Depth(Vector2 p, Vector2 q)
        {
            var mid = (p + q) * 0.5f;
            if (DistanceToLoop(mid, block.Inner) < 2e-3f && DistanceToLoop(p, block.Inner) < 2e-3f) return b.WallThickness * 0.5f;
            var d = PathMath.Dir(p, q);
            foreach (int i in StoreyWalls())
            {
                var w = b.Interior[i];
                if (w.Open || Vector2.Distance(w.Start, w.End) < 1e-3f) continue;
                if (MathF.Abs(PathMath.Cross(d, PathMath.Dir(w.Start, w.End))) > 1e-3f) continue;
                float dist = Vector2.Distance(PathMath.ClosestOnSegment(mid, w.Start, w.End, out _), mid);
                if (MathF.Abs(dist - w.Thickness * 0.5f) < 3e-3f) return w.Thickness * 0.5f;
            }
            return 0f;
        }
        List<Vector2> Out(float side)
        {
            var result = new List<Vector2>(n);
            for (int i = 0; i < n; i++)
            {
                var prev = loop[(i - 1 + n) % n];
                var p = loop[i];
                var next = loop[(i + 1) % n];
                var d0 = PathMath.Dir(prev, p);
                var d1 = PathMath.Dir(p, next);
                var o0 = PathMath.Left(d0) * (side * Depth(prev, p));
                var o1 = PathMath.Left(d1) * (side * Depth(p, next));
                float den = PathMath.Cross(d0, d1);
                result.Add(MathF.Abs(den) < 1e-6f ? p + (o0.LengthSquared() >= o1.LengthSquared() ? o0 : o1) : p + o0 + d0 * (PathMath.Cross(o1 - o0, d1) / den));
            }
            return result;
        }
        // Out is whichever side makes it bigger (it depends on which way round the outline goes).
        float area = MathF.Abs(PathMath.SignedArea(loop));
        var line = Out(1f);
        if (MathF.Abs(PathMath.SignedArea(line)) < area - 1e-4f) line = Out(-1f);
        if (MathF.Abs(PathMath.SignedArea(line)) < area - 1e-4f) return null;
        return Tidy(line.Select(v => new PathPoint(v.X, v.Y)).ToList());
    }

    /// <summary>What's left of a wall off a loop's edges (null: none of it lies along them).</summary>
    static List<InteriorWall> OffLine(InteriorWall w, List<Vector2> loop) => OffStretches(w, Edges(loop), true);

    static List<(Vector2 A, Vector2 B)> Edges(List<Vector2> loop) =>
        Enumerable.Range(0, loop.Count).Select(j => (loop[j], loop[(j + 1) % loop.Count])).ToList();

    /// <summary>What's left of a wall off some stretches lying along it (null: none do). Past: each stretch takes the
    /// wall on past its ends by half the wall's thickness (through a corner whose other wall goes too); otherwise the
    /// wall is cut right at them (at a junction whose other wall stays).</summary>
    static List<InteriorWall> OffStretches(InteriorWall w, List<(Vector2 A, Vector2 B)> stretches, bool past)
    {
        float len = Vector2.Distance(w.Start, w.End);
        if (len < 1e-3f) return null;
        var d = (w.End - w.Start) / len;
        float reach = w.Thickness * 0.5f + 0.02f, beyond = past ? reach : 0f;
        var covered = new List<(float, float)>();
        foreach (var (a, c) in stretches)
        {
            if (MathF.Abs(PathMath.Cross(d, a - w.Start)) > reach || MathF.Abs(PathMath.Cross(d, c - w.Start)) > reach) continue;
            if (MathF.Abs(PathMath.Cross(d, PathMath.Dir(a, c))) > 1e-3f) continue;
            float t0 = Vector2.Dot(a - w.Start, d), t1 = Vector2.Dot(c - w.Start, d);
            float lo = MathF.Max(MathF.Min(t0, t1) - beyond, 0), hi = MathF.Min(MathF.Max(t0, t1) + beyond, len);
            if (hi - lo > 0.05f) covered.Add((lo, hi));
        }
        if (covered.Count == 0) return null;
        covered.Sort();
        var keep = new List<InteriorWall>();
        float at = 0;
        foreach (var (lo, hi) in covered)
        {
            if (lo - at > 0.1f) keep.Add(Piece(w, w.Start + d * at, w.Start + d * lo, w.Open));
            at = MathF.Max(at, hi);
        }
        if (len - at > 0.1f) keep.Add(Piece(w, w.Start + d * at, w.End, w.Open));
        return keep;
    }

    /// <summary>Where two loops' edges run along each other (on the same line, overlapping): the stretches of a's
    /// edges they share.</summary>
    static List<(Vector2 A, Vector2 B)> SharedStretches(List<Vector2> a, List<Vector2> b)
    {
        const float tolerance = 0.02f;
        var shared = new List<(Vector2, Vector2)>();
        foreach (var (p, q) in Edges(a))
        {
            float len = Vector2.Distance(p, q);
            if (len < 1e-3f) continue;
            var d = (q - p) / len;
            foreach (var (r, s) in Edges(b))
            {
                if (MathF.Abs(PathMath.Cross(d, r - p)) > tolerance || MathF.Abs(PathMath.Cross(d, s - p)) > tolerance) continue;
                float t0 = Vector2.Dot(r - p, d), t1 = Vector2.Dot(s - p, d);
                float lo = MathF.Max(MathF.Min(t0, t1), 0), hi = MathF.Min(MathF.Max(t0, t1), len);
                if (hi - lo > 0.05f) shared.Add((p + d * lo, p + d * hi));
            }
        }
        return shared;
    }

    static Vector2 Centre(List<Vector2> loop) => loop.Count == 0 ? Vector2.Zero : loop.Aggregate(Vector2.Zero, (s, p) => s + p) / loop.Count;

    /// <summary>Drops points on top of the one before and points in the middle of a straight run.</summary>
    static List<PathPoint> Tidy(List<PathPoint> pts)
    {
        bool changed = true;
        while (changed && pts.Count > 3)
        {
            changed = false;
            for (int j = 0; j < pts.Count && pts.Count > 3; j++)
            {
                int pj = (j - 1 + pts.Count) % pts.Count, nj = (j + 1) % pts.Count;
                PathPoint prev = pts[pj], cur = pts[j], next = pts[nj];
                if (Vector2.Distance(prev.Position, cur.Position) < 1e-3f)
                {
                    pts[pj] = prev with { Bend = cur.Bend };
                    pts.RemoveAt(j);
                    changed = true;
                    break;
                }
                var d0 = cur.Position - prev.Position;
                var d1 = next.Position - cur.Position;
                if (MathF.Abs(prev.Bend) < 1e-4f && MathF.Abs(cur.Bend) < 1e-4f && d0.LengthSquared() > 1e-8f && d1.LengthSquared() > 1e-8f &&
                    MathF.Abs(PathMath.Cross(Vector2.Normalize(d0), Vector2.Normalize(d1))) < 1e-4f && Vector2.Dot(d0, d1) > 0)
                {
                    pts.RemoveAt(j);
                    changed = true;
                    break;
                }
            }
        }
        return pts;
    }

    /// <summary>Whether a loop doesn't touch itself anywhere but at its corners.</summary>
    static bool Simple(IReadOnlyList<Vector2> loop)
    {
        int n = loop.Count;
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                if (j == i + 1 || (i == 0 && j == n - 1)) continue;
                Vector2 a = loop[i], b = loop[(i + 1) % n], c = loop[j], d = loop[(j + 1) % n];
                if (SegmentDistance(a, b, c, d) < 1e-3f) return false;
            }
        return true;
    }

    static float SegmentDistance(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        float d1 = PathMath.Cross(b - a, c - a), d2 = PathMath.Cross(b - a, d - a), d3 = PathMath.Cross(d - c, a - c), d4 = PathMath.Cross(d - c, b - c);
        if (d1 * d2 < 0 && d3 * d4 < 0) return 0f;
        return MathF.Min(MathF.Min(Vector2.Distance(PathMath.ClosestOnSegment(a, c, d, out _), a), Vector2.Distance(PathMath.ClosestOnSegment(b, c, d, out _), b)),
            MathF.Min(Vector2.Distance(PathMath.ClosestOnSegment(c, a, b, out _), c), Vector2.Distance(PathMath.ClosestOnSegment(d, a, b, out _), d)));
    }

    static float DistanceToLoop(Vector2 p, IReadOnlyList<Vector2> loop)
    {
        float best = float.MaxValue;
        for (int i = 0; i < loop.Count; i++)
            best = MathF.Min(best, Vector2.Distance(PathMath.ClosestOnSegment(p, loop[i], loop[(i + 1) % loop.Count], out _), p));
        return best;
    }

    /// <summary>The parts of the line a–b that no collinear segment already covers.</summary>
    public static List<(Vector2, Vector2)> Uncovered(Vector2 a, Vector2 b, IEnumerable<(Vector2 A, Vector2 B)> segments, float tolerance = 0.03f)
    {
        float length = Vector2.Distance(a, b);
        var result = new List<(Vector2, Vector2)>();
        if (length < 1e-3f) return result;
        var dir = (b - a) / length;
        var covered = new List<(float, float)>();
        foreach (var (p, q) in segments)
        {
            if (MathF.Abs(PathMath.Cross(dir, p - a)) > tolerance || MathF.Abs(PathMath.Cross(dir, q - a)) > tolerance) continue;
            float t0 = Vector2.Dot(p - a, dir), t1 = Vector2.Dot(q - a, dir);
            if (t0 > t1) (t0, t1) = (t1, t0);
            t0 = MathF.Max(t0, 0);
            t1 = MathF.Min(t1, length);
            if (t1 > t0) covered.Add((t0, t1));
        }
        covered.Sort();
        float at = 0;
        foreach (var (t0, t1) in covered)
        {
            if (t0 - at > 0.05f) result.Add((a + dir * at, a + dir * t0));
            at = MathF.Max(at, t1);
        }
        if (length - at > 0.05f) result.Add((a + dir * at, b));
        return result;
    }

    public void AddHole(Vector2 a, Vector2 c)
    {
        if (Storey == 0)
        {
            _ctx.Notify("Floor holes cut an upper storey's floor: go up a storey first (Page Up)");
            return;
        }
        var min = Vector2.Min(a, c);
        var max = Vector2.Max(a, c);
        int index = Building.FloorHoles.Count;
        Edit("Add floor hole", b => b.FloorHoles.Add(new FloorHole
        {
            Storey = Storey, Points = [new(min.X, min.Y), new(max.X, min.Y), new(max.X, max.Y), new(min.X, max.Y)],
        }));
        Selected = new Part(PartKind.Hole, index);
    }

    /// <summary>A ramp from <paramref name="a"/> to <paramref name="c"/>, its ends at the floor heights of the rooms
    /// they're in (so dragging from a low room into a raised one makes the slope between them).</summary>
    public void AddRamp(Vector2 a, Vector2 c, float width = 1.2f)
    {
        if (Vector2.Distance(a, c) < 0.3f) return;
        int index = Building.Ramps.Count;
        var ramp = new FloorRamp { Storey = Storey, Start = a, End = c, Width = width, StartHeight = FloorAt(a), EndHeight = FloorAt(c) };
        Edit("Add ramp", b => b.Ramps.Add(ramp));
        Selected = new Part(PartKind.Ramp, index);
        if (MathF.Abs(ramp.StartHeight - ramp.EndHeight) < 0.01f)
            _ctx.Notify("Both ends are at the same height: set its heights in Details, or raise a room's floor ([ and ])");
    }

    /// <summary>Raises (or with a negative <paramref name="by"/> lowers) the floor of the zone at a point.</summary>
    public void RaiseRoom(Vector2 at, float by)
    {
        if (Building.ZoneAt(Storey, at) is not { } zone) return;
        float old = Building.FloorLift(zone);
        SetRoomFloor(at, old + by, by > 0 ? "Raise floor" : "Lower floor");
        if (Building.ZoneAt(Storey, at) is { } now && MathF.Abs(Building.FloorLift(now) - (old + by)) > 0.01f)
            _ctx.Notify(Storey == 0 ? "That's as far as the floor goes (a metre under the ceiling)" : "Upper floors can only sink into the floor's thickness");
    }

    /// <summary>Sets the floor height of the zone at a point (kept in range; its slope kept), carrying the ramp ends
    /// that sat on its old floor so they stay joined to it.</summary>
    /// <summary>True (and says why) when a zone's floor comes from a room rising into it from the storey below.</summary>
    bool FromBelow(FoundZone zone, bool ceiling = false)
    {
        if (zone?.Below == null || (ceiling && !zone.Open)) return false;
        _ctx.Notify(zone.Open
            ? $"The room below rises through here: change its ceiling on the {StoreyName(zone.Below.Storey).ToLowerInvariant()}"
            : "This floor is the top of the room below: lower that room's ceiling to change it");
        return true;
    }

    public void SetRoomFloor(Vector2 at, float height, string undoName = "Floor height")
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || FromBelow(zone)) return;
        height = MathF.Round(Building.ClampFloorHeight(zone, height) * 100f) / 100f;
        if (MathF.Abs(height - Building.FloorLift(zone)) < 1e-4f) return;
        SetZoneShape(zone, height, zone.Info?.FloorSlope ?? Vector2.Zero, undoName);
    }

    /// <summary>Tilts the floor of the zone at a point so one edge of its outline is at <paramref name="height"/> while
    /// the far side stays where it is (dragging an edge up makes the zone a ramp; back level, it's flat again).</summary>
    public void SetEdgeHeight(Vector2 at, int edge, float height, string undoName = "Floor slope")
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || edge < 0 || edge >= zone.Area.Outline.Count || FromBelow(zone)) return;
        var (mid, n, depth) = EdgeFrame(zone.Area, edge);
        if (depth < 0.1f) return;
        var info = zone.Info;
        var g = info?.FloorSlope ?? Vector2.Zero;
        float f = info?.FloorHeight ?? 0f;
        var seed = info?.Seed ?? ZonePoint(zone);
        var far = mid + n * depth;
        float hFar = f + Vector2.Dot(g, far - seed);
        var slope = g - n * Vector2.Dot(g, n) + n * ((hFar - height) / depth);
        slope = new Vector2(MathF.Round(slope.X * 1e4f) / 1e4f, MathF.Round(slope.Y * 1e4f) / 1e4f);
        if (slope.Length() < 2e-3f) slope = Vector2.Zero;
        float level = hFar - Vector2.Dot(slope, far - seed);
        SetZoneShape(zone, MathF.Round(level * 1e3f) / 1e3f, slope, undoName);
    }

    /// <summary>Sets a zone's floor height (at its seed) and slope as one undo step; ramp ends that met the old floor
    /// move with it.</summary>
    void SetZoneShape(FoundZone zone, float height, Vector2 slope, string undoName)
    {
        var ends = new List<(FloorRamp Ramp, bool Start)>();
        foreach (var r in Building.Ramps)
        {
            if (r.Storey != Storey) continue;
            if (zone.Contains(r.Start) && MathF.Abs(r.StartHeight - Building.FloorSurfaceAt(zone, r.Start)) < 0.01f) ends.Add((r, true));
            if (zone.Contains(r.End) && MathF.Abs(r.EndHeight - Building.FloorSurfaceAt(zone, r.End)) < 0.01f) ends.Add((r, false));
        }
        var at = ZonePoint(zone);
        Edit(undoName, b =>
        {
            var info = EnsureInfo(b, zone);
            info.FloorHeight = height;
            info.FloorSlope = slope;
        }, after: ends.Count == 0 ? null : b =>
        {
            // On the rebuilt floor.
            if (b.ZoneAt(Storey, at) is not { } now) return;
            foreach (var (r, start) in ends)
            {
                float y = MathF.Round(b.FloorSurfaceAt(now, start ? r.Start : r.End) * 100f) / 100f;
                if (start) r.StartHeight = y;
                else r.EndHeight = y;
            }
        });
    }

    /// <summary>Sets the ceiling height (from the storey's floor) of the zone at a point: up to the storey's own ceiling
    /// (which clears it back to the default), down to a metre over its floor.</summary>
    public void SetRoomCeiling(Vector2 at, float height, string undoName = "Ceiling height")
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || FromBelow(zone, ceiling: true)) return;
        float full = Building.StoreyHeight - Building.FloorThickness, top = Building.CeilingTop(zone);
        height = MathF.Round(height * 100f) / 100f;
        if (!Building.RoofRisesOver(zone) && height > top + 0.05f)
            _ctx.Notify(Building.Roof == RoofShape.None ? "There's no roof to raise: the top storey is open to the sky"
                : "A sloped roof sits right on the top storey: set Roof to Flat to raise a room up through it");
        bool sloped = zone.Info is { } i && i.CeilingSlope.LengthSquared() > 1e-8f;
        // A sloping ceiling keeps its slope and moves as a whole (its seed may sit over the storey's ceiling). Above
        // the storey's ceiling the room rises into the storeys over it; at it, it's the storey's own.
        float value = sloped ? MathF.Max(height, Building.FloorHeightAt(zone, zone.Info.Seed) + 1f)
            : Math.Clamp(height, Building.FloorRange(zone).High + 1f, top);
        if (zone.Below != null && !sloped) value = MathF.Min(value, full);   // over a room from below: within this storey
        if (!sloped && MathF.Abs(value - full) < 0.02f) value = 0f;
        if (MathF.Abs(value - (zone.Info?.CeilingHeight ?? 0f)) < 1e-4f) return;
        Edit(undoName, b => EnsureInfo(b, zone).CeilingHeight = value);
    }

    /// <summary>Tilts a zone's ceiling by one edge: that edge's ceiling to <paramref name="height"/>, the far side of the
    /// zone staying where it is (like <see cref="SetEdgeHeight"/> for the floor). Back level, the ceiling is flat again.</summary>
    public void SetCeilingEdge(Vector2 at, int edge, float height, string undoName = "Ceiling slope")
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || edge < 0 || edge >= zone.Area.Outline.Count || FromBelow(zone, ceiling: true)) return;
        var (mid, n, depth) = EdgeFrame(zone.Area, edge);
        if (depth < 0.1f) return;
        float full = Building.StoreyHeight - Building.FloorThickness;
        height = Math.Clamp(height, Building.FloorHeightAt(zone, mid) + 1f, zone.Below != null ? full : Building.CeilingTop(zone));
        var info = zone.Info;
        var g = info?.CeilingSlope ?? Vector2.Zero;
        var seed = info?.Seed ?? ZonePoint(zone);
        var far = mid + n * depth;
        float hFar = info != null ? Building.CeilingPlane(info, far) : full;
        var slope = g - n * Vector2.Dot(g, n) + n * ((hFar - height) / depth);
        slope = new Vector2(MathF.Round(slope.X * 1e4f) / 1e4f, MathF.Round(slope.Y * 1e4f) / 1e4f);
        if (slope.Length() < 2e-3f) slope = Vector2.Zero;
        float level = MathF.Round((hFar - Vector2.Dot(slope, far - seed)) * 1e3f) / 1e3f;
        if (slope == Vector2.Zero && MathF.Abs(level - full) < 0.02f) level = 0f;   // level at the top: the storey's own
        Edit(undoName, b =>
        {
            var i = EnsureInfo(b, zone);
            i.CeilingSlope = slope;
            i.CeilingHeight = MathF.Max(0f, level);
        });
    }

    /// <summary>Builds the sloping zone at a point as steps, or back as a smooth slope.</summary>
    public void SetSteps(Vector2 at, bool steps)
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || (zone.Info?.Steps ?? false) == steps || FromBelow(zone)) return;
        Edit(steps ? "Make steps" : "Make slope", b => EnsureInfo(b, zone).Steps = steps);
    }

    /// <summary>The settings of a found zone, added (seeded at its middle) if it has none yet.</summary>
    FloorZone EnsureInfo(BuildingActor b, FoundZone zone)
    {
        if (zone.Info != null) return zone.Info;
        var info = new FloorZone { Storey = Storey, Seed = ZonePoint(zone) };
        b.Zones.Add(info);
        return info;
    }

    // ---------------------------------------------------------------- zones: loop cuts, insets, boxes

    /// <summary>The zones of this storey as they are now and their settings, to hand on to the pieces after a cut.</summary>
    public List<(FoundArea Area, FloorZone Info)> ZoneSnapshot() =>
        Building.FoundRooms.Where(r => r.Storey == Storey).SelectMany(r => r.Zones).Where(z => z.Info != null).Select(z => (z.Area, z.Info)).ToList();

    /// <summary>After a zone (or room) has been divided: every new piece without settings of its own gets a copy of
    /// what the zone it came from had, so cutting a raised or sloping floor leaves every piece as it was.</summary>
    public void InheritZones(List<(FoundArea Area, FloorZone Info)> before)
    {
        var b = Building;
        bool any = false;
        foreach (var z in b.FoundRooms.Where(r => r.Storey == Storey).SelectMany(r => r.Zones).ToList())
        {
            if (z.Info != null) continue;
            var mid = ZonePoint(z);
            var from = before.FirstOrDefault(o => o.Area.Contains(mid)).Info;
            if (from == null) continue;
            b.Zones.Add(new FloorZone
            {
                Storey = Storey, Seed = mid, Steps = from.Steps, FloorSlope = from.FloorSlope, CeilingSlope = from.CeilingSlope,
                // The same planes: their heights at the new seed.
                FloorHeight = from.FloorHeight + Vector2.Dot(from.FloorSlope, mid - from.Seed),
                CeilingHeight = from.CeilingSlope.LengthSquared() < 1e-8f ? from.CeilingHeight : b.CeilingPlane(from, mid),
            });
            any = true;
        }
        if (any) b.RerunConstruction();
    }

    /// <summary>The loop cut at a point: lines across the zone there, square to its edge nearest the point. One cut
    /// goes through the point (on the grid along that edge when <paramref name="snap"/>); more are spread evenly.</summary>
    public List<(Vector2 A, Vector2 B)> CutLines(Vector2 at, int count, bool snap)
    {
        var result = new List<(Vector2, Vector2)>();
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null) return result;
        var loops = new List<IReadOnlyList<Vector2>> { zone.Area.Outline };
        loops.AddRange(zone.Area.Holes);
        // The nearest edge, and the direction along it.
        Vector2 ea = default, dir = Vector2.UnitX;
        float best = float.MaxValue;
        foreach (var loop in loops)
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var c = loop[(i + 1) % loop.Count];
                if (Vector2.DistanceSquared(a, c) < 1e-6f) continue;
                float d = Vector2.Distance(at, PathMath.ClosestOnSegment(at, a, c, out _));
                if (d < best) (best, ea, dir) = (d, a, PathMath.Dir(a, c));
            }
        var positions = new List<float>();
        if (count <= 1)
        {
            // On the grid along the edge (for square rooms, the level's grid).
            float along = Vector2.Dot(at, dir);
            positions.Add((snap ? _ctx.Settings.SnapLength(along) : along) - Vector2.Dot(ea, dir));
        }
        else
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in zone.Area.Outline)
            {
                float t = Vector2.Dot(p - ea, dir);
                lo = MathF.Min(lo, t);
                hi = MathF.Max(hi, t);
            }
            for (int i = 1; i <= count; i++) positions.Add(lo + (hi - lo) * i / (count + 1));
        }
        foreach (float t in positions)
        {
            var spans = BuildingActor.LineSpans(loops, dir, Vector2.Dot(dir, ea) + t);
            var across = new Vector2(-dir.Y, dir.X);
            for (int j = 0; j + 1 < spans.Count; j += 2)
            {
                var (p, q) = (spans[j], spans[j + 1]);
                if (Vector2.Distance(p, q) < 0.05f) continue;
                // One cut: only the span the point is in (an L-shaped zone is cut on one side of its corner).
                if (count <= 1)
                {
                    float u = Vector2.Dot(at, across);
                    float u0 = Vector2.Dot(p, across), u1 = Vector2.Dot(q, across);
                    if (u < MathF.Min(u0, u1) - 0.01f || u > MathF.Max(u0, u1) + 0.01f) continue;
                }
                result.Add((p, q));
            }
        }
        return result;
    }

    /// <summary>Cuts the zone at a point (see <see cref="CutLines"/>): one undo step; the pieces keep its heights.</summary>
    public void LoopCut(Vector2 at, int count = 1, bool snap = true)
    {
        var lines = CutLines(at, count, snap);
        if (lines.Count == 0) return;
        AddBorders(lines.Count == 1 ? "Loop cut" : $"Loop cut ({lines.Count})",
            lines.Select(l => new ZoneBorder { Storey = Storey, Points = [new(l.A.X, l.A.Y), new(l.B.X, l.B.Y)] }).ToList());
    }

    /// <summary>The zone at a point's outline moved in by <paramref name="distance"/> (null if that leaves nothing, or
    /// pokes outside it).</summary>
    public List<Vector2> InsetLoop(Vector2 at, float distance)
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || distance < 0.05f) return null;
        var o = zone.Area.Outline;
        float area = MathF.Abs(PathMath.SignedArea(o));
        foreach (float sign in (ReadOnlySpan<float>)[-1f, 1f])
        {
            var loop = PathMath.Offset(o, true, sign * distance);
            if (loop.Count < 3) continue;
            float a = MathF.Abs(PathMath.SignedArea(loop));
            if (a >= area || a < 0.1f) continue;
            // Still the same way round and inside the zone (too deep an inset turns inside out).
            if (MathF.Sign(PathMath.SignedArea(loop)) != MathF.Sign(PathMath.SignedArea(o))) return null;
            if (loop.Any(p => !zone.Contains(p))) return null;
            return loop;
        }
        return null;
    }

    /// <summary>A zone inside the zone at a point, its outline moved in by <paramref name="distance"/> (Blender's
    /// inset): a platform, a pit, a soffit. It starts with the outer zone's heights.</summary>
    public void Inset(Vector2 at, float distance)
    {
        var loop = InsetLoop(at, distance);
        if (loop == null)
        {
            _ctx.Notify("Too deep an inset for that zone");
            return;
        }
        AddBorders("Inset", [new ZoneBorder { Storey = Storey, Closed = true, Points = loop.Select(p => new PathPoint(p.X, p.Y)).ToList() }]);
    }

    /// <summary>A rectangular zone between two corners (a platform in a corner, an alcove): its sides divide only the
    /// floor of the room it's in.</summary>
    public void AddZoneBox(Vector2 a, Vector2 c)
    {
        var min = Vector2.Min(a, c);
        var max = Vector2.Max(a, c);
        if (max.X - min.X < 0.2f || max.Y - min.Y < 0.2f) return;
        if (Building.RoomAt(Storey, (min + max) * 0.5f) == null)
        {
            _ctx.Notify("Draw a zone inside a room");
            return;
        }
        AddBorders("Add zone", [new ZoneBorder { Storey = Storey, Closed = true, Points = [new(min.X, min.Y), new(max.X, min.Y), new(max.X, max.Y), new(min.X, max.Y)] }]);
    }

    void AddBorders(string undoName, List<ZoneBorder> borders)
    {
        var before = ZoneSnapshot();
        int first = Building.Borders.Count;
        _ctx.Undo.Begin(undoName);
        try
        {
            _ctx.Undo.Modify(Building);
            Building.Borders.AddRange(borders);
            Building.RerunConstruction();
            InheritZones(before);
        }
        finally
        {
            _ctx.Undo.End();
        }
        Selected = Part.None;
        for (int i = first; i < Building.Borders.Count; i++) AddToSelection(new Part(PartKind.Border, i));
    }

    /// <summary>A new door or window, centred <paramref name="u"/> metres along an inside wall (<paramref name="wall"/>
    /// ≥ 0) or along a block's outside wall (<see cref="OutsideWall"/>: -1 the footprint's).</summary>
    public void AddOpening(int wall, float u, bool door, float? width = null)
    {
        var b = Building;
        var o = OpeningDefaults(wall, door);
        o.Position = u;
        if (width is { } wd) o.Width = wd;
        if (wall >= 0)
        {
            int index = b.Interior[wall].Openings.Count;
            Edit(door ? "Add door" : "Add window", x => x.Interior[wall].Openings.Add(o));
            Selected = new Part(PartKind.Opening, wall, index);
        }
        else
        {
            int part = OutsidePart(wall);
            if (OpeningsOf(b, part) is not { } list) return;
            o.Bottom += FloorHeight;
            int index = list.Count;
            Edit(door ? "Add door" : "Add window", x => OpeningsOf(x, part).Add(o));
            Selected = new Part(PartKind.OutsideOpening, index, part);
        }
    }

    // ---------------------------------------------------------------- doors and windows on the grid

    /// <summary>A distance u along a straight stretch (from start, unit dir) moved so its point is on the grid: on a
    /// stretch across the plan's axes, onto a grid line across it; on a slanting one, a whole number of steps from start.</summary>
    public static float OnGridAlong(Vector2 start, Vector2 dir, float u, float g)
    {
        float On(float v) => MathF.Round(v / g) * g;
        var c = start + dir * u;
        if (MathF.Abs(dir.X) < 1e-4f) return (On(c.Y) - start.Y) / dir.Y;
        if (MathF.Abs(dir.Y) < 1e-4f) return (On(c.X) - start.X) / dir.X;
        return On(u);
    }

    /// <summary>The straight stretch of a wall (an inside wall, or an outside wall as <see cref="OutsideWall"/>) that
    /// the point u along it is on: where it starts, which way it runs, and the u it runs between, less a margin at its
    /// ends a door or window keeps off (the walls meeting it there). Its point at u is Start + Dir * (u - Base).</summary>
    public (Vector2 Start, Vector2 Dir, float Base, float Lo, float Hi)? StretchOf(int wall, float u)
    {
        var b = Building;
        if (wall >= 0)
        {
            if (wall >= b.Interior.Count) return null;
            var w = b.Interior[wall];
            float len = Vector2.Distance(w.Start, w.End);
            if (len < 1e-3f) return null;
            return (w.Start, (w.End - w.Start) / len, 0f, 0.05f, len - 0.05f);
        }
        var path = OutsidePathOf(OutsidePart(wall));
        if (path.Count < 3) return null;
        for (int s = 0; s < path.Segments; s++)
        {
            if (u > path.SegmentU1(s) && s < path.Segments - 1) continue;
            Vector2 a = path.SegmentStart(s), c = path.SegmentEnd(s);
            if (Vector2.Distance(a, c) < 1e-3f) return null;
            // In from the corners by half the wall (the wall round the corner fills that); arcs' short pieces keep none.
            float margin = path.Smooth[s] || path.Smooth[(s + 1) % path.Count] ? 0f : b.WallThickness * 0.5f;
            return (a, PathMath.Dir(a, c), path.SegmentU0(s), path.SegmentU0(s) + margin, path.SegmentU1(s) - margin);
        }
        return null;
    }

    /// <summary>u along a wall onto the grid (see <see cref="OnGridAlong"/>), with grid snapping on; as it is with it off.</summary>
    public float OnGrid(int wall, float u)
    {
        var s = _ctx.Settings;
        if (!s.GridSnap || s.GridSize <= 0 || StretchOf(wall, u) is not { } st) return u;
        return st.Base + OnGridAlong(st.Start, st.Dir, u - st.Base, s.GridSize);
    }

    /// <summary>A door or window drawn along a wall from one point to another (u along it): its ends on the grid, kept
    /// to the straight stretch the first is on. Its middle and width; null if it's too narrow to be one (a click).</summary>
    public (float U, float Width)? DrawnOpening(int wall, float from, float to)
    {
        if (StretchOf(wall, from) is not { } st || st.Hi - st.Lo < MinOpening) return null;
        // An end on the grid past the stretch's end comes back a step (still on it), else to the end itself.
        var grid = _ctx.Settings;
        float step = grid.GridSnap ? grid.GridSize : 0f;
        float End(float u)
        {
            float v = OnGrid(wall, Math.Clamp(u, st.Lo, st.Hi));
            if (v > st.Hi + 1e-4f) v -= step;
            else if (v < st.Lo - 1e-4f) v += step;
            return Math.Clamp(v, st.Lo, st.Hi);
        }
        float a = End(from), c = End(to);
        if (MathF.Abs(c - a) < MinOpening - 1e-3f) return null;
        return ((a + c) * 0.5f, MathF.Abs(c - a));
    }

    /// <summary>The narrowest door or window that can be drawn.</summary>
    public const float MinOpening = 0.3f;

    /// <summary>A door or window's size for a wall (inside doors are narrower; windows sit at the facade's sill).</summary>
    public WallOpening OpeningDefaults(int wall, bool door)
    {
        var b = Building;
        if (door) return wall >= 0 ? new WallOpening { Width = _doorWidth ?? 0.9f, Height = 2.1f } : new WallOpening { Width = _doorWidth ?? 1.1f, Height = 2.2f };
        float height = MathF.Min(b.WindowHeight, b.StoreyHeight - b.FloorThickness - b.SillHeight - 0.1f);
        return wall >= 0
            ? new WallOpening { Width = 1.2f, Height = 1.0f, Bottom = 1.0f }
            : new WallOpening { Width = b.WindowWidth > 0.05f ? b.WindowWidth : 1.2f, Height = MathF.Max(0.3f, height), Bottom = b.SillHeight, Shape = b.WindowShape };
    }

    public static bool IsDoor(WallOpening o, float floor = 0) => o.Bottom - floor < 0.05f;

    /// <summary>Deletes the selected part (rooms are made by their walls: delete one of those instead).</summary>
    public bool DeleteSelected()
    {
        if (!Active || _selection.Count == 0) return false;
        var parts = _selection.Where(p => p.Kind is not (PartKind.Room or PartKind.None or PartKind.WallEnd or PartKind.BorderPoint)).ToList();
        // Corners picked along with other things (a box over a corner of the building) stay: they go only on their own.
        if (_selection.Any(p => p.Kind is not (PartKind.Corner or PartKind.Room or PartKind.None))) parts.RemoveAll(p => p.Kind == PartKind.Corner);
        if (parts.Count == 0)
        {
            if (_selection.Any(p => p.Kind == PartKind.Room))
            {
                // Rooms picked on their own: asked how (made empty, merged, or removed), in a menu.
                var points = _selection.Where(p => p.Kind == PartKind.Room).Select(p => p.At).Where(at => Building.RoomAt(Storey, at) != null).ToList();
                RoomsToDelete = points.Count > 0 ? points : null;
                return true;
            }
            _ctx.Notify("Wall ends and border points are moved, not deleted: pick the whole wall or border to delete it");
            return true;
        }
        var b0 = Building;
        if (parts.Where(p => p.Kind == PartKind.Corner).GroupBy(p => p.Sub).Any(g => g.Count() > (OutlineOf(b0, g.Key)?.Count ?? 0) - 3))
        {
            _ctx.Notify("An outline needs at least three corners");
            return true;
        }
        string name = parts.Count > 1 ? $"Delete {parts.Count} parts" : parts[0].Kind switch
        {
            PartKind.Wall => "Delete wall",
            PartKind.Border => "Delete zone border",
            PartKind.Opening => IsDoor(b0.Interior[parts[0].Index].Openings[parts[0].Sub]) ? "Delete door" : "Delete window",
            PartKind.OutsideOpening => IsDoor(OpeningsOf(b0, parts[0].Sub)[parts[0].Index], FloorHeight) ? "Delete door" : "Delete window",
            PartKind.Hole => "Delete floor hole",
            PartKind.Ramp => "Delete ramp",
            _ => "Delete corner",
        };
        // Highest index first in each list, so the others stay put; openings before the walls they're in.
        static void RemoveAll<T>(List<T> list, IEnumerable<int> indices)
        {
            foreach (int i in indices.Distinct().OrderByDescending(i => i))
                if (i >= 0 && i < list.Count) list.RemoveAt(i);
        }
        Edit(name, b =>
        {
            foreach (var g in parts.Where(p => p.Kind == PartKind.Opening).GroupBy(p => p.Index))
                RemoveAll(b.Interior[g.Key].Openings, g.Select(p => p.Sub));
            RemoveAll(b.Interior, Indices(parts, PartKind.Wall));
            foreach (var g in parts.Where(p => p.Kind == PartKind.OutsideOpening).GroupBy(p => p.Sub))
                if (OpeningsOf(b, g.Key) is { } list) RemoveAll(list, g.Select(p => p.Index));
            RemoveAll(b.FloorHoles, Indices(parts, PartKind.Hole));
            RemoveAll(b.Ramps, Indices(parts, PartKind.Ramp));
            RemoveAll(b.Borders, Indices(parts, PartKind.Border));
            foreach (var g in parts.Where(p => p.Kind == PartKind.Corner).GroupBy(p => p.Sub))
                if (OutlineOf(b, g.Key) is { } list) RemoveAll(list, g.Select(p => p.Index));
        });
        Selected = Part.None;
        return true;
    }

    static IEnumerable<int> Indices(IEnumerable<Part> parts, PartKind kind) => parts.Where(p => p.Kind == kind).Select(p => p.Index);

    /// <summary>Where the movable parts were (when a drag began).</summary>
    public sealed record Positions(List<(Vector2 A, Vector2 B)> Walls, List<List<PathPoint>> Borders, List<(Vector2 A, Vector2 B)> Ramps,
        List<List<PathPoint>> Holes, List<List<PathPoint>> Outlines, List<Vector2> ZoneSeeds, List<Vector2> RoomSeeds);

    public Positions TakePositions() => new(
        Building.Interior.Select(w => (w.Start, w.End)).ToList(),
        Building.Borders.Select(z => z.Points.ToList()).ToList(),
        Building.Ramps.Select(r => (r.Start, r.End)).ToList(),
        Building.FloorHoles.Select(h => h.Points.ToList()).ToList(),
        new[] { Building.Footprint }.Concat(Building.Parts.Select(p => p.Points)).Select(l => l.ToList()).ToList(),
        Building.Zones.Select(z => z.Seed).ToList(),
        Building.Rooms.Select(r => r.Seed).ToList());

    /// <summary>Where a picked corner, wall end or border point is (null for other parts).</summary>
    public Vector2? PointOf(Part p)
    {
        var b = Building;
        return p.Kind switch
        {
            PartKind.Corner when OutlineOf(b, p.Sub) is { } pts && p.Index < pts.Count => pts[p.Index].Position,
            PartKind.WallEnd when p.Index < b.Interior.Count => p.Sub == 0 ? b.Interior[p.Index].Start : b.Interior[p.Index].End,
            PartKind.BorderPoint when p.Index < b.Borders.Count && p.Sub < b.Borders[p.Index].Points.Count => b.Borders[p.Index].Points[p.Sub].Position,
            _ => null,
        };
    }

    /// <summary>Moves the picked walls, zone borders, ramps and floor holes by <paramref name="delta"/> from where they
    /// were in <paramref name="from"/>.</summary>
    public void MoveSelected(Positions from, Vector2 delta)
    {
        var b = Building;
        static PathPoint Shift(PathPoint p, Vector2 d) => new(p.Position.X + d.X, p.Position.Y + d.Y, p.Bend);
        foreach (var p in _selection)
            switch (p.Kind)
            {
                case PartKind.Wall when p.Index < from.Walls.Count && p.Index < b.Interior.Count:
                    b.Interior[p.Index].Start = from.Walls[p.Index].A + delta;
                    b.Interior[p.Index].End = from.Walls[p.Index].B + delta;
                    break;
                case PartKind.Border when p.Index < from.Borders.Count && p.Index < b.Borders.Count:
                    b.Borders[p.Index].Points = from.Borders[p.Index].Select(q => Shift(q, delta)).ToList();
                    break;
                case PartKind.Ramp when p.Index < from.Ramps.Count && p.Index < b.Ramps.Count:
                    b.Ramps[p.Index].Start = from.Ramps[p.Index].A + delta;
                    b.Ramps[p.Index].End = from.Ramps[p.Index].B + delta;
                    break;
                case PartKind.Hole when p.Index < from.Holes.Count && p.Index < b.FloorHoles.Count:
                    b.FloorHoles[p.Index].Points = from.Holes[p.Index].Select(q => Shift(q, delta)).ToList();
                    break;
                case PartKind.Corner when p.Sub + 1 < from.Outlines.Count && OutlineOf(b, p.Sub) is { } pts && p.Index < pts.Count && p.Index < from.Outlines[p.Sub + 1].Count:
                    pts[p.Index] = Shift(from.Outlines[p.Sub + 1][p.Index], delta);
                    break;
                case PartKind.WallEnd when p.Index < from.Walls.Count && p.Index < b.Interior.Count:
                    if (p.Sub == 0) b.Interior[p.Index].Start = from.Walls[p.Index].A + delta;
                    else b.Interior[p.Index].End = from.Walls[p.Index].B + delta;
                    break;
                case PartKind.BorderPoint when p.Index < from.Borders.Count && p.Index < b.Borders.Count && p.Sub < from.Borders[p.Index].Count:
                {
                    var pts = b.Borders[p.Index].Points.ToList();
                    pts[p.Sub] = Shift(from.Borders[p.Index][p.Sub], delta);
                    b.Borders[p.Index].Points = pts;
                    break;
                }
            }
        b.RerunConstruction();
    }

    /// <summary>Whether the selection has more than one part that <see cref="MoveSelected"/> moves.</summary>
    public bool MovesMany => _selection.Count(p => p.Kind is PartKind.Wall or PartKind.Border or PartKind.Ramp or PartKind.Hole
        or PartKind.Corner or PartKind.WallEnd or PartKind.BorderPoint) > 1;

    /// <summary>Tapers the zone at a point (its floor slopes to the zones inside it), or makes it flat again.</summary>
    public void SetTaper(Vector2 at, bool taper)
    {
        var zone = Building.ZoneAt(Storey, at);
        if (zone == null || (zone.Info?.Taper ?? false) == taper || FromBelow(zone)) return;
        if (taper && zone.Area.Holes.Count == 0) _ctx.Notify("A zone tapers to the zones inside it: inset it first (I)");
        Edit(taper ? "Taper floor" : "Flat floor", b => EnsureInfo(b, zone).Taper = taper);
    }

    /// <summary>The middle of an outline's edge, bowed out by its bend (where its round handle sits).</summary>
    public Vector2 EdgeApex(int edge, int part = -1)
    {
        var f = OutlineOf(Building, part);
        var a = f[edge].Position;
        var b = f[(edge + 1) % f.Count].Position;
        return (a + b) * 0.5f + PathMath.Left(PathMath.Dir(a, b)) * f[edge].Bend;
    }

    /// <summary>A new corner in the middle of an outline's edge (the edge's bend is dropped: both halves are straight).</summary>
    public void SplitEdge(int edge, int part = -1)
    {
        var f = OutlineOf(Building, part);
        var a = f[edge].Position;
        var b = f[(edge + 1) % f.Count].Position;
        Edit("Add corner", x =>
        {
            var o = OutlineOf(x, part);
            o[edge] = new PathPoint(a.X, a.Y);
            o.Insert(edge + 1, new PathPoint((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f));
        });
        Selected = new Part(PartKind.Corner, edge + 1, part);
    }

    /// <summary>The settings saved for a found room, if any.</summary>
    public RoomInfo InfoFor(FoundRoom room) => room?.Info;

    /// <summary>A short count for the viewport: "4 rooms · 9 walls · 3 doors".</summary>
    public string Summary()
    {
        if (!Active) return "";
        var b = Building;
        int rooms = Rooms.Count(), walls = StoreyWalls().Count(), ramps = b.Ramps.Count(r => r.Storey == Storey);
        int doors = StoreyWalls().Sum(i => b.Interior[i].Openings.Count(o => IsDoor(o)))
            + StoreyBlocks.Sum(k => k.Openings.Count(o => StoreyOf(o) == Storey && IsDoor(o, FloorHeight)));
        static string N(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
        int zones = Rooms.Sum(r => r.Zones.Count);
        string text = $"{N(rooms, "room")}  ·  {N(walls, "wall")}  ·  {N(doors, "door")}";
        if (zones > rooms) text += $"  ·  {N(zones, "zone")}";
        if (ramps > 0) text += $"  ·  {N(ramps, "ramp")}";
        return _selection.Count > 1 ? $"{_selection.Count} picked  ·  " + text : text;
    }
}
