using System.Numerics;
using ImGuiNET;
using Rat.Building;
using Rat.Editor.Gui;

namespace Rat.Editor;

/// <summary>
/// The viewport while inside a building: a plan of the storey drawn over the cut-away model (walls, rooms with their
/// names and areas, doors, windows, floor holes), the tools' mouse handling with snapping (to wall ends, onto walls
/// and the outside walls, to the grid, and to the toolbar's angle step from the last point), handles to drag, and the
/// bar along the top with the storey tabs.
/// </summary>
public sealed class InteriorView
{
    readonly EditorContext _ctx;
    readonly EditorCamera _camera;
    InteriorEditor In => _ctx.Interior;

    enum SnapKind { Free, Grid, Angle, Line, Point }

    readonly record struct Snap(Vector2 P, SnapKind Kind);

    enum Drag { None, Pending, End, Wall, Opening, Hole, Box, Corner, Bend, Ramp, RampEnd, Lift, Many, Marquee, Inset, Room }

    /// <summary>The up/down handles on the selection: a room's floor, ceiling and floor edges (which tilt it), a wall's
    /// top, a ramp's ends.</summary>
    enum Lift { None, Room, Ceiling, Edge, CeilingEdge, Wall, RampStart, RampEnd }

    /// <summary>A height handle; <see cref="Edge"/> is the room outline's edge for <see cref="Lift.Edge"/>.</summary>
    /// <summary>A height handle: where it's drawn, and (<see cref="Foot"/>) the spot on the floor or ceiling it sets, when
    /// it's drawn off to one side of it.</summary>
    readonly record struct LiftHandle(Lift Kind, Vector2 Screen, Vector2 Plan, float Height, int Edge = -1, Vector2? Foot = null);

    // The plan point under the mouse, and the snapped one.
    bool _onPlan;
    Vector2 _mouse;
    Snap _snap;
    float _mpp = 0.01f;   // metres per pixel at the plan

    // Drawing walls: a run of clicks, one undo step.
    bool _chain;
    int _chainWalls;
    Vector2 _chainLast;

    // Dragging.
    Drag _drag;
    Part _hover = Part.None;
    int _hoverEnd;   // 1: the selected wall's (or ramp's) start handle, 2: its end
    int _hoverCorner = -1, _hoverBend = -1;   // outline handles: a corner, an edge's bend
    int _hoverCornerPart = -1, _hoverBendPart = -1, _bendPart = -1;   // whose outline (-1: the footprint's)
    Part _hoverPoint = Part.None;   // a picked wall end or border point (or a point of a picked border)
    int _bendEdge;
    Vector2 _press;
    Part _pressPart;
    int _pressEnd;
    Vector2 _a0, _b0;
    readonly List<(int Wall, bool Start, Vector2 P0, bool Corner)> _attached = new();
    (Vector2 A, Vector2 B)? _slideA, _slideB;
    List<PathPoint> _hole0;
    FloorRamp _ramp0;

    // Height drags.
    Lift _hoverLift, _dragLift;
    int _hoverEdge = -1, _dragEdge = -1;
    float _lift0;
    // Every picked zone's floor and ceiling when a height drag began (they all move together).
    readonly List<(Vector2 At, float Floor, float Ceiling)> _lifts0 = new();

    // Picking: Shift held at the press (add/toggle), where the press was on screen; moving many parts at once.
    bool _shiftPress;
    Vector2 _pressScreen;
    InteriorEditor.Positions _many0;
    InteriorEditor.RoomMove _roomMove;
    Vector2 _roomDelta;

    // Zone tools: how many loop cuts at once, the cuts and inset under the mouse.
    int _cutCount = 1;
    List<(Vector2 A, Vector2 B)> _cutPreview;
    List<Vector2> _insetPreview;
    Vector2 _insetAt;
    float _insetDistance;

    // The zones before a run of walls, for handing their heights on to the pieces.
    List<(FoundArea, FloorZone)> _chainZones;
    Vector2 _liftMouse0, _liftAt;

    // Looking at the storey at an angle (heights show) rather than straight down.
    /// <summary>In the tilted view (T): kept while the camera keeps its angle (panning and zooming don't leave it).</summary>
    bool _tilted;
    float _tiltYaw, _tiltPitch;
    /// <summary>Which of the bar's views the camera is in now; turned away from both, it's free and the building whole.</summary>
    enum CameraView { Plan, Tilted, Free }
    CameraView _view;
    Vector2 _boxA;

    // Door/window placement preview: wall index (-1 = outside) and centre; where the mouse is along that wall.
    (int Wall, float U)? _target;
    float _targetAt;
    // A door/window being drawn (pressed on a wall, dragged along it): the wall and where along it it started.
    (int Wall, float From)? _drawOpening;
    float _drawOpeningTo;

    // Camera to come back to on leaving.
    BuildingActor _shownFor;
    int _shownStorey;
    Vector3 _savedPos;
    float _savedYaw, _savedPitch;
    Vector3 _savedPivot;

    public InteriorView(EditorContext ctx, EditorCamera camera)
    {
        _ctx = ctx;
        _camera = camera;
    }

    /// <summary>What the status bar says while inside.</summary>
    public string Hint => !In.Active ? null : In.Tool switch
    {
        InteriorTool.Wall => _chain
            ? "Click the next corner  ·  ending on a wall finishes the run  ·  double-click or Esc to stop  ·  Shift: no angle snap"
            : In.OpenWalls
                ? "Click to start an open wall: a line between rooms, nothing built  ·  O: solid walls"
                : "Click to start a wall: it snaps to the outside walls and other walls  ·  a closed area becomes a room  ·  O: open walls  ·  Esc leaves the building",
        InteriorTool.Room => In.OpenWalls
            ? "Drag a rectangle: open walls mark out a room in the same space, for its own floor and ceiling heights  ·  O: solid walls"
            : "Drag a rectangle to wall off a room (sides already walled are left as they are)  ·  O: open walls",
        InteriorTool.Door => "Click a wall to put a door in it, or drag along a wall to draw one that wide  ·  on the grid",
        InteriorTool.Window => "Click a wall to put a window in it, or drag along a wall to draw one that wide  ·  on the grid",
        InteriorTool.Hole => In.Storey == 0 ? "Floor holes cut an upper storey's floor: Page Up to go up" : "Drag a rectangle to cut a hole in this floor (stairwells)",
        InteriorTool.Ramp => "Drag from the low floor to the high one: the ramp's ends take the heights of the rooms they're in  ·  [ and ] raise or lower a room",
        InteriorTool.Cut => $"Click to cut the zone under the mouse across, square to its nearest edge  ·  + / -: {_cutCount} cut{(_cutCount == 1 ? "" : "s")}  ·  Shift: off the grid  ·  the pieces keep its heights",
        InteriorTool.Inset => "Drag from inside a zone to inset it: a zone within it with the same heights to start  ·  then lower the middle and tick Taper on the ring for a pit with sloping sides",
        InteriorTool.Zone => "Drag a rectangle inside a room for a zone of its own (a platform in a corner, an alcove)",
        _ => _hoverLift != Lift.None || _drag == Drag.Lift
            ? "Drag up or down to change the height  ·  Shift: no snapping  ·  T tilts the view to see it"
            : "Click to pick, Shift+click to add  ·  drag a room to move it  ·  Shift+drag to pick everything in a box  ·  middle-drag pans  ·  Shift+G: picked onto the grid  ·  a zone's handles set its floor, ceiling and (on each edge) its slope  ·  [ ] lower or raise  ·  T: tilt",
    };

    // ---------------------------------------------------------------- camera

    /// <summary>Follows entering and leaving: saves the camera and looks straight down at the storey, then puts it
    /// back on leaving.</summary>
    void FollowState()
    {
        if (In.Active && _shownFor != In.Building)
        {
            if (_shownFor == null)
            {
                _savedPos = _camera.Position;
                _savedYaw = _camera.View.Yaw;
                _savedPitch = _camera.View.Pitch;
                _savedPivot = _camera.Pivot;
            }
            _shownFor = In.Building;
            _shownStorey = In.Storey;
            FramePlan();
        }
        else if (!In.Active && _shownFor != null)
        {
            Cancel();
            _shownFor = null;
            _camera.Position = _savedPos;
            _camera.View.Yaw = _savedYaw;
            _camera.View.Pitch = _savedPitch;
            _camera.View.UpdateVectors();
            _camera.Pivot = _savedPivot;
        }
        else if (In.Active && _shownStorey != In.Storey)
        {
            // Another storey: the camera rises or drops with it.
            Cancel();
            var b = In.Building;
            float dy = (In.Storey - _shownStorey) * b.StoreyHeight * b.ActorTransform.Scale.Y;
            _camera.Position += new Vector3(0, dy, 0);
            _camera.Pivot += new Vector3(0, dy, 0);
            _shownStorey = In.Storey;
        }
    }

    /// <summary>In the plan view (over the storey, looking straight down) or the tilted view the storeys above and the
    /// roof are hidden, and the plan view is orthographic, sized to what perspective would show at the storey's plan
    /// (so the wheel, moving the camera, still zooms). As soon as the camera turns away from those (or goes below the
    /// storey's ceiling) the view is free: the bar shows neither, and the building is whole, roof and all.</summary>
    void FollowCamera()
    {
        var view = _camera.View;
        if (!In.Active)
        {
            view.OrthoHeight = 0f;
            _tilted = false;
            return;
        }
        float plan = In.ToWorld(Vector2.Zero, In.CutHeight).Y;
        float above = _camera.Position.Y - plan;
        static float Turn(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360f));
        if (_tilted && (above <= 0.01f || Turn(view.Yaw, _tiltYaw) > 0.5f || MathF.Abs(view.Pitch - _tiltPitch) > 0.5f)) _tilted = false;
        _view = _tilted ? CameraView.Tilted : above > 0.01f && view.Pitch <= -88f ? CameraView.Plan : CameraView.Free;
        In.CutAway = _view != CameraView.Free;
        In.OnFloor = _view != CameraView.Plan;
        view.OrthoHeight = _view == CameraView.Plan
            ? 2f * MathF.Max(0.5f, above) * MathF.Tan(view.Fov * MathF.PI / 360f) / MathF.Max(0.05f, -_camera.Forward.Y)
            : 0f;
    }

    /// <summary>Looks straight down at the storey, the building's front (its local -Z) at the top of the view.</summary>
    public void FramePlan()
    {
        if (!In.Active) return;
        var b = In.Building;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in b.Blocks.Count > 0 ? b.Blocks.SelectMany(k => k.Path.Points) : PathMath.Flatten(b.Footprint, true).Points)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        if (min.X > max.X) return;
        var centre = In.ToWorld((min + max) * 0.5f, In.CutHeight);
        var size = (max - min) * new Vector2(b.ActorTransform.Scale.X, b.ActorTransform.Scale.Z) + new Vector2(2f);
        float tan = MathF.Tan(_camera.View.Fov * MathF.PI / 360f);
        // A margin all round, and more at the top, where the bar sits over the view.
        float distance = MathF.Max(size.Y * 0.5f, size.X * 0.5f / MathF.Max(0.3f, _camera.View.Aspect)) / tan * 1.3f;
        var up = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, In.LocalToWorld) with { Y = 0 });
        _camera.View.Yaw = MathF.Atan2(up.Z, up.X) * 180f / MathF.PI;
        _camera.View.Pitch = _tilted ? -52f : -89f;
        _camera.View.UpdateVectors();
        var shift = _tilted ? Vector3.Zero : up * (distance * tan * 0.12f);
        _camera.Position = centre + shift - _camera.Forward * distance;
        _camera.Pivot = centre;
        (_tiltYaw, _tiltPitch) = (_camera.View.Yaw, _camera.View.Pitch);
        FollowCamera();
    }

    // ---------------------------------------------------------------- input

    /// <summary>Keeps the camera with going in, out and between storeys, and the view (plan, tilted, free) with the
    /// camera.</summary>
    public void Follow()
    {
        In.Validate();
        FollowState();
        FollowCamera();
    }

    /// <summary>Whether the camera is in the plan view, the tilted view, or neither.</summary>
    public bool InPlanView => _view == CameraView.Plan;
    public bool InTiltedView => _view == CameraView.Tilted;

    /// <summary>Handles the mouse over the viewport (when the camera isn't being moved).</summary>
    public void Update(ViewportState vp, bool mouseFree)
    {
        Follow();
        if (!In.Active) return;
        if (_chain && In.Tool != InteriorTool.Wall) EndChain();
        if (_drag == Drag.Box && In.Tool is not (InteriorTool.Room or InteriorTool.Hole or InteriorTool.Ramp or InteriorTool.Zone)) _drag = Drag.None;
        if (_drag == Drag.Inset && In.Tool != InteriorTool.Inset) _drag = Drag.None;
        if (In.Tool != InteriorTool.Cut) _cutPreview = null;
        if (In.Tool != InteriorTool.Inset) _insetPreview = null;

        var (o, d) = vp.MouseRay;
        _onPlan = In.PlanPoint(o, d, out _mouse);
        if (_onPlan)
        {
            var at = In.ToWorld(_mouse, In.PlanHeight);
            float depth = MathF.Max(0.1f, Vector3.Dot(at - _camera.Position, _camera.Forward));
            float s = In.Building.ActorTransform.Scale.X;
            _mpp = _camera.MetresPerPixel(depth, vp.Size.Y) / MathF.Max(0.01f, s);
        }
        if (In.Tool is not (InteriorTool.Door or InteriorTool.Window)) _drawOpening = null;
        if (!mouseFree && _drag == Drag.None && !_chain && _drawOpening == null) return;
        float tol = 9f * vp.Scale * _mpp;

        switch (In.Tool)
        {
            case InteriorTool.Select: UpdateSelect(vp, tol); break;
            case InteriorTool.Wall: UpdateWall(vp, tol); break;
            case InteriorTool.Room:
            case InteriorTool.Hole:
            case InteriorTool.Zone:
            case InteriorTool.Ramp: UpdateBox(vp, tol); break;
            case InteriorTool.Cut: UpdateCut(vp); break;
            case InteriorTool.Inset: UpdateInset(vp); break;
            case InteriorTool.Door:
            case InteriorTool.Window: UpdateOpening(vp, tol); break;
        }
    }

    static bool Clicked(ViewportState vp) => vp.Hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().KeyAlt;

    /// <summary>Stops whatever is half done (Esc). True if there was something.</summary>
    public bool Cancel()
    {
        bool any = _chain || _drag != Drag.None || _drawOpening != null;
        _drawOpening = null;
        if (_chain) EndChain();
        if (_drag is Drag.End or Drag.Wall or Drag.Opening or Drag.Hole or Drag.Corner or Drag.Bend or Drag.Ramp or Drag.RampEnd or Drag.Lift or Drag.Many or Drag.Room) In.EndChange();
        _insetPreview = null;
        _drag = Drag.None;
        return any;
    }

    // -- snapping

    Snap SnapPoint(Vector2 p, float tol, Vector2? from = null, int skipWall = -1)
    {
        var s = _ctx.Settings;
        var segments = In.Segments(skipWall);
        // Wall ends and the outline's corners.
        Vector2 best = p;
        float bestD = tol * 1.2f;
        foreach (var (a, b, _) in segments)
            foreach (var q in new[] { a, b })
            {
                float dist = Vector2.Distance(p, q);
                if (dist < bestD) (best, bestD) = (q, dist);
            }
        if (bestD < tol * 1.2f) return new Snap(best, SnapKind.Point);

        // From the last point: at the toolbar's angle steps (Shift: free), ending on a wall if one is near.
        Vector2? dir = null;
        if (from is { } f && s.AngleSnap && !ImGui.GetIO().KeyShift && Vector2.Distance(p, f) > tol)
        {
            float step = MathF.Max(1f, s.AngleStep) * MathF.PI / 180f;
            float angle = MathF.Round(MathF.Atan2(p.Y - f.Y, p.X - f.X) / step) * step;
            dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            p = f + dir.Value * Vector2.Dot(p - f, dir.Value);
        }
        bestD = tol;
        bool onLine = false;
        foreach (var (a, b, _) in segments)
        {
            Vector2 c;
            if (dir is { } dv && from is { } f0 && LineHit(f0, dv, a, b, out var x)) c = x;
            else
            {
                c = PathMath.ClosestOnSegment(p, a, b, out _);
                if (s.GridSnap && !ImGui.GetIO().KeyShift) c = AlongOnGrid(c, a, b);
            }
            float dist = Vector2.Distance(c, p);
            if (dist < bestD) (best, bestD, onLine) = (c, dist, true);
        }
        if (onLine) return new Snap(best, SnapKind.Line);
        if (dir is { } dd && from is { } f1)
            return new Snap(f1 + dd * s.SnapLength(Vector2.Dot(p - f1, dd)), SnapKind.Angle);
        if (s.GridSnap) return new Snap(new Vector2(s.SnapLength(p.X), s.SnapLength(p.Y)), SnapKind.Grid);
        return new Snap(p, SnapKind.Free);
    }

    /// <summary>A point on segment a–b moved along it onto the grid: on a line across the plan's axes, the other
    /// coordinate on a grid line; on a slanting one, a whole number of grid steps from a.</summary>
    Vector2 AlongOnGrid(Vector2 c, Vector2 a, Vector2 b)
    {
        var s = _ctx.Settings;
        float len = Vector2.Distance(a, b);
        if (len < 1e-4f) return c;
        var d = (b - a) / len;
        float t;
        if (MathF.Abs(d.X) < 1e-4f) t = (s.SnapLength(c.Y) - a.Y) / d.Y;
        else if (MathF.Abs(d.Y) < 1e-4f) t = (s.SnapLength(c.X) - a.X) / d.X;
        else t = s.SnapLength(Vector2.Dot(c - a, d));
        return a + d * Math.Clamp(t, 0f, len);
    }

    /// <summary>Where the line from <paramref name="o"/> along <paramref name="d"/> crosses segment a–b.</summary>
    static bool LineHit(Vector2 o, Vector2 d, Vector2 a, Vector2 b, out Vector2 hit)
    {
        hit = default;
        var e = b - a;
        float den = PathMath.Cross(d, e);
        if (MathF.Abs(den) < 1e-6f) return false;
        float u = PathMath.Cross(a - o, d) / den;
        if (u < -1e-4f || u > 1 + 1e-4f) return false;
        hit = a + e * Math.Clamp(u, 0f, 1f);
        return true;
    }

    // -- walls

    void UpdateWall(ViewportState vp, float tol)
    {
        if (!_onPlan) return;
        _snap = SnapPoint(_mouse, tol, _chain ? _chainLast : null);
        if (!Clicked(vp)) return;
        if (_chain && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            EndChain();
            return;
        }
        var p = _snap.P;
        if (!_chain)
        {
            _chain = true;
            _chainWalls = 0;
            _chainLast = p;
            return;
        }
        if (Vector2.Distance(_chainLast, p) < 0.05f) return;
        if (_chainWalls == 0)
        {
            _chainZones = In.ZoneSnapshot();
            In.BeginChange("Draw walls");
        }
        // Along a wall that's there already, only the stretch that isn't (one wall, not two on top of each other).
        foreach (var (a, c) in InteriorEditor.Uncovered(_chainLast, p, In.Segments().Select(x => (x.A, x.B))))
            if (!In.InOutsideWall((a + c) * 0.5f)) In.Building.Interior.Add(In.NewWall(a, c));
        In.Building.RerunConstruction();
        _chainWalls++;
        _chainLast = p;
        // Ending on a wall (or closing the run) finishes it.
        if (_snap.Kind is SnapKind.Line or SnapKind.Point) EndChain();
    }

    void EndChain()
    {
        if (_chain && _chainWalls > 0)
        {
            In.InheritZones(_chainZones);
            In.EndChange();
            In.TakeInWalledAreas();
        }
        _chain = false;
        _chainWalls = 0;
    }

    // -- rooms and floor holes

    void UpdateBox(ViewportState vp, float tol)
    {
        if (!_onPlan && _drag != Drag.Box) return;
        bool ramp = In.Tool == InteriorTool.Ramp;
        if (_onPlan) _snap = ramp ? GridPoint(_mouse, _drag == Drag.Box ? _boxA : null) : SnapPoint(_mouse, tol);
        if (_drag != Drag.Box)
        {
            if (Clicked(vp))
            {
                _drag = Drag.Box;
                _boxA = _snap.P;
            }
            return;
        }
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        _drag = Drag.None;
        if (ramp)
        {
            In.AddRamp(_boxA, _snap.P);
            return;
        }
        var size = Vector2.Abs(_snap.P - _boxA);
        if (size.X < 0.3f || size.Y < 0.3f) return;
        if (In.Tool == InteriorTool.Room) In.AddRoom(_boxA, _snap.P);
        else if (In.Tool == InteriorTool.Zone) In.AddZoneBox(_boxA, _snap.P);
        else In.AddHole(_boxA, _snap.P);
    }

    // -- zones: loop cuts and insets

    void UpdateCut(ViewportState vp)
    {
        _cutPreview = null;
        if (!_onPlan) return;
        bool snap = !ImGui.GetIO().KeyShift;
        _cutPreview = In.CutLines(_mouse, _cutCount, snap);
        if (Clicked(vp) && _cutPreview.Count > 0) In.LoopCut(_mouse, _cutCount, snap);
    }

    void UpdateInset(ViewportState vp)
    {
        if (_drag == Drag.Inset)
        {
            if (_onPlan)
            {
                float d = Vector2.Distance(_mouse, _press);
                _insetDistance = ImGui.GetIO().KeyShift ? d : MathF.Max(_ctx.Settings.SnapLength(d), 0f);
            }
            _insetPreview = In.InsetLoop(_insetAt, _insetDistance);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
            _drag = Drag.None;
            if (_insetPreview != null) In.Inset(_insetAt, _insetDistance);
            _insetPreview = null;
            return;
        }
        _insetPreview = null;
        if (!_onPlan || In.Building.ZoneAt(In.Storey, _mouse) == null || !Clicked(vp)) return;
        _drag = Drag.Inset;
        _press = _insetAt = _mouse;
        _insetDistance = 0;
    }

    /// <summary>A point on the grid (not onto walls: ramps run across rooms), at the angle step from
    /// <paramref name="from"/>.</summary>
    Snap GridPoint(Vector2 p, Vector2? from)
    {
        var s = _ctx.Settings;
        if (from is { } f && s.AngleSnap && !ImGui.GetIO().KeyShift && Vector2.Distance(p, f) > 1e-3f)
        {
            float step = MathF.Max(1f, s.AngleStep) * MathF.PI / 180f;
            float angle = MathF.Round(MathF.Atan2(p.Y - f.Y, p.X - f.X) / step) * step;
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            return new Snap(f + dir * s.SnapLength(Vector2.Dot(p - f, dir)), SnapKind.Angle);
        }
        return s.GridSnap ? new Snap(new Vector2(s.SnapLength(p.X), s.SnapLength(p.Y)), SnapKind.Grid) : new Snap(p, SnapKind.Free);
    }

    // -- doors and windows

    void UpdateOpening(ViewportState vp, float tol)
    {
        bool door = In.Tool == InteriorTool.Door;
        // Drawing one: along the wall it was started on, put in when the button comes up (a click: the usual width).
        if (_drawOpening is { } drawing)
        {
            if (_onPlan && In.StretchOf(drawing.Wall, drawing.From) is { } st)
                _drawOpeningTo = st.Base + Vector2.Dot(_mouse - st.Start, st.Dir);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
            _drawOpening = null;
            if (In.DrawnOpening(drawing.Wall, drawing.From, _drawOpeningTo) is { } drawn) In.AddOpening(drawing.Wall, drawn.U, door, drawn.Width);
            else if (_target is { } t) In.AddOpening(t.Wall, t.U, door);
            return;
        }
        _target = null;
        if (!_onPlan) return;
        var b = In.Building;
        // The nearest inside wall, else the outside wall.
        int best = -1;
        float bestD = float.MaxValue, bestU = 0;
        foreach (int i in In.StoreyWalls())
        {
            var w = b.Interior[i];
            if (w.Open) continue;   // nothing to put it in
            var c = PathMath.ClosestOnSegment(_mouse, w.Start, w.End, out float t);
            float dist = Vector2.Distance(c, _mouse);
            if (dist <= w.Thickness * 0.5f + tol && dist < bestD) (best, bestD, bestU) = (i, dist, t * Vector2.Distance(w.Start, w.End));
        }
        float width = In.OpeningDefaults(best, door).Width;
        if (best >= 0)
        {
            float length = Vector2.Distance(b.Interior[best].Start, b.Interior[best].End);
            if (length < width + 0.1f) return;
            _target = (best, Math.Clamp(In.OnGrid(best, bestU), width * 0.5f + 0.05f, length - width * 0.5f - 0.05f));
            _targetAt = bestU;
        }
        else
        {
            // The nearest outside wall of the blocks on this storey.
            FlatPath path = null;
            int part = -1;
            float u = 0, dist = float.MaxValue;
            foreach (var block in In.StoreyBlocks)
            {
                float bu = PathMath.ProjectU(block.Path, _mouse, out float bd);
                if (bd < dist) (path, part, u, dist) = (block.Path, block.Part, bu, bd);
            }
            if (path == null || path.Count < 3) return;
            width = In.OpeningDefaults(-1, door).Width;
            if (dist > b.WallThickness * 0.5f + tol) return;
            int outside = InteriorEditor.OutsideWall(part);
            _target = (outside, Math.Clamp(In.OnGrid(outside, u), width * 0.5f, path.Length - width * 0.5f));
            _targetAt = u;
        }
        // Pressed on a wall: drawn from there (or, let go where it was, put in at the usual width).
        if (Clicked(vp) && _target is { } t2) (_drawOpening, _drawOpeningTo) = ((t2.Wall, _targetAt), _targetAt);
    }

    // -- selecting and dragging

    void UpdateSelect(ViewportState vp, float tol)
    {
        var b = In.Building;
        if (_drag == Drag.None)
        {
            _hover = Part.None;
            _hoverEnd = 0;
            _hoverCorner = _hoverBend = -1;
            _hoverLift = Lift.None;
            _hoverEdge = -1;
            if (!vp.Hovered) return;
            var mouse = ImGui.GetIO().MousePos;
            foreach (var h in LiftHandles(vp))
                if (Vector2.Distance(mouse, h.Screen) < 10f * vp.Scale)
                {
                    _hoverLift = h.Kind;
                    _hoverEdge = h.Edge;
                    if (!Clicked(vp)) return;
                    _drag = Drag.Lift;
                    _dragLift = h.Kind;
                    _dragEdge = h.Edge;
                    _lift0 = h.Height;
                    _liftMouse0 = mouse;
                    _liftAt = h.Plan;
                    _lifts0.Clear();
                    foreach (var part in In.Selection)
                        if (In.ZoneOf(part) is { } z)
                            _lifts0.Add((InteriorEditor.ZonePoint(z), b.FloorLift(z), b.CeilingAt(z)));
                    In.BeginChange(h.Kind switch
                    {
                        Lift.Room => "Floor height", Lift.Ceiling => "Ceiling height", Lift.Edge => "Floor slope", Lift.CeilingEdge => "Ceiling slope",
                        Lift.Wall => "Wall height", _ => "Ramp height",
                    });
                    return;
                }
            if (!_onPlan) return;
            float handle = 8f * vp.Scale * _mpp;
            if (In.Selected.Kind is PartKind.Wall or PartKind.Ramp)
            {
                var (start, end) = In.Selected.Kind == PartKind.Wall
                    ? (b.Interior[In.Selected.Index].Start, b.Interior[In.Selected.Index].End)
                    : (b.Ramps[In.Selected.Index].Start, b.Ramps[In.Selected.Index].End);
                if (Vector2.Distance(_mouse, start) < handle) _hoverEnd = 1;
                else if (Vector2.Distance(_mouse, end) < handle) _hoverEnd = 2;
            }
            _hoverPoint = Part.None;
            if (_hoverEnd == 0)
                foreach (var (part, at) in PointHandles())
                    if (Vector2.Distance(_mouse, at) < handle)
                    {
                        _hoverPoint = part;
                        break;
                    }
            if (_hoverEnd == 0 && _hoverPoint.Kind == PartKind.None)
                foreach (var block in In.StoreyBlocks)
                    for (int i = 0; i < block.Points.Count && _hoverCorner < 0; i++)
                        if (Vector2.Distance(_mouse, block.Points[i].Position) < handle) (_hoverCorner, _hoverCornerPart) = (i, block.Part);
            if (_hoverEnd == 0 && _hoverCorner < 0 && _hoverPoint.Kind == PartKind.None)
                foreach (var block in In.StoreyBlocks)
                    for (int i = 0; i < block.Points.Count && _hoverBend < 0; i++)
                        if (Vector2.Distance(_mouse, In.EdgeApex(i, block.Part)) < handle) (_hoverBend, _hoverBendPart) = (i, block.Part);
            if (_hoverPoint.Kind != PartKind.None) _hover = _hoverPoint;
            else if (_hoverEnd == 0 && _hoverCorner < 0 && _hoverBend < 0) _hover = In.HitTest(_mouse, tol);
            if (!Clicked(vp)) return;
            if (_hoverBend >= 0 && ImGui.GetIO().KeyCtrl)
            {
                In.SplitEdge(_hoverBend, _hoverBendPart);
                return;
            }
            if (_hoverCorner >= 0) _hover = new Part(PartKind.Corner, _hoverCorner, _hoverCornerPart);
            _bendEdge = _hoverBend;
            _bendPart = _hoverBendPart;
            _press = _mouse;
            _pressScreen = ImGui.GetIO().MousePos;
            _pressEnd = _hoverEnd;
            _shiftPress = ImGui.GetIO().KeyShift;
            _pressPart = _hoverEnd != 0 ? In.Selected : _hover;
            // Shift on a picked wall's end handle picks that end (to move ends of several walls together).
            if (_shiftPress && _hoverEnd != 0 && In.Selected.Kind == PartKind.Wall)
            {
                _pressPart = new Part(PartKind.WallEnd, In.Selected.Index, _hoverEnd - 1);
                _pressEnd = 0;
            }
            // A press on one of several picked parts keeps them all (to move them together).
            if (_hoverEnd == 0 && !_shiftPress && !(In.IsSelected(_hover) && In.MovesMany)) In.Selected = _hover;
            _drag = Drag.Pending;
            return;
        }
        if (_drag == Drag.Pending)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                // A click: Shift adds or takes away; a plain click on one of many picks just it.
                if (_shiftPress && _pressPart.Kind == PartKind.WallEnd && new Part(PartKind.Wall, _pressPart.Index) is var whole && In.IsSelected(whole))
                {
                    In.AddToSelection(whole, toggle: true);   // the wall gives way to just its end
                    In.AddToSelection(_pressPart);
                }
                else if (_shiftPress) In.AddToSelection(_pressPart, toggle: true);
                else if (_pressEnd == 0) In.Selected = _pressPart;
                _drag = Drag.None;
                return;
            }
            if (Vector2.Distance(ImGui.GetIO().MousePos, _pressScreen) < 4f * vp.Scale) return;
            // A room dragged moves, whole (Shift: pick what's in a box instead).
            if (_pressEnd == 0 && _bendEdge < 0 && !_shiftPress && _pressPart.Kind == PartKind.Room && _onPlan && In.MoveOf(_pressPart.At) is { } move)
            {
                _roomMove = move;
                _roomDelta = Vector2.Zero;
                _many0 = In.TakePositions();
                In.BeginChange("Move room");
                _drag = Drag.Room;
                return;
            }
            if (_pressEnd == 0 && _bendEdge < 0 && (_shiftPress || _pressPart.Kind is PartKind.Room or PartKind.None))
            {
                _drag = Drag.Marquee;   // across the plan: pick what's in the box
                return;
            }
            if (!_onPlan) return;
            if (_pressEnd == 0 && In.IsSelected(_pressPart) && (In.MovesMany || _pressPart.Kind is PartKind.Border or PartKind.BorderPoint or PartKind.WallEnd))
            {
                _many0 = In.TakePositions();
                In.BeginChange(In.MovesMany ? "Move parts" : _pressPart.Kind == PartKind.Border ? "Move zone border" : "Move point");
                _drag = Drag.Many;
                return;
            }
            StartDrag();
            if (_drag == Drag.Pending) _drag = Drag.None;
            return;
        }
        if (_drag == Drag.Marquee)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                FinishMarquee(vp);
                _drag = Drag.None;
            }
            return;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            In.EndChange();
            if (_drag == Drag.Room && _roomDelta != Vector2.Zero) In.SettleRoom(_roomMove, _many0, _roomDelta);
            if (_drag is Drag.End or Drag.Wall or Drag.Many) In.TakeInWalledAreas();
            _drag = Drag.None;
            return;
        }
        if (_drag == Drag.Room)
        {
            if (!_onPlan) return;
            var d = _mouse - _press;
            if (!ImGui.GetIO().KeyShift) d = In.SnapRoomMove(_roomMove, _many0, new Vector2(_ctx.Settings.SnapLength(d.X), _ctx.Settings.SnapLength(d.Y)));
            if (d == _roomDelta) return;
            _roomDelta = d;
            In.MoveRoom(_roomMove, _many0, d);
            return;
        }
        if (_drag == Drag.Many)
        {
            if (!_onPlan) return;
            var d = _mouse - _press;
            if (!ImGui.GetIO().KeyShift) d = new Vector2(_ctx.Settings.SnapLength(d.X), _ctx.Settings.SnapLength(d.Y));
            In.MoveSelected(_many0, d);
            return;
        }
        if (_drag == Drag.Lift)
        {
            DragLift(vp);
            return;
        }
        if (!_onPlan) return;
        switch (_drag)
        {
            case Drag.End: DragEnd(tol); break;
            case Drag.Wall: DragWall(); break;
            case Drag.Opening: DragOpening(); break;
            case Drag.Hole: DragHole(); break;
            case Drag.Ramp:
            case Drag.RampEnd: DragRamp(); break;
            case Drag.Corner:
            {
                var s = _ctx.Settings;
                var f = InteriorEditor.OutlineOf(b, _pressPart.Sub);
                int i = _pressPart.Index;
                f[i] = new PathPoint(s.SnapLength(_mouse.X), s.SnapLength(_mouse.Y), f[i].Bend);
                break;
            }
            case Drag.Bend:
            {
                var f = InteriorEditor.OutlineOf(b, _bendPart);
                int i = _bendEdge;
                var a = f[i].Position;
                var c = f[(i + 1) % f.Count].Position;
                float bend = _ctx.Settings.SnapLength(Vector2.Dot(_mouse - (a + c) * 0.5f, PathMath.Left(PathMath.Dir(a, c))));
                // Not past a half circle.
                bend = Math.Clamp(bend, -Vector2.Distance(a, c) * 0.5f, Vector2.Distance(a, c) * 0.5f);
                f[i] = new PathPoint(a.X, a.Y, MathF.Abs(bend) < 0.05f ? 0f : bend);
                break;
            }
        }
        b.RerunConstruction();
    }

    void StartDrag()
    {
        var b = In.Building;
        var part = _pressPart;
        if (_bendEdge >= 0)
        {
            In.BeginChange("Bend wall");
            _drag = Drag.Bend;
            return;
        }
        switch (part.Kind)
        {
            case PartKind.Corner:
                In.BeginChange("Move corner");
                _drag = Drag.Corner;
                break;
            case PartKind.Wall:
            {
                var w = b.Interior[part.Index];
                _a0 = w.Start;
                _b0 = w.End;
                FindAttached(part.Index);
                if (_pressEnd != 0)
                {
                    In.BeginChange("Move wall end");
                    _drag = Drag.End;
                }
                else
                {
                    In.BeginChange("Move wall");
                    _slideA = Anchor(part.Index, _a0);
                    _slideB = Anchor(part.Index, _b0);
                    _drag = Drag.Wall;
                }
                break;
            }
            case PartKind.Opening:
                In.BeginChange(InteriorEditor.IsDoor(b.Interior[part.Index].Openings[part.Sub]) ? "Move door" : "Move window");
                _drag = Drag.Opening;
                break;
            case PartKind.OutsideOpening:
                In.BeginChange(InteriorEditor.IsDoor(InteriorEditor.OpeningsOf(b, part.Sub)[part.Index], In.FloorHeight) ? "Move door" : "Move window");
                _drag = Drag.Opening;
                break;
            case PartKind.Hole:
                _hole0 = b.FloorHoles[part.Index].Points.ToList();
                In.BeginChange("Move floor hole");
                _drag = Drag.Hole;
                break;
            case PartKind.Ramp:
            {
                var r = b.Ramps[part.Index];
                _ramp0 = new FloorRamp { Start = r.Start, End = r.End };
                In.BeginChange(_pressEnd != 0 ? "Move ramp end" : "Move ramp");
                _drag = _pressEnd != 0 ? Drag.RampEnd : Drag.Ramp;
                break;
            }
        }
    }

    /// <summary>The square handles for points that can be picked and moved together: picked wall ends, and every
    /// point of a picked zone border (or of one with a point picked).</summary>
    List<(Part Part, Vector2 At)> PointHandles()
    {
        var list = new List<(Part, Vector2)>();
        var b = In.Building;
        foreach (var p in In.Selection)
            if (p.Kind == PartKind.WallEnd && In.PointOf(p) is { } at) list.Add((p, at));
        var borders = In.Selection.Where(p => p.Kind is PartKind.Border or PartKind.BorderPoint && p.Index < b.Borders.Count).Select(p => p.Index).Distinct();
        foreach (int i in borders)
            for (int k = 0; k < b.Borders[i].Points.Count; k++)
                list.Add((new Part(PartKind.BorderPoint, i, k), b.Borders[i].Points[k].Position));
        return list;
    }

    /// <summary>Picks everything inside the box dragged on screen (Shift: added to what's picked): walls, doors and
    /// windows, zone borders, ramps and floor holes wholly inside it, and zones whose middle is.</summary>
    void FinishMarquee(ViewportState vp)
    {
        var mouse = ImGui.GetIO().MousePos;
        var min = Vector2.Min(_pressScreen, mouse);
        var max = Vector2.Max(_pressScreen, mouse);
        bool Inside(Vector2 p) => S(vp, p) is { } q && q.X >= min.X && q.X <= max.X && q.Y >= min.Y && q.Y <= max.Y;
        if (!_shiftPress) In.Selected = Part.None;
        var b = In.Building;
        // Zones first, so a wall or border picked with them is the one whose handles show.
        foreach (var zone in In.Rooms.SelectMany(r => r.Zones))
        {
            var at = InteriorEditor.ZonePoint(zone);
            if (Inside(at)) In.AddToSelection(new Part(PartKind.Room, At: at));
        }
        for (int i = 0; i < b.FloorHoles.Count; i++)
            if (b.FloorHoles[i].Storey == In.Storey && b.FloorHoles[i].Points.All(p => Inside(p.Position))) In.AddToSelection(new Part(PartKind.Hole, i));
        for (int i = 0; i < b.Ramps.Count; i++)
            if (b.Ramps[i].Storey == In.Storey && Inside(b.Ramps[i].Start) && Inside(b.Ramps[i].End)) In.AddToSelection(new Part(PartKind.Ramp, i));
        for (int i = 0; i < b.Borders.Count; i++)
            if (b.Borders[i].Storey == In.Storey && In.BorderLine(i).Points.All(Inside)) In.AddToSelection(new Part(PartKind.Border, i));
        foreach (var block in In.StoreyBlocks)
            for (int j = 0; j < block.Openings.Count; j++)
                if (In.StoreyOf(block.Openings[j]) == In.Storey && Inside(PathMath.Sample(block.Path, block.Openings[j].Position, out _)))
                    In.AddToSelection(new Part(PartKind.OutsideOpening, j, block.Part));
        foreach (int i in In.StoreyWalls())
        {
            var w = b.Interior[i];
            for (int j = 0; j < w.Openings.Count; j++)
                if (Inside(w.Start + PathMath.Dir(w.Start, w.End) * w.Openings[j].Position)) In.AddToSelection(new Part(PartKind.Opening, i, j));
            bool s0 = Inside(w.Start), s1 = Inside(w.End);
            if (s0 && s1) In.AddToSelection(new Part(PartKind.Wall, i));
            else if (s0 || s1) In.AddToSelection(new Part(PartKind.WallEnd, i, s0 ? 0 : 1));   // half in: just that end
        }
        // Points of borders that are only partly in the box, and the building's corners.
        for (int i = 0; i < b.Borders.Count; i++)
        {
            if (b.Borders[i].Storey != In.Storey || In.IsSelected(new Part(PartKind.Border, i))) continue;
            for (int k = 0; k < b.Borders[i].Points.Count; k++)
                if (Inside(b.Borders[i].Points[k].Position)) In.AddToSelection(new Part(PartKind.BorderPoint, i, k));
        }
        foreach (var block in In.StoreyBlocks)
            for (int i = 0; i < block.Points.Count; i++)
                if (Inside(block.Points[i].Position)) In.AddToSelection(new Part(PartKind.Corner, i, block.Part));
        if (In.Selection.Count > 1) _ctx.Notify($"{In.Selection.Count} picked: drag one (a part or a square handle) to move them together");
    }

    /// <summary>Other walls joined to wall <paramref name="index"/>: sharing one of its ends (a corner), or ending on
    /// it (a T). They stretch to follow it.</summary>
    void FindAttached(int index)
    {
        _attached.Clear();
        var b = In.Building;
        var w = b.Interior[index];
        foreach (int i in In.StoreyWalls())
        {
            if (i == index) continue;
            var o = b.Interior[i];
            foreach (bool start in new[] { true, false })
            {
                var p = start ? o.Start : o.End;
                bool corner = Vector2.Distance(p, w.Start) < 1e-3f || Vector2.Distance(p, w.End) < 1e-3f;
                bool onIt = Vector2.Distance(PathMath.ClosestOnSegment(p, w.Start, w.End, out _), p) < 1e-3f;
                if (corner || onIt) _attached.Add((i, start, p, corner));
            }
        }
    }

    /// <summary>The line a wall's end rests on (the outside wall's face, or another wall it ends on), so that end can
    /// slide along it while the wall moves.</summary>
    (Vector2, Vector2)? Anchor(int index, Vector2 end)
    {
        var cornerWalls = _attached.Where(a => a.Corner && Vector2.Distance(a.P0, end) < 1e-3f).Select(a => a.Wall).ToHashSet();
        foreach (var (a, b, wall) in In.Segments(index))
            if (!cornerWalls.Contains(wall) && Vector2.Distance(PathMath.ClosestOnSegment(end, a, b, out _), end) < 1e-3f)
                return (a, b);
        return null;
    }

    void DragEnd(float tol)
    {
        var b = In.Building;
        var w = b.Interior[_pressPart.Index];
        bool start = _pressEnd == 1;
        var moving = start ? _a0 : _b0;
        var other = start ? w.End : w.Start;
        var p = SnapPoint(_mouse, tol, other, _pressPart.Index).P;
        if (Vector2.Distance(p, other) < 0.05f) return;
        if (start) w.Start = p;
        else w.End = p;
        // Walls sharing that corner come with it.
        foreach (var a in _attached)
            if (a.Corner && Vector2.Distance(a.P0, moving) < 1e-3f)
            {
                var o = b.Interior[a.Wall];
                if (a.Start) o.Start = p;
                else o.End = p;
            }
    }

    /// <summary>Moves a wall square to itself (snapped), its ends sliding along whatever they rest on; joined walls
    /// stretch to follow.</summary>
    void DragWall()
    {
        var b = In.Building;
        var w = b.Interior[_pressPart.Index];
        var along = PathMath.Dir(_a0, _b0);
        var normal = PathMath.Left(along);
        float dist = _ctx.Settings.SnapLength(Vector2.Dot(_mouse - _press, normal));
        var delta = normal * dist;
        var a = _a0 + delta;
        var c = _b0 + delta;
        if (_slideA is { } sa && LineCross(a, c, sa.A, sa.B, out var na)) a = na;
        if (_slideB is { } sb && LineCross(a, c, sb.A, sb.B, out var nb)) c = nb;
        w.Start = a;
        w.End = c;
        foreach (var at in _attached)
        {
            var o = b.Interior[at.Wall];
            Vector2 p;
            if (at.Corner) p = Vector2.Distance(at.P0, _a0) < 1e-3f ? a : c;
            else p = at.P0 + delta;
            if (at.Start) o.Start = p;
            else o.End = p;
        }
    }

    /// <summary>Where the infinite lines a–b and c–d cross.</summary>
    static bool LineCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out Vector2 hit)
    {
        hit = default;
        var r = b - a;
        var s = d - c;
        float den = PathMath.Cross(r, s);
        if (MathF.Abs(den) < 1e-6f) return false;
        hit = a + r * (PathMath.Cross(c - a, s) / den);
        return true;
    }

    void DragOpening()
    {
        var b = In.Building;
        var part = _pressPart;
        if (part.Kind == PartKind.Opening)
        {
            var w = b.Interior[part.Index];
            var o = w.Openings[part.Sub];
            float length = Vector2.Distance(w.Start, w.End);
            PathMath.ClosestOnSegment(_mouse, w.Start, w.End, out float t);
            float half = o.Width * 0.5f + 0.05f;
            if (length > 2 * half) o.Position = Math.Clamp(In.OnGrid(part.Index, t * length), half, length - half);
        }
        else
        {
            var path = In.OutsidePathOf(part.Sub);
            var o = InteriorEditor.OpeningsOf(b, part.Sub)[part.Index];
            float u = PathMath.ProjectU(path, _mouse, out _);
            o.Position = Math.Clamp(In.OnGrid(InteriorEditor.OutsideWall(part.Sub), u), o.Width * 0.5f, path.Length - o.Width * 0.5f);
        }
    }

    void DragHole()
    {
        var s = _ctx.Settings;
        var d = _mouse - _press;
        d = new Vector2(s.SnapLength(d.X), s.SnapLength(d.Y));
        var hole = In.Building.FloorHoles[_pressPart.Index];
        hole.Points = _hole0.Select(p => new PathPoint(p.Position.X + d.X, p.Position.Y + d.Y, p.Bend)).ToList();
    }

    /// <summary>The height handles of the selected part, in window pixels.</summary>
    List<LiftHandle> LiftHandles(ViewportState vp)
    {
        var list = new List<LiftHandle>();
        if (In.Tool != InteriorTool.Select) return list;
        var b = In.Building;
        float sc = vp.Scale;
        var sel = In.Selected;
        switch (sel.Kind)
        {
            case PartKind.Room when In.ZoneOf(sel) is { } zone:
            {
                var p = InteriorEditor.ZonePoint(zone);
                if (S(vp, p) is not { } at) break;
                // Ceiling over floor, in a column on the right of the room's label (or the zone's tag).
                var (min, max) = zone.Whole ? LabelRect(at, zone.Room.Name, RoomLine(b, zone.Room), true, sc) : TagRect(at, ZoneLine(b, zone), true, sc);
                // In the column right of the label, the ceiling's at the ceiling and the floor's on the floor.
                var column = new Vector2(max.X - HandleColumn * sc * 0.5f - at.X, 0);
                var cFoot = S3(vp, p, b.CeilingAt(zone, p)) ?? at;
                var fFoot = S3(vp, p, b.FloorHeightAt(zone, p)) ?? at;
                var (cUp, cDown) = Apart(cFoot, fFoot, 21 * sc);
                // Over a room rising from below, the floor (and, where it's open, the ceiling) is that room's.
                bool floorOwn = zone.Below == null, ceilingOwn = !zone.Open;
                if (ceilingOwn) list.Add(new LiftHandle(Lift.Ceiling, cUp + column, p, b.CeilingAt(zone), Foot: cFoot));
                if (floorOwn) list.Add(new LiftHandle(Lift.Room, cDown + column, p, b.FloorLift(zone), Foot: fFoot));
                if (!floorOwn && !ceilingOwn) break;
                // A pair on each edge long enough to grab, ceiling over floor (drag one to tilt the floor or the ceiling,
                // the far side staying put), slid along the edge to where it's clear of the label and the other handles.
                min -= new Vector2(10 * sc);
                max += new Vector2(10 * sc);
                var o = zone.Area.Outline;
                for (int e = 0; e < o.Count; e++)
                {
                    var a = o[e];
                    var c = o[(e + 1) % o.Count];
                    if (Vector2.Distance(a, c) < 0.8f) continue;
                    var (mid, n, depth) = InteriorEditor.EdgeFrame(zone.Area, e);
                    if (depth < 0.5f) continue;
                    var inset = n * MathF.Min(0.2f, depth * 0.1f);
                    foreach (float t in (ReadOnlySpan<float>)[0.5f, 0.3f, 0.7f, 0.15f, 0.85f])
                    {
                        var q = Vector2.Lerp(a, c, t) + inset;
                        if (S3(vp, q, b.CeilingAt(zone, q)) is not { } cq || S3(vp, q, b.FloorHeightAt(zone, q)) is not { } fq) continue;
                        var (up, down) = Apart(cq, fq, 22 * sc);
                        var eq = (up + down) * 0.5f;
                        bool OnLabel(Vector2 s) => s.X > min.X - 4 * sc && s.X < max.X + 4 * sc && s.Y > min.Y && s.Y < max.Y;
                        if (OnLabel(up) || OnLabel(down) || list.Any(h => Vector2.Distance(h.Screen, eq) < 34 * sc)) continue;
                        if (ceilingOwn) list.Add(new LiftHandle(Lift.CeilingEdge, up, q, b.CeilingAt(zone, mid), e, cq));
                        if (floorOwn) list.Add(new LiftHandle(Lift.Edge, down, q, b.FloorHeightAt(zone, mid), e, fq));
                        break;
                    }
                }
                break;
            }
            case PartKind.Wall when sel.Index < b.Interior.Count:
            {
                var w = b.Interior[sel.Index];
                var mid = (w.Start + w.End) * 0.5f;
                if (S(vp, mid) is { } at) list.Add(new LiftHandle(Lift.Wall, at + new Vector2(0, 20 * sc), mid, b.WallHeight(w)));
                break;
            }
            case PartKind.Ramp when sel.Index < b.Ramps.Count:
            {
                var r = b.Ramps[sel.Index];
                if (S(vp, r.Start) is not { } s0 || S(vp, r.End) is not { } s1 || Vector2.Distance(s0, s1) < 1f) break;
                var d = Vector2.Normalize(s1 - s0);
                var side = new Vector2(-d.Y, d.X) * (24 * sc);
                // On the ramp's ends, at their heights.
                list.Add(new LiftHandle(Lift.RampStart, (S3(vp, r.Start, r.StartHeight) ?? s0) + side, r.Start, r.StartHeight));
                list.Add(new LiftHandle(Lift.RampEnd, (S3(vp, r.End, r.EndHeight) ?? s1) + side, r.End, r.EndHeight));
                break;
            }
        }
        return list;
    }

    /// <summary>Where a point at a height (from the storey's floor) is on screen.</summary>
    Vector2? S3(ViewportState vp, Vector2 p, float height) => vp.ToScreen(In.ToWorld(p, In.FloorHeight + height));

    /// <summary>A ceiling handle and a floor handle where they are, but at least <paramref name="gap"/> apart up the
    /// screen: looking straight down both are at one place, so the ceiling's goes above and the floor's below.</summary>
    static (Vector2 Up, Vector2 Down) Apart(Vector2 up, Vector2 down, float gap)
    {
        if (down.Y - up.Y >= gap) return (up, down);
        float mid = (up.Y + down.Y) * 0.5f;
        return (new Vector2(up.X, mid - gap * 0.5f), new Vector2(down.X, mid + gap * 0.5f));
    }

    /// <summary>Up/down drag on a height handle. In a tilted view the mouse follows the vertical line through the
    /// part; looking straight down, up the screen is up (at the plan's scale).</summary>
    void DragLift(ViewportState vp)
    {
        var b = In.Building;
        var md = ImGui.GetIO().MousePos - _liftMouse0;
        float y = In.FloorHeight + _lift0;
        float delta = -md.Y * _mpp;
        if (vp.ToScreen(In.ToWorld(_liftAt, y)) is { } a && vp.ToScreen(In.ToWorld(_liftAt, y + 1f)) is { } c)
        {
            var v = c - a;
            if (v.Length() > 0.35f / MathF.Max(1e-4f, _mpp)) delta = Vector2.Dot(md, v) / v.LengthSquared();
        }
        float value = _lift0 + delta;
        if (!ImGui.GetIO().KeyShift) value = MathF.Round(value / 0.05f) * 0.05f;
        var sel = In.Selected;
        switch (_dragLift)
        {
            case Lift.Room when _lifts0.Count > 1:
                foreach (var (at, floor, _) in _lifts0) In.SetRoomFloor(at, floor + value - _lift0);
                return;
            case Lift.Room:
                In.SetRoomFloor(sel.At, value);
                return;
            case Lift.Ceiling when _lifts0.Count > 1:
                foreach (var (at, _, ceiling) in _lifts0) In.SetRoomCeiling(at, ceiling + value - _lift0);
                return;
            case Lift.Ceiling:
                In.SetRoomCeiling(sel.At, value);
                return;
            case Lift.Edge:
                In.SetEdgeHeight(sel.At, _dragEdge, value);
                return;
            case Lift.CeilingEdge:
                In.SetCeilingEdge(sel.At, _dragEdge, value);
                return;
            case Lift.Wall when sel.Kind == PartKind.Wall && sel.Index < b.Interior.Count:
            {
                float full = b.StoreyHeight - b.FloorThickness;
                b.Interior[sel.Index].Height = value >= full - 0.02f ? 0f : Math.Clamp(value, 0.2f, full);
                break;
            }
            case Lift.RampStart or Lift.RampEnd when sel.Kind == PartKind.Ramp && sel.Index < b.Ramps.Count:
            {
                value = Math.Clamp(value, -b.StoreyHeight, b.StoreyHeight);
                if (_dragLift == Lift.RampStart) b.Ramps[sel.Index].StartHeight = value;
                else b.Ramps[sel.Index].EndHeight = value;
                break;
            }
            default:
                return;
        }
        b.RerunConstruction();
    }

    /// <summary>Moves the whole ramp (snapped steps), or one end onto the grid at the angle step from the other.</summary>
    void DragRamp()
    {
        var s = _ctx.Settings;
        var r = In.Building.Ramps[_pressPart.Index];
        if (_drag == Drag.Ramp)
        {
            var d = _mouse - _press;
            d = new Vector2(s.SnapLength(d.X), s.SnapLength(d.Y));
            r.Start = _ramp0.Start + d;
            r.End = _ramp0.End + d;
            return;
        }
        bool start = _pressEnd == 1;
        var p = GridPoint(_mouse, start ? r.End : r.Start).P;
        if (Vector2.Distance(p, start ? r.End : r.Start) < 0.3f) return;
        if (start) r.Start = p;
        else r.End = p;
    }

    // ---------------------------------------------------------------- keys

    public void Shortcuts()
    {
        var io = ImGui.GetIO();
        if (io.KeyCtrl || io.KeyAlt || In.RoomsToDelete != null) return;   // Delete's menu is up (Esc closes it)
        bool Pressed(ImGuiKey k) => ImGui.IsKeyPressed(k, false);
        if (Pressed(ImGuiKey.Escape))
        {
            if (Cancel()) return;
            if (In.Selected.Kind != PartKind.None) In.Selected = Part.None;
            else if (In.Tool != InteriorTool.Select) In.Tool = InteriorTool.Select;
            else In.Leave();
            return;
        }
        if (Pressed(ImGuiKey.PageUp)) In.SetStorey(In.Storey + 1);
        if (Pressed(ImGuiKey.PageDown)) In.SetStorey(In.Storey - 1);
        if (Pressed(ImGuiKey.F)) FramePlan();
        if (Pressed(ImGuiKey.T)) ToggleTilt();
        if (_drag != Drag.None || _chain) return;
        if (Pressed(ImGuiKey.Q) || Pressed(ImGuiKey._1)) In.Tool = InteriorTool.Select;
        if (Pressed(ImGuiKey.W) || Pressed(ImGuiKey._2)) In.Tool = InteriorTool.Wall;
        if (Pressed(ImGuiKey.R) || Pressed(ImGuiKey._3)) In.Tool = InteriorTool.Room;
        if (Pressed(ImGuiKey.D) || Pressed(ImGuiKey._4)) In.Tool = InteriorTool.Door;
        if (Pressed(ImGuiKey._5)) In.Tool = InteriorTool.Window;
        if (Pressed(ImGuiKey._6)) In.Tool = InteriorTool.Hole;
        if (Pressed(ImGuiKey._7)) In.Tool = InteriorTool.Ramp;
        if (Pressed(ImGuiKey.C)) In.Tool = InteriorTool.Cut;
        if (Pressed(ImGuiKey.I)) In.Tool = InteriorTool.Inset;
        if (Pressed(ImGuiKey.Z)) In.Tool = InteriorTool.Zone;
        if (Pressed(ImGuiKey.O))
        {
            In.OpenWalls = !In.OpenWalls;
            _ctx.Notify(In.OpenWalls ? "New walls are open: they divide rooms without building a wall (O for solid)" : "New walls are solid (O for open)");
        }
        // Raise or lower the floor of the picked zones (or the one under the mouse).
        bool up = ImGui.IsKeyPressed(ImGuiKey.RightBracket), down = ImGui.IsKeyPressed(ImGuiKey.LeftBracket);
        if (up || down)
        {
            var zones = In.Selection.Where(p => p.Kind == PartKind.Room).Select(p => In.ZoneOf(p)).Where(z => z != null).Select(InteriorEditor.ZonePoint).ToList();
            if (zones.Count == 0 && _onPlan && In.Building.ZoneAt(In.Storey, _mouse) != null) zones.Add(_mouse);
            if (zones.Count > 0)
            {
                In.BeginChange(up ? "Raise floor" : "Lower floor");
                foreach (var p in zones) In.RaiseRoom(p, (up ? 1 : -1) * FloorStep);
                In.EndChange();
            }
        }
        // Loop cuts at once.
        if (In.Tool == InteriorTool.Cut)
        {
            if (Pressed(ImGuiKey.Equal) || Pressed(ImGuiKey.KeypadAdd)) _cutCount = Math.Min(16, _cutCount + 1);
            if (Pressed(ImGuiKey.Minus) || Pressed(ImGuiKey.KeypadSubtract)) _cutCount = Math.Max(1, _cutCount - 1);
        }
    }

    /// <summary>Between looking straight down and looking at the storey at an angle, where heights show.</summary>
    public void ToggleTilt()
    {
        _tilted = _view != CameraView.Tilted;
        FramePlan();
    }

    /// <summary>How far [ and ] move a room's floor.</summary>
    public const float FloorStep = 0.25f;

    // ---------------------------------------------------------------- drawing

    static uint C(Vector4 c) => ImGui.GetColorU32(c);
    static uint C(Vector4 c, float alpha) => ImGui.GetColorU32(c with { W = alpha });

    Vector2? S(ViewportState vp, Vector2 p) => vp.ToScreen(In.ToWorld(p, In.PlanHeight));

    /// <summary>The plan over the model: rooms, walls, openings, holes, handles, and the tool's preview.</summary>
    public void Draw(ImDrawListPtr dl, ViewportState vp)
    {
        if (!In.Active) return;
        var b = In.Building;
        float sc = vp.Scale;

        // Zones: a wash on the hovered and picked ones (the one a zone tool would work on, too).
        var primaryZone = In.ZoneOf(In.Selected);
        var selectedRoom = primaryZone?.Room;
        var hoveredZone = In.Tool == InteriorTool.Select ? In.ZoneOf(_hover)
            : In.Tool is InteriorTool.Cut or InteriorTool.Inset && _onPlan && _drag != Drag.Inset ? b.ZoneAt(In.Storey, _mouse)
            : _drag == Drag.Inset ? b.ZoneAt(In.Storey, _insetAt) : null;
        var picked = In.Selection.Select(p => In.ZoneOf(p)?.Area).Where(a => a != null).ToHashSet();
        foreach (var room in In.Rooms)
            foreach (var zone in room.Zones)
            {
                bool sel = picked.Contains(zone.Area), hov = hoveredZone?.Area == zone.Area;
                if (sel || hov) FillArea(dl, vp, zone.Area, C(EditorTheme.Amber, sel ? 0.16f : 0.07f));
                if (sel) Loop(dl, vp, zone.Area.Outline, C(EditorTheme.Amber, 0.9f), 2f * sc);
            }

        // The outside walls' inner face.
        foreach (var block in In.StoreyBlocks) Loop(dl, vp, block.Inner, C(new Vector4(1, 1, 1, 0.35f)), 1f * sc);

        // Floor holes.
        for (int i = 0; i < b.FloorHoles.Count; i++)
        {
            if (b.FloorHoles[i].Storey != In.Storey) continue;
            var pts = PathMath.Flatten(b.FloorHoles[i].Points, true).Points;
            bool sel = In.IsSelected(new Part(PartKind.Hole, i));
            bool hov = _hover.Kind == PartKind.Hole && _hover.Index == i;
            var col = sel ? C(EditorTheme.Amber) : hov ? C(EditorTheme.Cyan) : C(EditorTheme.Cyan, 0.6f);
            Loop(dl, vp, pts, col, (sel ? 2f : 1.2f) * sc, dashed: true);
            if (pts.Count == 4)
            {
                Line(dl, vp, pts[0], pts[2], col, 1f * sc);
                Line(dl, vp, pts[1], pts[3], col, 1f * sc);
            }
        }

        // Ramps: chevrons pointing uphill, the heights at their ends.
        for (int i = 0; i < b.Ramps.Count; i++)
        {
            var r = b.Ramps[i];
            if (r.Storey != In.Storey) continue;
            bool sel = In.IsSelected(new Part(PartKind.Ramp, i));
            bool hov = _hover.Kind == PartKind.Ramp && _hover.Index == i;
            DrawRamp(dl, vp, r, sel, hov);
        }

        // Zone borders: dashed, lighter than walls (they build nothing).
        for (int i = 0; i < b.Borders.Count; i++)
        {
            if (b.Borders[i].Storey != In.Storey) continue;
            var (pts, closed) = In.BorderLine(i);
            bool sel = In.IsSelected(new Part(PartKind.Border, i));
            bool hov = _hover.Kind == PartKind.Border && _hover.Index == i;
            uint col = sel ? C(EditorTheme.Amber) : hov ? C(EditorTheme.Cyan) : C(EditorTheme.Cyan, 0.55f);
            int segments = closed ? pts.Count : pts.Count - 1;
            for (int k = 0; k < segments; k++) DashedLine(dl, vp, pts[k], pts[(k + 1) % pts.Count], col, (sel || hov ? 2.2f : 1.4f) * sc);
        }

        // Inside walls of this storey.
        foreach (int i in In.StoreyWalls())
        {
            var w = b.Interior[i];
            bool sel = In.IsSelected(new Part(PartKind.Wall, i));
            bool hov = _hover.Kind == PartKind.Wall && _hover.Index == i;
            var n = PathMath.Left(PathMath.Dir(w.Start, w.End)) * (w.Thickness * 0.5f);
            Vector2[] quad = [w.Start + n, w.End + n, w.End - n, w.Start - n];
            if (sel || hov) FillQuad(dl, vp, quad, sel ? C(EditorTheme.Amber, 0.45f) : C(EditorTheme.Cyan, 0.3f));
            uint wc = sel ? C(EditorTheme.Amber) : hov ? C(EditorTheme.Cyan) : C(new Vector4(1, 1, 1, 0.55f));
            if (w.Open) DashedLine(dl, vp, w.Start, w.End, wc, (sel ? 2f : 1.4f) * sc);   // only a line between rooms
            else Loop(dl, vp, quad, wc, (sel ? 2f : 1.2f) * sc);
            for (int j = 0; j < w.Openings.Count; j++)
            {
                bool osel = In.IsSelected(new Part(PartKind.Opening, i, j));
                bool ohov = _hover.Kind == PartKind.Opening && _hover.Index == i && _hover.Sub == j;
                foreach (float u in InteriorEditor.Centres(w.Openings[j]))
                    DrawOpening(dl, vp, w.Start, PathMath.Dir(w.Start, w.End), u, w.Openings[j], w.Thickness, InteriorEditor.IsDoor(w.Openings[j]), osel, ohov);
            }
        }

        // Doors and windows in the outside walls on this storey.
        foreach (var block in In.StoreyBlocks)
        {
            var path = block.Path;
            for (int j = 0; j < block.Openings.Count; j++)
            {
                var o = block.Openings[j];
                if (In.StoreyOf(o) != In.Storey) continue;
                bool osel = In.IsSelected(new Part(PartKind.OutsideOpening, j, block.Part));
                bool ohov = _hover.Kind == PartKind.OutsideOpening && _hover.Index == j && _hover.Sub == block.Part;
                foreach (float u in InteriorEditor.Centres(o))
                {
                    var p = PathMath.Sample(path, u, out var dir);
                    DrawOpening(dl, vp, p - dir * u, dir, u, o, b.WallThickness, InteriorEditor.IsDoor(o, In.FloorHeight), osel, ohov, inward: PathMath.SignedArea(path.Points) > 0 ? -1 : 1);
                }
            }
        }

        // Each outline on this storey (the outside walls' middle line) with its corner and bend handles.
        if (In.Tool == InteriorTool.Select)
            foreach (var block in In.StoreyBlocks)
            {
            int part = block.Part;
            var pts = block.Points;
            Loop(dl, vp, block.Path.Points, C(EditorTheme.Cyan, 0.35f), 1f * sc, dashed: true);
            for (int i = 0; i < pts.Count; i++)
            {
                bool hot = (_hoverCorner == i && _hoverCornerPart == part) || (_drag == Drag.Corner && _pressPart.Index == i && _pressPart.Sub == part);
                bool sel = In.IsSelected(new Part(PartKind.Corner, i, part));
                Handle(dl, vp, pts[i].Position, hot, sel);
                if (S(vp, In.EdgeApex(i, part)) is { } apex)
                {
                    bool bhot = (_hoverBend == i && _hoverBendPart == part) || (_drag == Drag.Bend && _bendEdge == i && _bendPart == part);
                    float r = 4.5f * sc;
                    dl.AddCircleFilled(apex + new Vector2(0, 1.5f * sc), r, C(new Vector4(0, 0, 0, 0.5f)), 16);
                    dl.AddCircleFilled(apex, r, bhot ? C(EditorTheme.Cyan) : C(new Vector4(0.1f, 0.11f, 0.12f, 1)), 16);
                    dl.AddCircle(apex, r, C(EditorTheme.Cyan), 16, 1.5f * sc);
                    if (bhot) Tag(dl, apex + new Vector2(0, -16 * sc), MathF.Abs(pts[i].Bend) < 1e-3f ? "Drag to bend  ·  Ctrl+click: add a corner" : $"Bend {pts[i].Bend:0.##} m");
                }
            }
            }

        // Picked wall ends and border points.
        foreach (var (part, at) in PointHandles())
            Handle(dl, vp, at, In.Same(_hoverPoint, part) || (_drag == Drag.Many && In.Same(_pressPart, part)), In.IsSelected(part));

        // Room labels on top of the lines.
        foreach (var room in In.Rooms.OrderBy(r => r == selectedRoom))   // the selected one on top
        {
            if (S(vp, InteriorEditor.LabelPoint(room.Area)) is not { } at) continue;
            bool sel = room == selectedRoom;
            Label(dl, at, room.Name, RoomLine(b, room), sel, sc, column: sel && primaryZone.Whole && In.Tool == InteriorTool.Select);
        }
        // Zone tags (rooms with more than one zone): each zone's heights.
        foreach (var zone in In.Rooms.Where(r => r.Zones.Count > 1).SelectMany(r => r.Zones).OrderBy(z => z.Area == primaryZone?.Area))
        {
            if (S(vp, InteriorEditor.ZonePoint(zone)) is not { } at) continue;
            bool sel = zone.Area == primaryZone?.Area;
            ZoneTag(dl, at, ZoneLine(b, zone), sel, picked.Contains(zone.Area), sc, column: sel && In.Tool == InteriorTool.Select);
        }

        // The selected wall's end handles.
        if (In.Selected.Kind == PartKind.Wall && In.Selected.Index < b.Interior.Count)
        {
            var w = b.Interior[In.Selected.Index];
            Handle(dl, vp, w.Start, _hoverEnd == 1 || (_drag == Drag.End && _pressEnd == 1));
            Handle(dl, vp, w.End, _hoverEnd == 2 || (_drag == Drag.End && _pressEnd == 2));
            if (S(vp, (w.Start + w.End) * 0.5f) is { } mid)
                Tag(dl, mid + new Vector2(0, -16 * sc), $"{Vector2.Distance(w.Start, w.End):0.##} m");
        }

        // The selected ramp's end handles.
        if (In.Selected.Kind == PartKind.Ramp && In.Selected.Index < b.Ramps.Count)
        {
            var r = b.Ramps[In.Selected.Index];
            Handle(dl, vp, r.Start, _hoverEnd == 1 || (_drag == Drag.RampEnd && _pressEnd == 1));
            Handle(dl, vp, r.End, _hoverEnd == 2 || (_drag == Drag.RampEnd && _pressEnd == 2));
        }

        // Height handles, each tied by a faint line to the spot on the floor or ceiling it sets (when it's off it).
        var handles = LiftHandles(vp);
        foreach (var h in handles)
            if (h.Foot is { } foot && Vector2.Distance(foot, h.Screen) > 12 * sc)
            {
                var col = h.Kind is Lift.Edge or Lift.CeilingEdge ? EditorTheme.Cyan : EditorTheme.Amber;
                dl.AddLine(foot, h.Screen, C(col, 0.35f), 1.2f * sc);
                dl.AddCircleFilled(foot, 2.8f * sc, C(col, 0.8f));
            }
        foreach (var h in handles)
        {
            bool hot = (_hoverLift == h.Kind && _hoverEdge == h.Edge) || (_drag == Drag.Lift && _dragLift == h.Kind && _dragEdge == h.Edge);
            bool edge = h.Kind is Lift.Edge or Lift.CeilingEdge;
            LiftGlyph(dl, h.Screen, hot, sc * (h.Kind is Lift.Room or Lift.Ceiling ? 0.85f : edge ? 0.8f : 1f), edge ? EditorTheme.Cyan : EditorTheme.Amber,
                h.Kind is Lift.Ceiling or Lift.CeilingEdge ? -1 : h.Kind is Lift.Room or Lift.Edge ? 1 : 0);
            if (hot)
            {
                var b2 = In.Building;
                string text = h.Kind switch
                {
                    Lift.Room => $"Floor {h.Height:+0.##;-0.##;0} m",
                    Lift.Ceiling => h.Height > (b2.ZoneAt(In.Storey, h.Plan) is { } hz ? b2.RoofUnderside(hz) : b2.RoofUnderside(In.Storey)) + 0.01f ? $"Ceiling {h.Height:0.##} m  ·  up through the roof"
                        : h.Height > b2.StoreyHeight - b2.FloorThickness + 0.01f ? $"Ceiling {h.Height:0.##} m  ·  up into the storey above"
                        : h.Height >= b2.StoreyHeight - b2.FloorThickness - 0.01f
                            ? In.Storey < In.StoreyCount - 1 ? "Ceiling: the storey's  ·  drag up past it to rise into the storey above"
                            : (b2.ZoneAt(In.Storey, h.Plan) is { } rz ? b2.RoofRisesOver(rz) : b2.RoofRises) ? "Ceiling: the storey's  ·  drag up past it to raise the roof over this room"
                            : "Ceiling: the storey's  ·  a sloped roof sits on it (set Roof to Flat to raise a room through it)"
                        : $"Ceiling {h.Height:0.##} m",
                    Lift.Edge => $"Floor edge {h.Height:+0.##;-0.##;0} m  ·  drag to slope the floor",
                    Lift.CeilingEdge => $"Ceiling edge {h.Height:0.##} m  ·  drag to slope the ceiling",
                    Lift.Wall => b2.Interior[In.Selected.Index].Height <= 0.01f ? "Full height" : $"{h.Height:0.##} m tall",
                    _ => $"{h.Height:+0.##;-0.##;0} m",
                };
                Tag(dl, h.Screen + new Vector2(0, 24 * sc), text);
            }
        }

        DrawTool(dl, vp);

        if (_drag == Drag.Marquee)
        {
            var mouse = ImGui.GetIO().MousePos;
            var min = Vector2.Min(_pressScreen, mouse);
            var max = Vector2.Max(_pressScreen, mouse);
            dl.AddRectFilled(min, max, C(EditorTheme.Cyan, 0.08f));
            dl.AddRect(min, max, C(EditorTheme.Cyan, 0.9f), 0, ImDrawFlags.None, 1.2f * sc);
        }
    }

    /// <summary>An up/down handle: a small raised box with arrows both ways.</summary>
    /// <summary>A height handle: a box with up and down arrows; <paramref name="bar"/> -1 draws a line over it (a
    /// ceiling), 1 under it (a floor).</summary>
    static void LiftGlyph(ImDrawListPtr dl, Vector2 c, bool hot, float sc, Vector4 tint, int bar = 0)
    {
        var half = new Vector2(7f, 10f) * sc;
        if (bar != 0)
        {
            float y = c.Y + bar * (half.Y + 3f * sc);
            dl.AddLine(new Vector2(c.X - half.X - 2 * sc, y), new Vector2(c.X + half.X + 2 * sc, y), C(tint), 2f * sc);
        }
        dl.AddRectFilled(c - half + new Vector2(0, 1.5f * sc), c + half + new Vector2(0, 1.5f * sc), C(new Vector4(0, 0, 0, 0.5f)), 3 * sc);
        dl.AddRectFilled(c - half, c + half, hot ? C(tint) : C(new Vector4(0.1f, 0.11f, 0.12f, 1)), 3 * sc);
        dl.AddRect(c - half, c + half, C(tint), 3 * sc, ImDrawFlags.None, 1.5f * sc);
        uint col = hot ? C(new Vector4(0.1f, 0.08f, 0.03f, 1)) : C(tint);
        float a = 4f * sc;
        dl.AddTriangleFilled(c + new Vector2(0, -7.5f * sc), c + new Vector2(-a, -2.5f * sc), c + new Vector2(a, -2.5f * sc), col);
        dl.AddTriangleFilled(c + new Vector2(0, 7.5f * sc), c + new Vector2(a, 2.5f * sc), c + new Vector2(-a, 2.5f * sc), col);
    }

    /// <summary>A ramp on the plan: its outline, chevrons pointing up the slope (bars across for steps), and the
    /// height of each end.</summary>
    void DrawRamp(ImDrawListPtr dl, ViewportState vp, FloorRamp r, bool selected, bool hovered)
    {
        float sc = vp.Scale;
        var corners = InteriorEditor.RampCorners(r);
        var col = selected ? EditorTheme.Amber : hovered ? EditorTheme.Cyan : new Vector4(0.62f, 0.85f, 0.55f, 1);
        FillQuad(dl, vp, corners, C(col, selected ? 0.3f : 0.16f));
        Loop(dl, vp, corners, C(col), (selected ? 2f : 1.3f) * sc);
        float length = Vector2.Distance(r.Start, r.End);
        if (length < 0.05f) return;
        var dir = (r.End - r.Start) / length;
        var side = new Vector2(-dir.Y, dir.X) * (r.Width * 0.5f);
        float rise = r.EndHeight - r.StartHeight;
        if (r.Steps && MathF.Abs(rise) > 0.01f)
        {
            int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(rise) / 0.19f));
            for (int k = 1; k < steps; k++)
            {
                var m = r.Start + dir * (length * k / steps);
                Line(dl, vp, m + side, m - side, C(col, 0.7f), 1f * sc);
            }
        }
        if (MathF.Abs(rise) > 0.01f)
        {
            // Chevrons up the slope.
            var up = rise > 0 ? dir : -dir;
            int count = Math.Clamp((int)(length / 0.8f), 1, 6);
            for (int k = 0; k < count; k++)
            {
                var m = r.Start + dir * (length * (k + 0.5f) / count);
                var tip = m + up * MathF.Min(0.25f, r.Width * 0.25f);
                Line(dl, vp, m + side * 0.6f, tip, C(col), 1.6f * sc);
                Line(dl, vp, m - side * 0.6f, tip, C(col), 1.6f * sc);
            }
        }
        if ((selected || hovered || MathF.Abs(rise) > 0.01f) && S(vp, r.Start) is { } s0 && S(vp, r.End) is { } s1 && Vector2.Distance(s0, s1) > 1f)
        {
            // Past each end, clear of its handle.
            var sd = Vector2.Normalize(s1 - s0);
            void EndTag(Vector2 at, Vector2 outward, float height)
            {
                string text = $"{height:+0.##;-0.##;0} m";
                var size = ImGui.CalcTextSize(text) + new Vector2(12, 6);
                float reach = MathF.Abs(outward.X) * size.X * 0.5f + MathF.Abs(outward.Y) * size.Y * 0.5f + 10f * sc;
                Tag(dl, at + outward * reach, text);
            }
            EndTag(s0, -sd, r.StartHeight);
            EndTag(s1, sd, r.EndHeight);
        }
    }

    void DrawTool(ImDrawListPtr dl, ViewportState vp)
    {
        float sc = vp.Scale;
        switch (In.Tool)
        {
            case InteriorTool.Wall when _onPlan:
                if (_chain)
                {
                    var n = PathMath.Left(PathMath.Dir(_chainLast, _snap.P)) * (In.WallThickness * 0.5f);
                    if (Vector2.Distance(_chainLast, _snap.P) > 1e-3f)
                    {
                        Vector2[] quad = [_chainLast + n, _snap.P + n, _snap.P - n, _chainLast - n];
                        if (In.OpenWalls) DashedLine(dl, vp, _chainLast, _snap.P, C(EditorTheme.Amber), 2f * sc);
                        else
                        {
                            FillQuad(dl, vp, quad, C(EditorTheme.Amber, 0.35f));
                            Loop(dl, vp, quad, C(EditorTheme.Amber), 1.5f * sc);
                        }
                        if (S(vp, (_chainLast + _snap.P) * 0.5f) is { } mid)
                            Tag(dl, mid + new Vector2(0, -16 * sc), $"{Vector2.Distance(_chainLast, _snap.P):0.##} m");
                    }
                }
                SnapMarker(dl, vp, _snap);
                break;
            case InteriorTool.Ramp when _onPlan || _drag == Drag.Box:
                if (_drag == Drag.Box && Vector2.Distance(_boxA, _snap.P) > 0.05f)
                    DrawRamp(dl, vp, new FloorRamp { Start = _boxA, End = _snap.P, StartHeight = In.FloorAt(_boxA), EndHeight = In.FloorAt(_snap.P) }, true, false);
                SnapMarker(dl, vp, _snap);
                break;
            case InteriorTool.Cut when _cutPreview != null:
                foreach (var (a, c) in _cutPreview) DashedLine(dl, vp, a, c, C(EditorTheme.Amber), 2.2f * sc);
                if (_cutPreview.Count > 1 && S(vp, _mouse) is { } m) Tag(dl, m + new Vector2(0, -22 * sc), $"{_cutPreview.Count} cuts");
                break;
            case InteriorTool.Inset when _insetPreview != null:
                Loop(dl, vp, _insetPreview, C(EditorTheme.Amber), 2f * sc, dashed: true);
                if (S(vp, _mouse) is { } im) Tag(dl, im + new Vector2(0, -22 * sc), $"Inset {_insetDistance:0.##} m");
                break;
            case InteriorTool.Room or InteriorTool.Hole or InteriorTool.Zone when _onPlan || _drag == Drag.Box:
                if (_drag == Drag.Box)
                {
                    var a = _boxA;
                    var c = _snap.P;
                    Vector2[] rect = [a, new(c.X, a.Y), c, new(a.X, c.Y)];
                    var col = In.Tool == InteriorTool.Hole ? EditorTheme.Cyan : EditorTheme.Amber;
                    FillQuad(dl, vp, rect, C(col, 0.12f));
                    Loop(dl, vp, rect, C(col), 1.6f * sc, dashed: In.Tool != InteriorTool.Room);
                    if (S(vp, (a + c) * 0.5f) is { } mid)
                    {
                        var size = Vector2.Abs(c - a);
                        Tag(dl, mid, $"{size.X:0.##} × {size.Y:0.##} m");
                    }
                }
                SnapMarker(dl, vp, _snap);
                break;
            case InteriorTool.Door or InteriorTool.Window when _target is { } t:
            {
                var b = In.Building;
                bool door = In.Tool == InteriorTool.Door;
                var o = In.OpeningDefaults(t.Wall, door);
                o.Position = t.U;
                // Being drawn: as wide as it's drawn, with its width beside it.
                if (_drawOpening is { } drawing && In.DrawnOpening(drawing.Wall, drawing.From, _drawOpeningTo) is { } drawn)
                {
                    t = (drawing.Wall, drawn.U);
                    o.Position = drawn.U;
                    o.Width = drawn.Width;
                    if (In.StretchOf(t.Wall, t.U) is { } st && S(vp, st.Start + st.Dir * (t.U - st.Base)) is { } mid)
                        Tag(dl, mid + new Vector2(0, -22 * vp.Scale), $"{drawn.Width:0.##} m");
                }
                if (t.Wall >= 0)
                {
                    var w = b.Interior[t.Wall];
                    DrawOpening(dl, vp, w.Start, PathMath.Dir(w.Start, w.End), t.U, o, w.Thickness, door, true, false);
                }
                else
                {
                    var path = In.OutsidePathOf(InteriorEditor.OutsidePart(t.Wall));
                    var p = PathMath.Sample(path, t.U, out var dir);
                    DrawOpening(dl, vp, p - dir * t.U, dir, t.U, o, b.WallThickness, door, true, false, PathMath.SignedArea(path.Points) > 0 ? -1 : 1);
                }
                break;
            }
        }
    }

    /// <summary>A door (its leaf swung open, a quarter circle) or a window (a double line) across a wall.</summary>
    void DrawOpening(ImDrawListPtr dl, ViewportState vp, Vector2 origin, Vector2 dir, float u, WallOpening o, float thickness, bool door, bool selected, bool hovered, int inward = 1)
    {
        float sc = vp.Scale;
        var n = PathMath.Left(dir);
        var a = origin + dir * (u - o.Width * 0.5f);
        var c = origin + dir * (u + o.Width * 0.5f);
        var h = n * (thickness * 0.5f);
        var col = selected ? C(EditorTheme.Amber) : hovered ? C(EditorTheme.Cyan) : C(EditorTheme.Cyan, 0.85f);
        // Clear the wall's outline across the gap, then draw the opening.
        Vector2[] gap = [a + h, c + h, c - h, a - h];
        FillQuad(dl, vp, gap, C(new Vector4(0.08f, 0.085f, 0.095f, 0.85f)));
        Line(dl, vp, a + h, a - h, col, 1.5f * sc);
        Line(dl, vp, c + h, c - h, col, 1.5f * sc);
        if (door)
        {
            // Hinged at one side, opening into the room (inward for the outside wall).
            var side = n * inward;
            var hinge = a + side * (thickness * 0.5f);
            var open = hinge + side * o.Width;
            Line(dl, vp, hinge, open, col, 1.5f * sc);
            var pts = new List<Vector2>();
            for (int i = 0; i <= 12; i++)
            {
                float t = i / 12f * MathF.PI * 0.5f;
                pts.Add(hinge + (dir * MathF.Cos(t) + side * MathF.Sin(t)) * o.Width);
            }
            Polyline(dl, vp, pts, col, 1f * sc);
        }
        else
        {
            Line(dl, vp, a + h * 0.3f, c + h * 0.3f, col, 1.2f * sc);
            Line(dl, vp, a - h * 0.3f, c - h * 0.3f, col, 1.2f * sc);
        }
    }

    void Handle(ImDrawListPtr dl, ViewportState vp, Vector2 p, bool hot, bool selected = false)
    {
        if (S(vp, p) is not { } s) return;
        float r = 5.5f * vp.Scale;
        var edge = selected ? EditorTheme.Amber : EditorTheme.Cyan;
        dl.AddRectFilled(s - new Vector2(r) + new Vector2(0, 1.5f * vp.Scale), s + new Vector2(r) + new Vector2(0, 1.5f * vp.Scale), C(new Vector4(0, 0, 0, 0.5f)));
        dl.AddRectFilled(s - new Vector2(r), s + new Vector2(r), hot ? C(edge) : C(new Vector4(0.1f, 0.11f, 0.12f, 1)));
        dl.AddRect(s - new Vector2(r), s + new Vector2(r), C(edge), 0, ImDrawFlags.None, 1.5f * vp.Scale);
    }

    void SnapMarker(ImDrawListPtr dl, ViewportState vp, Snap snap)
    {
        if (S(vp, snap.P) is not { } s) return;
        float r = 5f * vp.Scale, t = 1.6f * vp.Scale;
        uint col = C(EditorTheme.Cyan);
        switch (snap.Kind)
        {
            case SnapKind.Point:
                dl.AddRect(s - new Vector2(r), s + new Vector2(r), col, 0, ImDrawFlags.None, t);
                break;
            case SnapKind.Line:
                dl.AddQuad(s + new Vector2(0, -r * 1.3f), s + new Vector2(r * 1.3f, 0), s + new Vector2(0, r * 1.3f), s + new Vector2(-r * 1.3f, 0), col, t);
                break;
            default:
                dl.AddLine(s - new Vector2(r, 0), s + new Vector2(r, 0), col, t);
                dl.AddLine(s - new Vector2(0, r), s + new Vector2(0, r), col, t);
                break;
        }
    }

    /// <summary>A room's name with lines of detail under it (its area, heights), on a dark tab.</summary>
    static void Label(ImDrawListPtr dl, Vector2 at, string name, string lines, bool selected, float sc, bool column)
    {
        var small = SmallFont;
        var bold = ImGui.GetIO().Fonts.Fonts[1];
        var (a, b) = LabelRect(at, name, lines, column, sc);
        float w = b.X - a.X, h = b.Y - a.Y;
        dl.AddRectFilled(a + new Vector2(0, 2), a + new Vector2(w, h + 2), C(new Vector4(0, 0, 0, 0.35f)), 4);
        dl.AddRectFilled(a, a + new Vector2(w, h), C(new Vector4(0.1f, 0.105f, 0.115f, 0.82f)), 4);
        if (selected) dl.AddRect(a, a + new Vector2(w, h), C(EditorTheme.Amber), 4);
        var s1 = ImGui.CalcTextSize(name);
        dl.AddText(bold, bold.FontSize, new Vector2(at.X - s1.X / 2, a.Y + 3), C(selected ? EditorTheme.Amber : EditorTheme.Text), name);
        float y = a.Y + 3 + s1.Y;
        foreach (var line in lines.Split('\n'))
        {
            float lw = small.CalcTextSizeA(small.FontSize, float.MaxValue, 0, line).X;
            dl.AddText(small, small.FontSize, new Vector2(at.X - lw / 2, y), C(EditorTheme.TextDim), line);
            y += small.FontSize;
        }
    }

    static ImFontPtr SmallFont
    {
        get
        {
            var fonts = ImGui.GetIO().Fonts.Fonts;
            return fonts.Size > 2 ? fonts[2] : fonts[0];
        }
    }

    /// <summary>Room for the floor and ceiling handles on a selected room's label (pixels at scale 1).</summary>
    const float HandleColumn = 24f;

    /// <summary>Where a room label is drawn: centred on its text, a selected one wider on the right for its handles.</summary>
    static (Vector2 Min, Vector2 Max) LabelRect(Vector2 at, string name, string lines, bool selected, float sc)
    {
        var size = LabelSize(name, lines);
        var min = at - size / 2;
        var max = at + size / 2;
        if (selected) max.X += HandleColumn * sc;
        size = max - min;
        if (selected && size.Y < 46 * sc) (min.Y, max.Y) = (at.Y - 23 * sc, at.Y + 23 * sc);   // tall enough for both
        return (min, max);
    }

    /// <summary>How big a room label's text block is, in pixels.</summary>
    static Vector2 LabelSize(string name, string lines)
    {
        var small = SmallFont;
        var s1 = ImGui.CalcTextSize(name);
        float w = s1.X, h = s1.Y;
        foreach (var line in lines.Split('\n'))
        {
            w = MathF.Max(w, small.CalcTextSizeA(small.FontSize, float.MaxValue, 0, line).X);
            h += small.FontSize;
        }
        return new Vector2(w + 14, h + 6);
    }

    /// <summary>A small measurement tag.</summary>
    static void Tag(ImDrawListPtr dl, Vector2 at, string text)
    {
        var size = ImGui.CalcTextSize(text);
        var a = at - size / 2 - new Vector2(6, 3);
        var b = at + size / 2 + new Vector2(6, 3);
        dl.AddRectFilled(a, b, C(new Vector4(0.08f, 0.085f, 0.095f, 0.9f)), 3);
        dl.AddRect(a, b, C(EditorTheme.Amber, 0.7f), 3);
        dl.AddText(at - size / 2, C(EditorTheme.Text), text);
    }

    void Line(ImDrawListPtr dl, ViewportState vp, Vector2 a, Vector2 b, uint col, float thickness)
    {
        if (S(vp, a) is { } pa && S(vp, b) is { } pb) dl.AddLine(pa, pb, col, thickness);
    }

    void Polyline(ImDrawListPtr dl, ViewportState vp, IReadOnlyList<Vector2> pts, uint col, float thickness)
    {
        for (int i = 0; i + 1 < pts.Count; i++) Line(dl, vp, pts[i], pts[i + 1], col, thickness);
    }

    void Loop(ImDrawListPtr dl, ViewportState vp, IReadOnlyList<Vector2> pts, uint col, float thickness, bool dashed = false)
    {
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            if (!dashed)
            {
                Line(dl, vp, a, b, col, thickness);
                continue;
            }
            DashedLine(dl, vp, a, b, col, thickness);
        }
    }

    void DashedLine(ImDrawListPtr dl, ViewportState vp, Vector2 a, Vector2 b, uint col, float thickness)
    {
        float length = Vector2.Distance(a, b);
        int dashes = Math.Max(1, (int)(length / 0.3f));
        for (int k = 0; k < dashes; k += 2)
            Line(dl, vp, Vector2.Lerp(a, b, k / (float)dashes), Vector2.Lerp(a, b, MathF.Min(1, (k + 1) / (float)dashes)), col, thickness);
    }

    /// <summary>A room label's lines under its name: its area, then (one zone) its heights, or how many zones.</summary>
    static string RoomLine(BuildingActor b, FoundRoom room)
    {
        string text = $"{MathF.Abs(room.Area.Area):0.#} m²";
        if (room.Info is { Empty: true }) return text + "  ·  empty space";
        if (room.Zones.Count > 1) return text + $"  ·  {room.Zones.Count} zones";
        string heights = ZoneLine(b, room.Zones[0]);
        return heights.Length > 0 ? text + "\n" + heights : text;
    }

    /// <summary>A zone's heights, a line each: its floor (raised, sunk, sloping, stepped) and a lowered ceiling. Empty
    /// when it's all the storey's own.</summary>
    static string ZoneLine(BuildingActor b, FoundZone zone)
    {
        var lines = new List<string>();
        if (zone.Below != null)
        {
            if (zone.Open) return "open to the room below";
            var (flo, fhi) = b.FloorRange(zone);
            lines.Add(fhi - flo > 0.005f ? $"over the room below, {flo:+0.##;-0.##;0} to {fhi:+0.##;-0.##;0} m" : $"over the room below, {flo:+0.##;-0.##;0} m");
            float own = b.CeilingAt(zone);
            if (own < b.StoreyHeight - b.FloorThickness - 0.005f) lines.Add($"ceiling {own:0.##} m");
            return string.Join("\n", lines);
        }
        var (lo, hi) = b.FloorRange(zone);
        if (zone.Info is { Taper: true } && hi - lo > 0.005f) lines.Add($"taper {lo:+0.##;-0.##;0} to {hi:+0.##;-0.##;0} m");
        else if (hi - lo > 0.005f) lines.Add($"{(b.StepsOf(zone) is { } st ? $"{st.Count} steps" : "slope")} {lo:+0.##;-0.##;0} to {hi:+0.##;-0.##;0} m");
        else if (MathF.Abs(lo) > 0.005f) lines.Add($"floor {lo:+0.##;-0.##} m");
        var (clo, chi) = b.CeilingRange(zone);
        if (chi - clo > 0.005f) lines.Add($"ceiling {(zone.Info is { TaperCeiling: true } ? "taper" : "slope")} {clo:0.##} to {chi:0.##} m");
        else if (clo < b.StoreyHeight - b.FloorThickness - 0.005f) lines.Add($"ceiling {clo:0.##} m");
        else if (clo > b.StoreyHeight - b.FloorThickness + 0.005f)
            lines.Add($"ceiling {clo:0.##} m, up through {(clo > b.RoofUnderside(zone) + 0.005f ? "the roof" : "the storey above")}");
        return string.Join("\n", lines);
    }

    /// <summary>A zone's tag: its heights in small type (or a dot when it has none), on a dark tab.</summary>
    static void ZoneTag(ImDrawListPtr dl, Vector2 at, string lines, bool primary, bool picked, float sc, bool column)
    {
        var small = SmallFont;
        var (a, b) = TagRect(at, lines, column, sc);
        if (lines.Length == 0 && !column)
        {
            dl.AddCircleFilled(at, 3f * sc, C(picked ? EditorTheme.Amber : new Vector4(1, 1, 1, 0.45f)), 12);
            return;
        }
        dl.AddRectFilled(a + new Vector2(0, 2), b + new Vector2(0, 2), C(new Vector4(0, 0, 0, 0.3f)), 3);
        dl.AddRectFilled(a, b, C(new Vector4(0.08f, 0.09f, 0.1f, 0.78f)), 3);
        if (picked) dl.AddRect(a, b, C(EditorTheme.Amber, primary ? 1f : 0.6f), 3);
        float y = at.Y - TagSize(lines).Y / 2 + 3;
        foreach (var line in lines.Split('\n'))
        {
            if (line.Length == 0) continue;
            float lw = small.CalcTextSizeA(small.FontSize, float.MaxValue, 0, line).X;
            dl.AddText(small, small.FontSize, new Vector2(at.X - lw / 2, y), C(picked ? EditorTheme.Amber : EditorTheme.Text), line);
            y += small.FontSize;
        }
    }

    static Vector2 TagSize(string lines)
    {
        var small = SmallFont;
        float w = 0, h = 0;
        foreach (var line in lines.Split('\n'))
        {
            if (line.Length == 0) continue;
            w = MathF.Max(w, small.CalcTextSizeA(small.FontSize, float.MaxValue, 0, line).X);
            h += small.FontSize;
        }
        return new Vector2(w + 10, h + 6);
    }

    /// <summary>Where a zone tag is drawn (with room on the right for its handles when it has them).</summary>
    static (Vector2 Min, Vector2 Max) TagRect(Vector2 at, string lines, bool column, float sc)
    {
        var size = TagSize(lines);
        var min = at - size / 2;
        var max = at + size / 2;
        if (!column) return (min, max);
        max.X += HandleColumn * sc;
        if (max.Y - min.Y < 46 * sc) (min.Y, max.Y) = (at.Y - 23 * sc, at.Y + 23 * sc);
        return (min, max);
    }

    void FillQuad(ImDrawListPtr dl, ViewportState vp, Vector2[] q, uint col)
    {
        if (S(vp, q[0]) is { } a && S(vp, q[1]) is { } b && S(vp, q[2]) is { } c && S(vp, q[3]) is { } d)
            dl.AddQuadFilled(a, b, c, d, col);
    }

    readonly Dictionary<FoundArea, (List<int> Tris, List<Vector2> Verts)> _triangles = new();
    object _trianglesFor;

    void FillArea(ImDrawListPtr dl, ViewportState vp, FoundArea area, uint col)
    {
        // Rooms change only when the building is rebuilt.
        if (!ReferenceEquals(_trianglesFor, In.Building.Result))
        {
            _triangles.Clear();
            _trianglesFor = In.Building.Result;
        }
        if (!_triangles.TryGetValue(area, out var t))
        {
            var tris = Triangulator.Triangulate(area.Outline, area.Holes.Cast<IReadOnlyList<Vector2>>().ToList(), out var verts);
            _triangles[area] = t = (tris, verts);
        }
        for (int i = 0; i + 2 < t.Tris.Count; i += 3)
            if (S(vp, t.Verts[t.Tris[i]]) is { } a && S(vp, t.Verts[t.Tris[i + 1]]) is { } b && S(vp, t.Verts[t.Tris[i + 2]]) is { } c)
                dl.AddTriangleFilled(a, b, c, col);
    }

    // ---------------------------------------------------------------- the bar over the viewport

    /// <summary>The building's name, the storey tabs, Plan and Leave, along the top of the viewport (a child window,
    /// so it takes the mouse from the view under it); the counts in the bottom corner.</summary>
    public void DrawBar(ViewportState vp, float scale)
    {
        if (!In.Active) return;
        var b = In.Building;
        float pad = 8f * scale;
        ImGui.SetCursorScreenPos(vp.Origin + new Vector2(pad));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, EditorTheme.Panel with { W = 0.94f });
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 5f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6f, 5f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4f, 4f) * scale);
        if (ImGui.BeginChild("##insidebar", Vector2.Zero, ImGuiChildFlags.AutoResizeX | ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding | ImGuiChildFlags.Borders,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            float h = MathF.Round(ImGui.GetFontSize() * 1.75f);
            var p = ImGui.GetCursorScreenPos();
            float isz = h * 0.56f;
            Widgets.DrawIcon(ImGui.GetWindowDrawList(), Icon.Building, p + new Vector2(2, (h - isz) / 2), isz, C(EditorTheme.Amber));
            ImGui.Dummy(new Vector2(isz + 6, h));
            ImGui.SameLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (h - ImGui.GetFontSize()) / 2);
            ImGui.PushFont(ImGui.GetIO().Fonts.Fonts[1]);
            ImGui.TextUnformatted(b.Name);
            ImGui.PopFont();
            ImGui.SameLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - (h - ImGui.GetFontSize()) / 2);
            Widgets.Divider();
            for (int k = 0; k < In.StoreyCount; k++)
            {
                ImGui.SameLine();
                ImGui.PushID(k);
                if (Widgets.TextButton(InteriorEditor.StoreyShort(k), Icon.None, k == In.Storey, $"{InteriorEditor.StoreyName(k)} (Page Up/Down)")) In.SetStorey(k);
                ImGui.PopID();
            }
            ImGui.SameLine();
            Widgets.Divider();
            ImGui.SameLine();
            if (Widgets.ToolButton("plan", Icon.Plan, "Look straight down at this storey, the storeys above and the roof hidden (F)", _view == CameraView.Plan))
            {
                _tilted = false;
                FramePlan();
            }
            ImGui.SameLine();
            if (Widgets.ToolButton("tilt", Icon.Room, "Look at the storey at an angle, to see floor, wall and ramp heights (T)", _view == CameraView.Tilted)) ToggleTilt();
            ImGui.SameLine();
            if (Widgets.TextButton("Leave building", Icon.Exit, false, "Back to the whole level (Esc)")) In.Leave();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        // The storey's counts in the bottom-right corner.
        var dl = ImGui.GetWindowDrawList();
        string text = In.Summary();
        var size = ImGui.CalcTextSize(text);
        var at = vp.Origin + vp.Size - size - new Vector2(12, 10) * scale;
        dl.AddRectFilled(at - new Vector2(8, 4) * scale, at + size + new Vector2(8, 4) * scale, C(EditorTheme.Panel, 0.85f), 4 * scale);
        dl.AddText(at, C(EditorTheme.Text), text);
    }
}
