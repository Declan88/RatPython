using System.Numerics;
using ImGuiNET;
using Rat.Editor.Gui;
using Rat.Framework;

namespace Rat.Editor;

/// <summary>What the viewport knows this frame: its camera, where its picture is on screen, and the mouse.</summary>
public sealed class ViewportState
{
    public EditorCamera Camera;
    /// <summary>The picture's top-left corner in window pixels, and its size.</summary>
    public Vector2 Origin, Size;
    /// <summary>The mouse relative to <see cref="Origin"/>.</summary>
    public Vector2 Mouse;
    public bool Hovered;
    public float Scale = 1f;

    public Vector2? ToScreen(Vector3 world) => Camera.Project(world, Size) is { } p ? p + Origin : null;
    public (Vector3 origin, Vector3 direction) MouseRay => Camera.Ray(Mouse, Size);
    public (Vector3 origin, Vector3 direction) RayAt(Vector2 local) => Camera.Ray(local, Size);
}

/// <summary>
/// The move / rotate / scale handles on the selection (Unreal's transform widget). Arrows move along an axis, the
/// squares between two arrows move in that plane, the centre moves in the view's plane; rings rotate; boxes scale (the
/// centre box evenly). Snapping follows the toolbar's grid, angle and scale steps. The primary selection is the pivot;
/// every selected actor moves with it, and the whole drag is one undo step.
/// </summary>
public sealed class Gizmo
{
    enum Part { None, X, Y, Z, XY, XZ, YZ, Center }

    Part _hover, _drag;
    Vector3 _pivot, _pivot0, _grab0, _planeNormal;
    readonly Vector3[] _axes = new Vector3[3];
    float _length;
    Vector2 _mouse0;
    float _angle;
    readonly List<(Actor actor, Transform start)> _start = new();
    string _readout;

    public bool Dragging => _drag != Part.None;
    public bool Hovered => _hover != Part.None;

    static readonly Part[] AxisParts = [Part.X, Part.Y, Part.Z];

    /// <summary>Works out the handles' place and size for this frame; returns false when nothing is selected.</summary>
    bool Layout(ViewportState vp, EditorContext ctx)
    {
        var primary = ctx.Selection.Primary;
        if (primary == null || ctx.Settings.Tool == TransformTool.Select) return false;
        if (!Dragging) _pivot = primary.ActorLocation;
        if (!Dragging)
        {
            bool local = ctx.Settings.LocalSpace || ctx.Settings.Tool == TransformTool.Scale;
            var r = local ? primary.ActorRotation : Quaternion.Identity;
            _axes[0] = Vector3.Transform(Vector3.UnitX, r);
            _axes[1] = Vector3.Transform(Vector3.UnitY, r);
            _axes[2] = Vector3.Transform(Vector3.UnitZ, r);
        }
        float depth = MathF.Max(0.2f, Vector3.Dot(_pivot - vp.Camera.Position, vp.Camera.Forward));
        _length = vp.Camera.MetresPerPixel(depth, vp.Size.Y) * 92f * vp.Scale;
        return true;
    }

    static int AxisOf(Part p) => p switch { Part.X => 0, Part.Y => 1, Part.Z => 2, _ => -1 };
    static (int, int) PlaneOf(Part p) => p switch { Part.XY => (0, 1), Part.XZ => (0, 2), Part.YZ => (1, 2), _ => (-1, -1) };

    /// <summary>Hover and drag handling. Returns true while the gizmo owns the mouse (hovered or dragging), so
    /// the viewport doesn't also pick or box-select.</summary>
    public bool Update(ViewportState vp, EditorContext ctx)
    {
        if (!Layout(vp, ctx))
        {
            _hover = Part.None;
            if (Dragging) EndDrag(ctx);
            return false;
        }
        if (Dragging)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                EndDrag(ctx);
                return true;
            }
            Drag(vp, ctx);
            return true;
        }
        _hover = vp.Hovered && !ImGui.GetIO().KeyAlt ? HitTest(vp, ctx.Settings.Tool) : Part.None;
        if (_hover != Part.None && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) BeginDrag(vp, ctx);
        return _hover != Part.None;
    }

    // ---------------------------------------------------------------- hit testing (in screen pixels)

    Part HitTest(ViewportState vp, TransformTool tool)
    {
        var mouse = vp.Mouse + vp.Origin;
        if (vp.ToScreen(_pivot) is not { } centre) return Part.None;
        float tol = 7f * vp.Scale;
        if (tool == TransformTool.Rotate)
        {
            Part best = Part.None;
            float bestD = tol;
            for (int i = 0; i < 3; i++)
            {
                float d = RingDistance(vp, i, mouse);
                if (d < bestD) { bestD = d; best = AxisParts[i]; }
            }
            return best;
        }
        if (Vector2.Distance(mouse, centre) < 9f * vp.Scale) return Part.Center;
        if (tool == TransformTool.Move)
            foreach (var plane in new[] { Part.XY, Part.XZ, Part.YZ })
            {
                var (i, j) = PlaneOf(plane);
                if (PlaneQuad(vp, i, j) is { } q && InQuad(mouse, q)) return plane;
            }
        Part axis = Part.None;
        float bestAxis = tol;
        for (int i = 0; i < 3; i++)
        {
            if (vp.ToScreen(_pivot + _axes[i] * _length * 0.18f) is not { } a || vp.ToScreen(_pivot + _axes[i] * _length * 1.12f) is not { } b) continue;
            float d = SegmentDistance(mouse, a, b);
            if (d < bestAxis) { bestAxis = d; axis = AxisParts[i]; }
        }
        return axis;
    }

    Vector2[] PlaneQuad(ViewportState vp, int i, int j)
    {
        float a = _length * 0.28f, b = _length * 0.5f;
        var pts = new[] { _pivot + _axes[i] * a + _axes[j] * a, _pivot + _axes[i] * b + _axes[j] * a, _pivot + _axes[i] * b + _axes[j] * b, _pivot + _axes[i] * a + _axes[j] * b };
        var q = new Vector2[4];
        for (int k = 0; k < 4; k++)
        {
            if (vp.ToScreen(pts[k]) is not { } s) return null;
            q[k] = s;
        }
        return q;
    }

    static bool InQuad(Vector2 p, Vector2[] q)
    {
        int sign = 0;
        for (int k = 0; k < 4; k++)
        {
            var a = q[k];
            var b = q[(k + 1) % 4];
            float c = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            int s = c > 0 ? 1 : c < 0 ? -1 : 0;
            if (s == 0) continue;
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return true;
    }

    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }

    const int RingSegments = 64;

    Vector3 RingPoint(int axis, float angle)
    {
        var u = _axes[(axis + 1) % 3];
        var v = _axes[(axis + 2) % 3];
        return _pivot + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * _length;
    }

    float RingDistance(ViewportState vp, int axis, Vector2 mouse)
    {
        float best = float.MaxValue;
        Vector2? prev = null;
        for (int k = 0; k <= RingSegments; k++)
        {
            var s = vp.ToScreen(RingPoint(axis, k * MathF.Tau / RingSegments));
            if (s.HasValue && prev.HasValue) best = MathF.Min(best, SegmentDistance(mouse, prev.Value, s.Value));
            prev = s;
        }
        return best;
    }

    // ---------------------------------------------------------------- dragging

    static Vector3? RayPlane((Vector3 origin, Vector3 direction) ray, Vector3 point, Vector3 normal)
    {
        float denom = Vector3.Dot(ray.direction, normal);
        if (MathF.Abs(denom) < 1e-5f) return null;
        float t = Vector3.Dot(point - ray.origin, normal) / denom;
        return t < 0 ? null : ray.origin + ray.direction * t;
    }

    Vector3 DragPlane(ViewportState vp, TransformTool tool)
    {
        var view = vp.Camera.Forward;
        if (tool == TransformTool.Rotate && AxisOf(_drag) is var r and >= 0) return _axes[r];
        if (_drag == Part.Center) return -view;
        var (i, j) = PlaneOf(_drag);
        if (i >= 0) return Vector3.Normalize(Vector3.Cross(_axes[i], _axes[j]));
        var a = _axes[AxisOf(_drag)];
        // The plane holding the axis that faces the camera best.
        var n = Vector3.Cross(a, Vector3.Cross(view, a));
        return n.LengthSquared() > 1e-6f ? Vector3.Normalize(n) : Vector3.Normalize(Vector3.Cross(a, vp.Camera.Up));
    }

    void BeginDrag(ViewportState vp, EditorContext ctx)
    {
        _drag = _hover;
        _pivot0 = _pivot;
        _mouse0 = vp.Mouse;
        _angle = 0;
        _planeNormal = DragPlane(vp, ctx.Settings.Tool);
        _grab0 = RayPlane(vp.MouseRay, _pivot0, _planeNormal) ?? _pivot0;
        _start.Clear();
        var name = ctx.Settings.Tool switch { TransformTool.Rotate => "Rotate", TransformTool.Scale => "Scale", _ => "Move" };
        ctx.Undo.Begin(ctx.Selection.Count > 1 ? $"{name} {ctx.Selection.Count} actors" : $"{name} {ctx.Selection.Primary.Name}");
        foreach (var a in ctx.Selection.Actors)
        {
            ctx.Undo.Modify(a);
            _start.Add((a, a.ActorTransform));
        }
    }

    void EndDrag(EditorContext ctx)
    {
        _drag = Part.None;
        _readout = null;
        _start.Clear();
        ctx.Undo.End();
    }

    void Drag(ViewportState vp, EditorContext ctx)
    {
        var s = ctx.Settings;
        var hit = RayPlane(vp.MouseRay, _pivot0, _planeNormal);
        switch (s.Tool)
        {
            case TransformTool.Move:
            {
                if (hit is not { } p) return;
                var delta = p - _grab0;
                int axis = AxisOf(_drag);
                var (pi, pj) = PlaneOf(_drag);
                IEnumerable<int> moving = axis >= 0 ? [axis] : pi >= 0 ? [pi, pj] : [0, 1, 2];
                if (axis >= 0) delta = _axes[axis] * Vector3.Dot(delta, _axes[axis]);
                else if (pi >= 0) delta -= _planeNormal * Vector3.Dot(delta, _planeNormal);
                if (s.GridSnap)
                    foreach (int i in moving)
                    {
                        // World handles land on grid lines; local ones move in whole grid steps.
                        float along = s.LocalSpace ? Vector3.Dot(delta, _axes[i]) : Vector3.Dot(_pivot0 + delta, _axes[i]);
                        delta += _axes[i] * (s.SnapLength(along) - along);
                    }
                foreach (var (actor, start) in _start) actor.ActorLocation = start.Location + delta;
                _pivot = _pivot0 + delta;
                _readout = $"{delta.X:0.##}, {delta.Y:0.##}, {delta.Z:0.##}";
                break;
            }
            case TransformTool.Rotate:
            {
                int axis = AxisOf(_drag);
                if (axis < 0 || hit is not { } p) return;
                var n = _axes[axis];
                var v0 = _grab0 - _pivot0;
                var v1 = p - _pivot0;
                v0 -= n * Vector3.Dot(v0, n);
                v1 -= n * Vector3.Dot(v1, n);
                if (v0.LengthSquared() < 1e-8f || v1.LengthSquared() < 1e-8f) return;
                float degrees = MathF.Atan2(Vector3.Dot(Vector3.Cross(v0, v1), n), Vector3.Dot(v0, v1)) * 180f / MathF.PI;
                // Keep turning past 180 degrees: unwrap against the last angle.
                while (degrees - _angle > 180f) degrees -= 360f;
                while (degrees - _angle < -180f) degrees += 360f;
                _angle = degrees;
                float snapped = s.SnapAngle(degrees);
                var q = Quaternion.CreateFromAxisAngle(n, snapped * MathF.PI / 180f);
                foreach (var (actor, start) in _start)
                    actor.ActorTransform = new Transform(_pivot0 + Vector3.Transform(start.Location - _pivot0, q),
                        Quaternion.Normalize(Quaternion.Concatenate(start.Rotation, q)), start.Scale);
                _readout = $"{snapped:0.#}°";
                break;
            }
            case TransformTool.Scale:
            {
                float factor;
                int axis = AxisOf(_drag);
                if (_drag == Part.Center)
                {
                    var d = vp.Mouse - _mouse0;
                    factor = MathF.Max(0.01f, 1f + (d.X - d.Y) / (120f * vp.Scale));
                }
                else
                {
                    if (hit is not { } p) return;
                    float g = Vector3.Dot(_grab0 - _pivot0, _axes[axis]);
                    if (MathF.Abs(g) < 1e-5f) return;
                    factor = Vector3.Dot(p - _pivot0, _axes[axis]) / g;
                }
                foreach (var (actor, start) in _start)
                {
                    var sc = start.Scale;
                    float Scaled(float v) => MathF.Max(0.01f, s.SnapScale(v * factor));
                    sc = axis switch
                    {
                        0 => sc with { X = Scaled(sc.X) },
                        1 => sc with { Y = Scaled(sc.Y) },
                        2 => sc with { Z = Scaled(sc.Z) },
                        _ => new Vector3(Scaled(sc.X), Scaled(sc.Y), Scaled(sc.Z)),
                    };
                    actor.ActorTransform = new Transform(start.Location, start.Rotation, sc);
                }
                _readout = $"x{factor:0.##}";
                break;
            }
        }
        foreach (var (actor, _) in _start) actor.RerunConstruction();
    }

    // ---------------------------------------------------------------- drawing

    public void Draw(ImDrawListPtr dl, ViewportState vp, EditorContext ctx)
    {
        if (!Layout(vp, ctx) || vp.ToScreen(_pivot) is not { } centre) return;
        var tool = ctx.Settings.Tool;
        float th = 2.6f * vp.Scale;
        Vector4[] colors = [EditorTheme.AxisX, EditorTheme.AxisY, EditorTheme.AxisZ];
        uint Color(Part p, Vector4 c, float alpha = 1f) =>
            ImGui.GetColorU32((_drag == p || (_drag == Part.None && _hover == p) ? EditorTheme.Amber : c) with { W = alpha });

        if (tool == TransformTool.Rotate)
        {
            var view = vp.Camera.Forward;
            for (int i = 0; i < 3; i++)
            {
                var part = AxisParts[i];
                Vector2? prev = null;
                Vector3 prevWorld = default;
                for (int k = 0; k <= RingSegments; k++)
                {
                    var w = RingPoint(i, k * MathF.Tau / RingSegments);
                    var sp = vp.ToScreen(w);
                    if (sp.HasValue && prev.HasValue)
                    {
                        // The half of the ring facing away from the camera is drawn faint.
                        bool front = Vector3.Dot((w + prevWorld) * 0.5f - _pivot, view) < 0.02f * _length;
                        dl.AddLine(prev.Value, sp.Value, Color(part, colors[i], front ? 1f : 0.28f), th);
                    }
                    prev = sp;
                    prevWorld = w;
                }
            }
            if (Dragging && AxisOf(_drag) is var axis and >= 0)
            {
                // The swept angle as a fan.
                var n = _axes[axis];
                var v0 = _grab0 - _pivot0;
                v0 -= n * Vector3.Dot(v0, n);
                if (v0.LengthSquared() > 1e-8f)
                {
                    v0 = Vector3.Normalize(v0) * _length;
                    float a = ctx.Settings.SnapAngle(_angle) * MathF.PI / 180f;
                    int steps = Math.Max(2, (int)(MathF.Abs(a) / 0.1f));
                    for (int k = 0; k < steps; k++)
                    {
                        var q0 = Quaternion.CreateFromAxisAngle(n, a * k / steps);
                        var q1 = Quaternion.CreateFromAxisAngle(n, a * (k + 1) / steps);
                        if (vp.ToScreen(_pivot + Vector3.Transform(v0, q0)) is { } p0 && vp.ToScreen(_pivot + Vector3.Transform(v0, q1)) is { } p1)
                            dl.AddTriangleFilled(centre, p0, p1, ImGui.GetColorU32(EditorTheme.Amber with { W = 0.22f }));
                    }
                    if (vp.ToScreen(_pivot + v0) is { } s0) dl.AddLine(centre, s0, ImGui.GetColorU32(EditorTheme.Amber with { W = 0.7f }), 1.5f * vp.Scale);
                }
            }
        }
        else
        {
            if (tool == TransformTool.Move)
                foreach (var plane in new[] { Part.XY, Part.XZ, Part.YZ })
                {
                    var (i, j) = PlaneOf(plane);
                    if (PlaneQuad(vp, i, j) is not { } q) continue;
                    var mix = (colors[i] + colors[j]) * 0.5f;
                    bool hot = _drag == plane || (_drag == Part.None && _hover == plane);
                    dl.AddQuadFilled(q[0], q[1], q[2], q[3], ImGui.GetColorU32((hot ? EditorTheme.Amber : mix) with { W = hot ? 0.55f : 0.28f }));
                    dl.AddQuad(q[0], q[1], q[2], q[3], ImGui.GetColorU32((hot ? EditorTheme.Amber : mix) with { W = 0.8f }), 1.2f * vp.Scale);
                }
            for (int i = 0; i < 3; i++)
            {
                if (vp.ToScreen(_pivot + _axes[i] * _length * 0.18f) is not { } a || vp.ToScreen(_pivot + _axes[i] * _length) is not { } b) continue;
                var part = AxisParts[i];
                // An axis pointing at the camera is short on screen: fade it rather than flicker under the cursor.
                float shown = Math.Clamp((Vector2.Distance(a, b) / (40f * vp.Scale)), 0.15f, 1f);
                uint col = Color(part, colors[i], shown);
                dl.AddLine(a, b, col, th);
                var dir = b - a;
                if (dir.LengthSquared() < 1e-4f) continue;
                dir = Vector2.Normalize(dir);
                var perp = new Vector2(-dir.Y, dir.X);
                if (tool == TransformTool.Move)
                {
                    float h = 13f * vp.Scale, w = 5.5f * vp.Scale;
                    dl.AddTriangleFilled(b + dir * h, b + perp * w, b - perp * w, col);
                }
                else
                {
                    float h = 5.5f * vp.Scale;
                    dl.AddRectFilled(b - new Vector2(h), b + new Vector2(h), col);
                }
            }
            bool centreHot = _drag == Part.Center || (_drag == Part.None && _hover == Part.Center);
            uint cc = ImGui.GetColorU32(centreHot ? EditorTheme.Amber : new Vector4(0.92f, 0.93f, 0.95f, 0.9f));
            if (tool == TransformTool.Scale) dl.AddRectFilled(centre - new Vector2(6f * vp.Scale), centre + new Vector2(6f * vp.Scale), cc);
            else dl.AddCircle(centre, 6.5f * vp.Scale, cc, 16, 2f * vp.Scale);
        }

        if (_readout != null)
        {
            var at = vp.Mouse + vp.Origin + new Vector2(18, 14) * vp.Scale;
            var size = ImGui.CalcTextSize(_readout);
            var pad = new Vector2(6, 3) * vp.Scale;
            dl.AddRectFilled(at - pad, at + size + pad, ImGui.GetColorU32(new Vector4(0.06f, 0.06f, 0.07f, 0.88f)), 3f * vp.Scale);
            dl.AddText(at, ImGui.GetColorU32(EditorTheme.Amber), _readout);
        }
    }
}
