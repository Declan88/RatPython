using System.Numerics;
using ImGuiNET;
using Rat.Building;
using Rat.Core;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Graphics;
using Rat.Platform;
using Rat.Rhi;
using SDL;

namespace Rat.Editor;

/// <summary>
/// The 3D view: the level drawn by the game's renderer into a texture the size of the panel, with the grid, icons
/// for things that have no shape (lights, player starts), the selection's outline and the transform gizmo drawn over
/// it. Clicking picks an actor (Ctrl adds or removes, Shift adds), dragging on empty space selects with a box.
/// </summary>
public sealed unsafe class ViewportPanel : IDisposable
{
    readonly EditorContext _ctx;
    readonly Window _window;
    readonly Renderer _renderer;
    readonly ImGuiLayer _gui;
    public readonly EditorCamera Camera = new();
    readonly Gizmo _gizmo = new();
    readonly ViewportState _vp = new();
    readonly InteriorView _inside;
    GpuTexture _target;
    nint _textureId;
    bool _visible;

    // Camera and mouse modes.
    bool _flying, _panning, _orbiting, _pressing, _boxing;
    /// <summary>Which of the round view buttons at the top right is being dragged (-1: none): 0 pan, 1 zoom.</summary>
    int _navDrag = -1;
    Vector2 _pressAt;
    /// <summary>Raw mouse motion since the last frame (relative mode while flying), from the window's events.</summary>
    public Vector2 MouseDelta;

    public ViewportPanel(EditorContext ctx, Window window, Renderer renderer, ImGuiLayer gui)
    {
        _ctx = ctx;
        _window = window;
        _renderer = renderer;
        _gui = gui;
        _vp.Camera = Camera;
        _vp.Scale = gui.Scale;
        _inside = new InteriorView(ctx, Camera);
    }

    /// <summary>A point of the plan inside a building in window pixels (scripted UI checks).</summary>
    public Vector2? PlanToScreen(Vector2 p) => _ctx.Interior.Active ? _vp.ToScreen(_ctx.Interior.ToWorld(p, _ctx.Interior.PlanHeight)) : null;

    /// <summary>A point of the view given as fractions of its size, in window pixels (scripted UI checks).</summary>
    public Vector2 FractionToScreen(Vector2 f) => _vp.Origin + _vp.Size * f;

    /// <summary>The status bar's hint while inside a building (null outside).</summary>
    public string InteriorHint => _inside.Hint;
    /// <summary>The viewport's size in pixels (as last drawn).</summary>
    public Vector2 ViewSize => _vp.Size;

    public bool Flying => _flying;
    public bool Hovered => _vp.Hovered;

    // ---------------------------------------------------------------- UI pass

    public void Draw(float dt)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        bool open = ImGui.Begin("Viewport", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse);
        ImGui.PopStyleVar();
        _visible = open;
        if (!open)
        {
            ImGui.End();
            return;
        }
        var avail = ImGui.GetContentRegionAvail();
        int w = Math.Max(16, (int)avail.X), h = Math.Max(16, (int)avail.Y);
        EnsureTarget(w, h);
        var origin = ImGui.GetCursorScreenPos();
        var size = new Vector2(w, h);
        ImGui.SetNextItemAllowOverlap();   // the inside-a-building bar sits over it
        ImGui.InvisibleButton("##view", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var dl = ImGui.GetWindowDrawList();
        dl.AddImage(_textureId, origin, origin + size);

        _vp.Origin = origin;
        _vp.Size = size;
        _vp.Mouse = ImGui.GetIO().MousePos - origin;
        bool overView = ImGui.IsItemHovered();
        _vp.Hovered = overView || _flying;
        Camera.View.Aspect = size.X / size.Y;
        DropTarget();

        // The round buttons at the top right, dragged to pan or zoom (for a touchpad with no middle button). While
        // the mouse is on one, or one is held, the view itself doesn't take the mouse.
        int navHot = _flying || _panning || _orbiting ? -1 : NavAt(ImGui.GetIO().MousePos);
        if (_navDrag < 0 && navHot >= 0 && overView && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _navDrag = navHot;
        if (_navDrag >= 0)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _navDrag = -1;
            else
            {
                var d = ImGui.GetIO().MouseDelta;
                if (_navDrag == 0) PanView(d.X, d.Y);
                else
                {
                    float distance = MathF.Max(1f, Vector3.Distance(Camera.Pivot, Camera.Position));
                    Camera.Dolly(-d.Y * MathF.Max(0.02f, distance * 0.006f));   // up: in
                }
            }
        }
        if (navHot >= 0 || _navDrag >= 0) _vp.Hovered = false;

        Navigate(dt);
        bool free = !_flying && !_panning && !_orbiting && _navDrag < 0;
        bool inside = _ctx.Interior.Active || _ctx.Interior.Building != null;
        if (inside)
        {
            _inside.Update(_vp, free);
            if ((_vp.Hovered || ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) && !_flying && !ImGuiLayer.WantsText) _inside.Shortcuts();
            inside = _ctx.Interior.Active;
        }
        else
        {
            _inside.Update(_vp, false);   // follows leaving (puts the camera back)
            bool gizmoOwns = free && _gizmo.Update(_vp, _ctx);
            if (free && !gizmoOwns) Select();
            if (_vp.Hovered && !_flying && !ImGuiLayer.WantsText) Shortcuts();
        }

        dl.PushClipRect(origin, origin + size, true);
        if (_ctx.Settings.ShowIcons) DrawIcons(dl);
        if (inside) _inside.Draw(dl, _vp);
        else
        {
            DrawSelection(dl);
            _gizmo.Draw(dl, _vp, _ctx);
        }
        if (_boxing)
        {
            var a = origin + _pressAt;
            var b = ImGui.GetIO().MousePos;
            dl.AddRectFilled(Vector2.Min(a, b), Vector2.Max(a, b), ImGui.GetColorU32(EditorTheme.Amber with { W = 0.08f }));
            dl.AddRect(Vector2.Min(a, b), Vector2.Max(a, b), ImGui.GetColorU32(EditorTheme.Amber with { W = 0.8f }));
        }
        DrawOverlay(dl);
        DrawNavButtons(dl);
        if (_dropping is { } dropping) DrawDrop(dl, dropping);
        dl.PopClipRect();
        if (inside) _inside.DrawBar(_vp, _gui.Scale);
        ImGui.End();
    }

    void EnsureTarget(int w, int h)
    {
        if (_target != null && _target.Width == w && _target.Height == h) return;
        var gpu = GpuDevice.Current;
        var old = _target;
        _target = GpuTexture.Create("editor viewport", w, h, gpu.SwapchainFormat,
            SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
        var texture = Texture2D.Wrap(_target, gpu.LinearClamp);
        if (_textureId == 0) _textureId = _gui.Renderer.Register(texture, opaque: true);
        else _gui.Renderer.Replace(_textureId, texture, opaque: true);
        old?.Dispose();   // SDL frees it once the frames using it are done
    }

    // ---------------------------------------------------------------- dropping things in from the Place panel

    PlaceItem _dropping;
    Vector3 _dropAt;
    Actor _dropOn;

    /// <summary>The view takes what's dragged from the Place panel: it shows where it would land while over the
    /// view, and adds it there on release.</summary>
    unsafe void DropTarget()
    {
        _dropping = null;
        if (!ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(Placing.Payload, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        if (payload.NativePtr != null && Placing.Dragging is { } item)
        {
            (_dropAt, _dropOn) = DropPoint(_vp.Mouse);
            _dropping = item;
            if (payload.IsDelivery())
            {
                int storey = _dropOn is BuildingActor b ? StoreyUnder(b, _vp.Mouse) : 0;
                Placing.Drop(_ctx, item, _dropAt, _dropOn, storey);
                Placing.Dragging = null;
                _dropping = null;
                ImGui.SetWindowFocus();
            }
        }
        ImGui.EndDragDropTarget();
    }

    /// <summary>Where something dropped at a pixel lands: on the first surface under it, else on the ground plane,
    /// else a little way out. Also the actor whose surface it is.</summary>
    (Vector3, Actor) DropPoint(Vector2 local)
    {
        var (o, dir) = _vp.RayAt(local);
        var hit = Trace(o, dir, out float t);
        if (t < 5000f) return (o + dir * t, hit);
        if (dir.Y < -0.01f) return (o + dir * (-o.Y / dir.Y), null);
        return (o + dir * 10f, null);
    }

    void DrawDrop(ImDrawListPtr dl, PlaceItem item)
    {
        var at = _ctx.Settings.SnapPoint(_dropAt);
        if (_vp.ToScreen(at) is not { } p) return;
        float sc = _gui.Scale;
        uint amber = ImGui.GetColorU32(EditorTheme.Amber);
        // A ring on the ground and a pin up from it.
        var ring = new List<Vector2>();
        for (int i = 0; i <= 32; i++)
        {
            float a = i / 32f * MathF.Tau;
            if (_vp.ToScreen(at + new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * 0.6f) is { } q) ring.Add(q);
        }
        for (int i = 0; i + 1 < ring.Count; i++) dl.AddLine(ring[i], ring[i + 1], amber, 2f * sc);
        var top = _vp.ToScreen(at + new Vector3(0, 1.2f, 0)) ?? p - new Vector2(0, 40 * sc);
        dl.AddLine(p, top, amber, 2f * sc);
        dl.AddCircleFilled(p, 3.5f * sc, amber, 12);
        string text = item.Kind switch
        {
            PlaceKind.Room when _dropOn is BuildingActor b => $"Draw rooms inside {b.Name}",
            PlaceKind.Opening when _dropOn is BuildingActor b => $"Add doors and windows to {b.Name}",
            PlaceKind.Opening => "Drop on a building",
            PlaceKind.Room => "Add a one-room building",
            _ => $"Add {item.Label}",
        };
        float isz = ImGui.GetFontSize() * 1.2f;
        var ts = ImGui.CalcTextSize(text);
        var a0 = top + new Vector2(-(isz + ts.X + 22 * sc) / 2, -ts.Y - 14 * sc);
        var a1 = a0 + new Vector2(isz + ts.X + 22 * sc, ts.Y + 10 * sc);
        dl.AddRectFilled(a0 + new Vector2(0, 2), a1 + new Vector2(0, 2), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.4f)), 4 * sc);
        dl.AddRectFilled(a0, a1, ImGui.GetColorU32(new Vector4(0.1f, 0.105f, 0.115f, 0.92f)), 4 * sc);
        dl.AddRect(a0, a1, amber, 4 * sc);
        Widgets.DrawIcon(dl, item.Icon, a0 + new Vector2(7 * sc, (a1.Y - a0.Y - isz) / 2), isz, amber);
        dl.AddText(a0 + new Vector2(isz + 14 * sc, 5 * sc), ImGui.GetColorU32(EditorTheme.Text), text);
    }

    // ---------------------------------------------------------------- camera

    void Navigate(float dt)
    {
        var io = ImGui.GetIO();
        var s = _ctx.Settings;
        // Right button: look around and fly.
        if (!_flying && _vp.Hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !_gizmo.Dragging)
        {
            _flying = true;
            _window.RelativeMouse = true;
            MouseDelta = Vector2.Zero;
        }
        if (_flying)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Right))
            {
                _flying = false;
                _window.RelativeMouse = false;
            }
            else
            {
                Camera.Look(MouseDelta.X, MouseDelta.Y);
                var k = _window.KeysDown;
                var move = new Vector3(
                    (k[(int)Key.D] ? 1 : 0) - (k[(int)Key.A] ? 1 : 0),
                    (k[(int)Key.E] ? 1 : 0) - (k[(int)Key.Q] ? 1 : 0),
                    (k[(int)Key.W] ? 1 : 0) - (k[(int)Key.S] ? 1 : 0));
                if (io.MouseWheel != 0) s.CameraSpeed = Math.Clamp(s.CameraSpeed * MathF.Pow(1.25f, io.MouseWheel), 0.5f, 200f);
                float boost = k[(int)Key.LShift] || k[(int)Key.RShift] ? 3f : 1f;
                Camera.Fly(move, s.CameraSpeed * boost, dt);
            }
        }
        MouseDelta = Vector2.Zero;
        if (_flying) return;

        // Middle button (a three-finger drag on many touchpads): pan; Alt + left: orbit; wheel: dolly. Looking down at a
        // building's plan (straight down or tilted) the pan slides across the ground, keeping the height and the view.
        if (!_panning && _vp.Hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _panning = true;
        if (_panning)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Middle)) _panning = false;
            else PanView(io.MouseDelta.X, io.MouseDelta.Y);
            return;
        }
        if (!_orbiting && _vp.Hovered && io.KeyAlt && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _orbiting = true;
            if (_ctx.Selection.Primary is { } p) Camera.Pivot = ActorBounds(p).Center;
            else if (Vector3.Distance(Camera.Pivot, Camera.Position) < 0.5f) Camera.Pivot = Camera.Position + Camera.Forward * 10f;
        }
        if (_orbiting)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _orbiting = false;
            else Camera.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
            return;
        }
        if (_vp.Hovered && io.MouseWheel != 0)
        {
            float distance = MathF.Max(1f, Vector3.Distance(Camera.Pivot, Camera.Position));
            Camera.Dolly(io.MouseWheel * MathF.Max(0.3f, distance * 0.12f));
        }
    }

    /// <summary>Pans by a mouse movement in pixels: across the ground when looking down at a building's plan (straight
    /// down or tilted, so that view stays), otherwise sideways and up with the view.</summary>
    void PanView(float dx, float dy)
    {
        float depth = MathF.Max(1f, Vector3.Dot(Camera.Pivot - Camera.Position, Camera.Forward));
        float mpp = Camera.MetresPerPixel(depth, _vp.Size.Y);
        if (_ctx.Interior.Active && (_inside.InPlanView || _inside.InTiltedView)) PanAcross(dx * mpp, dy * mpp);
        else Camera.Pan(dx, dy, mpp);
    }

    /// <summary>The round view buttons at the top right: centre (in window pixels) and radius of the pan (0) and zoom
    /// (1) buttons.</summary>
    (Vector2 Centre, float R)[] NavButtons()
    {
        float sc = _gui.Scale, r = 15f * sc, margin = 12f * sc;
        var first = _vp.Origin + new Vector2(_vp.Size.X - margin - r, margin + r);
        return [(first, r), (first + new Vector2(0, r * 2.5f), r)];
    }

    int NavAt(Vector2 mouse)
    {
        var buttons = NavButtons();
        for (int i = 0; i < buttons.Length; i++)
            if (Vector2.Distance(mouse, buttons[i].Centre) <= buttons[i].R) return i;
        return -1;
    }

    void DrawNavButtons(ImDrawListPtr dl)
    {
        var buttons = NavButtons();
        var mouse = ImGui.GetIO().MousePos;
        Icon[] icons = [Icon.Pan, Icon.Zoom];
        string[] tips = ["Drag to pan the view (or the middle mouse button)", "Drag up to zoom in, down to zoom out (or the wheel)"];
        for (int i = 0; i < buttons.Length; i++)
        {
            var (c, r) = buttons[i];
            bool held = _navDrag == i, hot = held || (_navDrag < 0 && !_flying && Vector2.Distance(mouse, c) <= r);
            dl.AddCircleFilled(c + new Vector2(0, 1.5f * _gui.Scale), r, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), 24);
            dl.AddCircleFilled(c, r, ImGui.GetColorU32(held ? EditorTheme.Amber with { W = 0.55f } : hot ? new Vector4(0.32f, 0.34f, 0.37f, 0.9f) : new Vector4(0.12f, 0.13f, 0.14f, 0.7f)), 24);
            dl.AddCircle(c, r, ImGui.GetColorU32(new Vector4(1, 1, 1, hot ? 0.35f : 0.15f)), 24, 1f);
            float s = r * 1.1f;
            Widgets.DrawIcon(dl, icons[i], c - new Vector2(s * 0.5f), s, ImGui.GetColorU32(hot ? Vector4.One : EditorTheme.Text));
            if (hot && !held) ImGui.SetTooltip(tips[i]);
        }
    }

    /// <summary>Slides the camera across the ground, keeping its height and the way it looks: as a drag of the plan by
    /// (<paramref name="dx"/>, <paramref name="dy"/>) metres on screen (right, down).</summary>
    void PanAcross(float dx, float dy)
    {
        var right = Camera.Right with { Y = 0 };
        if (right.LengthSquared() < 1e-6f) return;
        right = Vector3.Normalize(right);
        var ahead = new Vector3(-right.Z, 0, right.X);   // screen up, along the ground
        if (Vector3.Dot(ahead, Camera.Up with { Y = 0 }) + Vector3.Dot(ahead, Camera.Forward with { Y = 0 }) < 0) ahead = -ahead;
        var delta = -right * dx + ahead * dy;
        Camera.View.Position += delta;
        Camera.Pivot += delta;
    }

    /// <summary>Points the camera at the selection (F).</summary>
    public void FrameSelection()
    {
        var b = Aabb.Empty;
        foreach (var a in _ctx.Selection.Actors) b.Include(ActorBounds(a));
        if (b.IsValid) Camera.Frame(b.Min, b.Max);
    }

    // ---------------------------------------------------------------- picking and selecting

    void Select()
    {
        var io = ImGui.GetIO();
        if (_vp.Hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && !io.KeyAlt && !io.KeyCtrl && !io.KeyShift &&
            Pick(_vp.Mouse) is BuildingActor building)
        {
            _pressing = _boxing = false;
            _ctx.Interior.Enter(building, StoreyUnder(building, _vp.Mouse));
            return;
        }
        if (!_pressing && _vp.Hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !io.KeyAlt)
        {
            _pressing = true;
            _boxing = false;
            _pressAt = _vp.Mouse;
        }
        if (!_pressing) return;
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (Vector2.Distance(_pressAt, _vp.Mouse) > 5f * _gui.Scale) _boxing = true;
            return;
        }
        _pressing = false;
        if (_boxing)
        {
            _boxing = false;
            BoxSelect(Vector2.Min(_pressAt, _vp.Mouse), Vector2.Max(_pressAt, _vp.Mouse), io.KeyShift || io.KeyCtrl);
            return;
        }
        var hit = Pick(_vp.Mouse);
        if (io.KeyCtrl) _ctx.Selection.Toggle(hit);
        else if (io.KeyShift) _ctx.Selection.Add(hit);
        else _ctx.Selection.Set(hit);
    }

    /// <summary>The storey of a building under a viewport pixel (where the ray first meets its triangles).</summary>
    static int StoreyUnder(BuildingActor b, Vector2 local, ViewportState vp)
    {
        var (o, dir) = vp.RayAt(local);
        float best = float.MaxValue;
        if (b.Result is { } r)
            foreach (var section in r.Sections.Values)
                for (int i = 0; i + 2 < section.Indices.Length; i += 3)
                    if (RayTriangle(o, dir, section.Positions[section.Indices[i]], section.Positions[section.Indices[i + 1]], section.Positions[section.Indices[i + 2]], out float t) && t < best)
                        best = t;
        if (best == float.MaxValue || !Matrix4x4.Invert(b.ActorTransform.ToMatrix(), out var inv)) return 0;
        var local3 = Vector3.Transform(o + dir * (best + 0.01f), inv);
        return b.StoreyAt(local3.Y);
    }

    int StoreyUnder(BuildingActor b, Vector2 local) => StoreyUnder(b, local, _vp);

    void BoxSelect(Vector2 a, Vector2 b, bool add)
    {
        var picked = new List<Actor>();
        foreach (var actor in EditableActors())
        {
            if (_vp.Camera.Project(ActorBounds(actor).Center, _vp.Size) is not { } p) continue;
            if (p.X >= a.X && p.X <= b.X && p.Y >= a.Y && p.Y <= b.Y) picked.Add(actor);
        }
        if (add) _ctx.Selection.SetMany(_ctx.Selection.Actors.Concat(picked).ToList());
        else _ctx.Selection.SetMany(picked);
    }

    /// <summary>The level's actors as the editor shows them: not WorldSettings, not the helpers builders make.</summary>
    IEnumerable<Actor> EditableActors() =>
        _ctx.World.Actors.Where(a => !a.IsTransient && !a.IsPendingKill && a is not WorldSettings);

    /// <summary>The actor under a viewport pixel: an icon, a builder's triangles, or whatever the physics trace hits.</summary>
    public Actor Pick(Vector2 local)
    {
        // Icons sit in front of everything.
        if (_ctx.Settings.ShowIcons)
        {
            Actor iconHit = null;
            float bestPx = 14f * _gui.Scale;
            foreach (var a in EditableActors())
            {
                if (HasShape(a) || _vp.Camera.Project(a.ActorLocation, _vp.Size) is not { } p) continue;
                float d = Vector2.Distance(p, local);
                if (d < bestPx) { bestPx = d; iconHit = a; }
            }
            if (iconHit != null) return iconHit;
        }
        var (o, dir) = _vp.RayAt(local);
        return Trace(o, dir, out _);
    }

    /// <summary>The first actor a ray meets (a builder's triangles, or whatever physics hits) and how far along
    /// (float.MaxValue: nothing).</summary>
    Actor Trace(Vector3 o, Vector3 dir, out float best)
    {
        best = float.MaxValue;
        Actor hit = null;
        foreach (var a in EditableActors())
        {
            if (a is not BuilderActor { Result: { } r }) continue;
            var bounds = r.Bounds;
            if (!bounds.IsValid || !RayBox(o, dir, bounds, out float tBox) || tBox > best) continue;
            foreach (var section in r.Sections.Values)
            {
                var pos = section.Positions;
                var idx = section.Indices;
                for (int i = 0; i + 2 < idx.Length; i += 3)
                    if (RayTriangle(o, dir, pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]], out float t) && t < best)
                    {
                        best = t;
                        hit = a;
                    }
            }
        }
        if (PhysicsScene.Of(_ctx.World) is { } physics &&
            physics.LineTrace(o, o + dir * MathF.Min(best, 5000f), out var h, uint.MaxValue) && h.Distance < best)
        {
            best = h.Distance;
            hit = null;
            var actor = h.Owner switch { ActorComponent c => c.Owner, Actor a => a, _ => null };
            while (actor is { IsTransient: true, Owner: { } owner }) actor = owner;   // a builder's helper picks the builder
            if (actor is { IsTransient: false } && actor is not WorldSettings) hit = actor;
        }
        return hit;
    }

    static bool RayBox(Vector3 o, Vector3 d, Aabb b, out float t)
    {
        float t0 = 0, t1 = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z, di = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
            float mn = i == 0 ? b.Min.X : i == 1 ? b.Min.Y : b.Min.Z, mx = i == 0 ? b.Max.X : i == 1 ? b.Max.Y : b.Max.Z;
            if (MathF.Abs(di) < 1e-8f)
            {
                if (oi < mn || oi > mx) { t = 0; return false; }
                continue;
            }
            float a = (mn - oi) / di, c = (mx - oi) / di;
            if (a > c) (a, c) = (c, a);
            t0 = MathF.Max(t0, a);
            t1 = MathF.Min(t1, c);
            if (t0 > t1) { t = 0; return false; }
        }
        t = t0;
        return true;
    }

    static bool RayTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 1e-4f;
    }

    /// <summary>Whether an actor has something to see (else it gets an icon).</summary>
    static bool HasShape(Actor a) =>
        a is BuilderActor { TriangleCount: > 0 } || a.Components.Any(c => c is ModelComponent or StaticGeometryComponent);

    /// <summary>An actor's world bounds: its geometry's, or a small box round its location.</summary>
    public Aabb ActorBounds(Actor a)
    {
        if (a is BuilderActor { Result: { } r } && r.TriangleCount > 0) return r.Bounds;
        var b = Aabb.Empty;
        if (Rat.Framework.RenderScene.Of(_ctx.World) is { } scene)
            foreach (var item in scene.Scene.Items)
                if (item.Owner == a || (item.Owner is ActorComponent c && c.Owner == a)) b.Include(item.WorldBounds);
        if (!b.IsValid) b = new Aabb(a.ActorLocation - new Vector3(0.25f), a.ActorLocation + new Vector3(0.25f));
        return b;
    }

    // ---------------------------------------------------------------- keys

    void Shortcuts()
    {
        var io = ImGui.GetIO();
        if (io.KeyCtrl || io.KeyAlt) return;
        var s = _ctx.Settings;
        if (ImGui.IsKeyPressed(ImGuiKey.Q, false)) s.Tool = TransformTool.Select;
        if (ImGui.IsKeyPressed(ImGuiKey.W, false)) s.Tool = TransformTool.Move;
        if (ImGui.IsKeyPressed(ImGuiKey.E, false)) s.Tool = TransformTool.Rotate;
        if (ImGui.IsKeyPressed(ImGuiKey.R, false)) s.Tool = TransformTool.Scale;
        if (ImGui.IsKeyPressed(ImGuiKey.F, false)) FrameSelection();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) _ctx.Selection.Clear();
    }

    // ---------------------------------------------------------------- overlays

    void DrawIcons(ImDrawListPtr dl)
    {
        float r = 11f * _gui.Scale;
        foreach (var a in EditableActors())
        {
            if (HasShape(a) || _vp.ToScreen(a.ActorLocation) is not { } p) continue;
            if (Vector3.Dot(a.ActorLocation - Camera.Position, Camera.Forward) > 300f) continue;
            bool selected = _ctx.Selection.Contains(a);
            var icon = a switch
            {
                Rat.Framework.PointLight or DirectionalLight or SkyLight => Icon.Light,
                _ when a.Class.Name.Contains("PlayerStart") => Icon.Start,
                _ when a.Class.Name.Contains("Camera") => Icon.Camera,
                _ => Icon.Actor,
            };
            dl.AddCircleFilled(p + new Vector2(0, 1.5f * _gui.Scale), r, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), 20);
            dl.AddCircleFilled(p, r, ImGui.GetColorU32(new Vector4(0.12f, 0.125f, 0.135f, 0.92f)), 20);
            dl.AddCircle(p, r, ImGui.GetColorU32(selected ? EditorTheme.Amber : new Vector4(1, 1, 1, 0.25f)), 20, (selected ? 2f : 1f) * _gui.Scale);
            float s = r * 1.15f;
            Widgets.DrawIcon(dl, icon, p - new Vector2(s / 2), s, ImGui.GetColorU32(selected ? EditorTheme.Amber : EditorTheme.Text));
            if (Vector2.Distance(p, _vp.Mouse + _vp.Origin) < r) dl.AddText(p + new Vector2(r + 4 * _gui.Scale, -r * 0.6f), ImGui.GetColorU32(EditorTheme.Text), a.Name);
        }
    }

    void DrawSelection(ImDrawListPtr dl)
    {
        uint col = ImGui.GetColorU32(EditorTheme.Amber with { W = 0.85f });
        foreach (var a in _ctx.Selection.Actors)
        {
            if (!HasShape(a)) continue;
            var b = ActorBounds(a);
            Span<Vector3> c =
            [
                new(b.Min.X, b.Min.Y, b.Min.Z), new(b.Max.X, b.Min.Y, b.Min.Z), new(b.Max.X, b.Min.Y, b.Max.Z), new(b.Min.X, b.Min.Y, b.Max.Z),
                new(b.Min.X, b.Max.Y, b.Min.Z), new(b.Max.X, b.Max.Y, b.Min.Z), new(b.Max.X, b.Max.Y, b.Max.Z), new(b.Min.X, b.Max.Y, b.Max.Z),
            ];
            ReadOnlySpan<int> edges = [0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7];
            for (int i = 0; i < edges.Length; i += 2)
                DrawLine3D(dl, c[edges[i]], c[edges[i + 1]], col, 1.6f * _gui.Scale);
        }
    }

    /// <summary>A world-space line, clipped against the near plane so a box round the camera still draws.</summary>
    void DrawLine3D(ImDrawListPtr dl, Vector3 a, Vector3 b, uint col, float thickness)
    {
        float near = Camera.View.Near * 1.5f;
        float da = Vector3.Dot(a - Camera.Position, Camera.Forward) - near, db = Vector3.Dot(b - Camera.Position, Camera.Forward) - near;
        if (da < 0 && db < 0) return;
        if (da < 0) a = Vector3.Lerp(a, b, da / (da - db));
        else if (db < 0) b = Vector3.Lerp(a, b, da / (da - db));
        if (_vp.ToScreen(a) is { } pa && _vp.ToScreen(b) is { } pb) dl.AddLine(pa, pb, col, thickness);
    }

    void DrawOverlay(ImDrawListPtr dl)
    {
        var s = _ctx.Settings;
        string mode = _flying ? $"Flying  {s.CameraSpeed:0.#} m/s  (wheel: speed, Shift: faster)" : null;
        if (mode == null) return;
        var at = _vp.Origin + new Vector2(10f * _gui.Scale, _vp.Size.Y - 10f * _gui.Scale - ImGui.GetFontSize());
        dl.AddText(at + new Vector2(1, 1), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.7f)), mode);
        dl.AddText(at, ImGui.GetColorU32(EditorTheme.Text), mode);
    }

    // ---------------------------------------------------------------- GPU pass

    /// <summary>Compiles the pipelines a newly opened level draws with (and the grid's), before its first frame.</summary>
    public void PrecacheFor(World world)
    {
        if (Rat.Framework.RenderScene.Of(world) is not { } scene) return;
        scene.Feature<GridFeature>();
        _renderer.PrecachePipelines(scene.Scene);
    }

    /// <summary>Draws the level into the viewport's texture (inside the GPU frame, before the UI pass).</summary>
    public void RenderView()
    {
        if (!_visible || _target == null || Rat.Framework.RenderScene.Of(_ctx.World) is not { } scene) return;
        var grid = scene.Feature<GridFeature>();
        grid.Visible = _ctx.Settings.ShowGrid;
        grid.CellSize = _ctx.Settings.GridSize;
        grid.Height = _ctx.Interior.Active ? _ctx.Interior.ToWorld(Vector2.Zero, _ctx.Interior.FloorHeight).Y + 0.01f : 0f;
        scene.PrepareFrame();
        Camera.View.Aspect = _target.Width / (float)_target.Height;
        _renderer.Output = _target;
        _renderer.Render(scene.Scene, Camera.View);
        _renderer.Output = null;
    }

    public void Dispose()
    {
        if (_window.RelativeMouse) _window.RelativeMouse = false;
        _target?.Dispose();
    }
}
