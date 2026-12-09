using System.Numerics;
using ImGuiNET;

namespace Rat.Editor.Gui;

/// <summary>Line icons drawn with the draw list (no icon font, no emoji), in a square of side <c>s</c> at
/// <c>p</c>.</summary>
public enum Icon
{
    None, Select, Move, Rotate, Scale, World, Local, Grid, Angle, Play, Stop, Bake, Save, Open, New, Undo, Redo, Camera,
    Light, Start, Actor, Eye, Plus, Trash, Building, Wall, Room, Door, Window, Hole, Storeys, Exit, Plan,
    Opening, Roof, Arch, Slab, Terrain, Water, Stairs, Ladder, Railing, AlongPath, Brush, Volume, Bulb, Person, Ramp,
    Cut, Inset, Zone, Pan, Zoom,
}

/// <summary>Editor controls with depth: raised buttons with a lit top edge and a soft shadow under them, inset
/// toggles that glow amber when on.</summary>
public static class Widgets
{
    static float S => ImGui.GetFontSize();

    /// <summary>A square toolbar button with an icon (and a tooltip). Returns true when clicked.</summary>
    public static bool ToolButton(string id, Icon icon, string tooltip, bool active = false, bool enabled = true)
    {
        float size = MathF.Round(S * 1.75f);
        var p = ImGui.GetCursorScreenPos();
        ImGui.PushID(id);
        if (!enabled) ImGui.BeginDisabled();
        bool clicked = ImGui.InvisibleButton("b", new Vector2(size, size));
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled), held = ImGui.IsItemActive();
        if (!enabled) ImGui.EndDisabled();
        ImGui.PopID();
        var dl = ImGui.GetWindowDrawList();
        Raised(dl, p, p + new Vector2(size), active, hovered && enabled, held);
        var color = !enabled ? EditorTheme.TextDim with { W = 0.5f } : active ? EditorTheme.Amber : hovered ? Vector4.One : EditorTheme.Text;
        float pad = size * 0.22f;
        DrawIcon(dl, icon, p + new Vector2(pad), size - 2 * pad, ImGui.GetColorU32(color));
        if (hovered && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
        return clicked && enabled;
    }

    /// <summary>A button with text (and optionally an icon in front), raised like the tool buttons.</summary>
    public static bool TextButton(string label, Icon icon = Icon.None, bool active = false, string tooltip = null, bool accent = false)
    {
        float h = MathF.Round(S * 1.75f);
        var textSize = ImGui.CalcTextSize(label);
        float iconW = icon != Icon.None ? h * 0.56f + S * 0.4f : 0;
        float w = MathF.Round(textSize.X + iconW + S * 1.3f);
        var p = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(label, new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered(), held = ImGui.IsItemActive();
        var dl = ImGui.GetWindowDrawList();
        if (accent)
        {
            // The call to action (Play): amber body.
            var top = held ? new Vector4(0.75f, 0.5f, 0.15f, 1) : hovered ? new Vector4(1f, 0.76f, 0.35f, 1) : new Vector4(0.98f, 0.7f, 0.28f, 1);
            var bottom = top * new Vector4(0.82f, 0.78f, 0.7f, 1);
            Shadow(dl, p, p + new Vector2(w, h));
            dl.AddRectFilledMultiColor(p, p + new Vector2(w, h), ImGui.GetColorU32(top), ImGui.GetColorU32(top), ImGui.GetColorU32(bottom), ImGui.GetColorU32(bottom));
            dl.AddRect(p, p + new Vector2(w, h), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)), 3f);
        }
        else Raised(dl, p, p + new Vector2(w, h), active, hovered, held);
        var color = accent ? new Vector4(0.12f, 0.08f, 0.02f, 1) : active ? EditorTheme.Amber : EditorTheme.Text;
        float x = p.X + S * 0.65f;
        if (icon != Icon.None)
        {
            float isz = h * 0.56f;
            DrawIcon(dl, icon, new Vector2(x, p.Y + (h - isz) / 2), isz, ImGui.GetColorU32(color));
            x += isz + S * 0.4f;
        }
        dl.AddText(new Vector2(x, p.Y + (h - textSize.Y) / 2), ImGui.GetColorU32(color), label);
        if (hovered && tooltip != null) ImGui.SetTooltip(tooltip);
        return clicked;
    }

    /// <summary>A raised surface: darker body, lit top edge, thin dark outline and a soft shadow below. Pressed or
    /// active ones sink (inset, amber edge).</summary>
    public static void Raised(ImDrawListPtr dl, Vector2 a, Vector2 b, bool active, bool hovered, bool held)
    {
        float r = ImGui.GetStyle().FrameRounding;
        if (active || held)
        {
            dl.AddRectFilled(a, b, ImGui.GetColorU32(EditorTheme.Well), r);
            dl.AddRectFilled(a, new Vector2(b.X, a.Y + 2), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), r);
            if (active)
            {
                dl.AddRectFilled(a, b, ImGui.GetColorU32(EditorTheme.Amber with { W = 0.1f }), r);
                dl.AddRect(a, b, ImGui.GetColorU32(EditorTheme.Amber with { W = 0.55f }), r);
            }
            else dl.AddRect(a, b, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)), r);
            return;
        }
        Shadow(dl, a, b);
        var top = hovered ? EditorTheme.RaisedTop + new Vector4(0.03f, 0.03f, 0.03f, 0) : EditorTheme.RaisedTop;
        var bottom = hovered ? EditorTheme.Raised + new Vector4(0.03f, 0.03f, 0.03f, 0) : EditorTheme.Raised;
        uint t = ImGui.GetColorU32(top), bt = ImGui.GetColorU32(bottom);
        dl.AddRectFilled(a, b, bt, r);
        dl.AddRectFilledMultiColor(a + new Vector2(1, 1), new Vector2(b.X - 1, (a.Y + b.Y) / 2), t, t, bt, bt);
        dl.AddLine(new Vector2(a.X + r, a.Y + 1), new Vector2(b.X - r, a.Y + 1), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.09f)));
        dl.AddRect(a, b, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)), r);
    }

    public static void Shadow(ImDrawListPtr dl, Vector2 a, Vector2 b)
    {
        for (int i = 1; i <= 3; i++)
            dl.AddRectFilled(a + new Vector2(0, i), b + new Vector2(0, i), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.09f)), ImGui.GetStyle().FrameRounding + i);
    }

    /// <summary>A thin vertical divider between toolbar groups (an engraved line: dark, then light).</summary>
    public static void Divider()
    {
        float h = MathF.Round(S * 1.75f);
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float x = p.X + S * 0.45f;
        dl.AddLine(new Vector2(x, p.Y + h * 0.15f), new Vector2(x, p.Y + h * 0.85f), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)));
        dl.AddLine(new Vector2(x + 1, p.Y + h * 0.15f), new Vector2(x + 1, p.Y + h * 0.85f), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.06f)));
        ImGui.Dummy(new Vector2(S * 0.9f, h));
    }

    /// <summary>A section heading inside a panel: small caps-like dim text with an engraved rule after it.</summary>
    public static void Section(string title)
    {
        ImGui.Spacing();
        var dl = ImGui.GetWindowDrawList();
        ImGui.TextColored(EditorTheme.TextDim, title.ToUpperInvariant());
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        float x0 = max.X + S * 0.5f, x1 = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
        float y = (min.Y + max.Y) / 2;
        if (x1 > x0)
        {
            dl.AddLine(new Vector2(x0, y), new Vector2(x1, y), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.55f)));
            dl.AddLine(new Vector2(x0, y + 1), new Vector2(x1, y + 1), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.05f)));
        }
    }

    // ---------------------------------------------------------------- icons

    /// <summary>Icons drawn from the design mockup's SVG (see <see cref="SvgIcon"/>).</summary>
    static readonly Dictionary<Icon, string> Svg = new()
    {
        [Icon.Wall] = "M3 7h18v12H3z|M3 13h18M9 7v6M15 7v6M6 13v6M12 13v6M18 13v6",
        [Icon.Opening] = "M4 20V4h16v16|M9 20v-7a3 3 0 0 1 6 0v7|M2 20h20",
        [Icon.Room] = "M4 8l8-4 8 4v9l-8 4-8-4z|M4 8l8 4 8-4M12 12v9",
        [Icon.Building] = "M5 21V4h14v17M3 21h18|M8.5 8h2M13.5 8h2M8.5 12h2M13.5 12h2M8.5 16h2M13.5 16h2",
        [Icon.Roof] = "M2 12l10-7 10 7|M5 10v9h14v-9|M9 19v-5h6v5",
        [Icon.Arch] = "M3 20V11a9 9 0 0 1 18 0v9|M7 20v-9a5 5 0 0 1 10 0v9",
        [Icon.Slab] = "M2 13l10-5 10 5-10 5z|M2 13v2.5l10 5 10-5V13",
        [Icon.Terrain] = "M2 19l6-9 4 5 3-3.5 7 7.5z|M7 7.5l1-1.5 1 1.5",
        [Icon.Water] = "M3 8c2-2 4-2 6 0s4 2 6 0 4-2 6 0|M3 13c2-2 4-2 6 0s4 2 6 0 4-2 6 0|M3 18c2-2 4-2 6 0s4 2 6 0 4-2 6 0",
        [Icon.Stairs] = "M3 20h5v-4h4v-4h4V8h5|M3 20h18V8",
        [Icon.Ladder] = "M7 3v18M17 3v18M7 7h10M7 11h10M7 15h10M7 19h10",
        [Icon.Railing] = "M2 8h20M4 8v12M12 8v12M20 8v12M2 14h20",
        [Icon.AlongPath] = "M3 19c3-11 15-11 18 0|O5.2 13.6 1.4|O9 9.6 1.4|O15 9.6 1.4|O18.8 13.6 1.4",
        [Icon.Brush] = "R4 4 16 16 1.5|~2,2.2 M4 12h16|~2,2.2 M12 4v16",
        [Icon.Volume] = "~2.6,2.2 M4 7l8-4 8 4v10l-8 4-8-4z",
        [Icon.Bulb] = "M9 18h6M10 21h4|M12 3a6 6 0 0 0-4 10.5V16h8v-2.5A6 6 0 0 0 12 3z",
        [Icon.Person] = "O12 7 3|M6 21v-2a6 6 0 0 1 12 0v2|M4 21h16",
        [Icon.Ramp] = "M2 19h20V8z|M5 12.5l6-3.4M8.2 8.4l2.8.7-.9 2.7",
        [Icon.Cut] = "R3 5 18 14 1.5|~2,2 M12 3v18",
        [Icon.Inset] = "R3 4 18 16 1.5|~2,1.8 M7.5 8.5h9v7h-9z",
        [Icon.Zone] = "R3 4 18 16 1.5|~2,1.8 M3 13h9V4",
    };

    /// <summary>The icons drawn from SVG, with their specs.</summary>
    public static IReadOnlyDictionary<Icon, string> SvgIcons => Svg;

    public static void DrawIcon(ImDrawListPtr dl, Icon icon, Vector2 p, float s, uint col)
    {
        if (Svg.TryGetValue(icon, out var spec))
        {
            SvgIcon.Draw(dl, spec, p, s, col, s < 18 ? 2f : 1.6f);
            return;
        }
        float t = MathF.Max(1.5f, s * 0.09f);
        Vector2 P(float x, float y) => p + new Vector2(x * s, y * s);
        void L(float x0, float y0, float x1, float y1) => dl.AddLine(P(x0, y0), P(x1, y1), col, t);
        void Arrow(float x0, float y0, float x1, float y1, float head = 0.2f)
        {
            L(x0, y0, x1, y1);
            var d = Vector2.Normalize(new Vector2(x1 - x0, y1 - y0));
            var n = new Vector2(-d.Y, d.X);
            var tip = new Vector2(x1, y1);
            var a = tip - d * head + n * head * 0.7f;
            var b = tip - d * head - n * head * 0.7f;
            L(a.X, a.Y, x1, y1);
            L(b.X, b.Y, x1, y1);
        }
        switch (icon)
        {
            case Icon.Select:
                dl.AddTriangle(P(0.2f, 0.08f), P(0.2f, 0.85f), P(0.78f, 0.58f), col, t);
                L(0.5f, 0.66f, 0.66f, 0.95f);
                break;
            case Icon.Move:
                Arrow(0.5f, 0.5f, 0.5f, 0.02f); Arrow(0.5f, 0.5f, 0.5f, 0.98f);
                Arrow(0.5f, 0.5f, 0.02f, 0.5f); Arrow(0.5f, 0.5f, 0.98f, 0.5f);
                break;
            case Icon.Rotate:
                dl.PathArcTo(P(0.5f, 0.5f), s * 0.38f, -MathF.PI * 0.35f, MathF.PI * 1.25f, 20);
                dl.PathStroke(col, ImDrawFlags.None, t);
                {
                    float a = -MathF.PI * 0.35f;
                    var e = new Vector2(0.5f + MathF.Cos(a) * 0.38f, 0.5f + MathF.Sin(a) * 0.38f);
                    L(e.X, e.Y, e.X + 0.02f, e.Y + 0.26f);
                    L(e.X, e.Y, e.X - 0.24f, e.Y - 0.04f);
                }
                break;
            case Icon.Scale:
                dl.AddRect(P(0.06f, 0.4f), P(0.6f, 0.94f), col, 0, ImDrawFlags.None, t);
                Arrow(0.4f, 0.6f, 0.94f, 0.06f, 0.24f);
                break;
            case Icon.World:
                dl.AddCircle(P(0.5f, 0.5f), s * 0.44f, col, 24, t);
                dl.AddEllipse(P(0.5f, 0.5f), new Vector2(s * 0.18f, s * 0.44f), col, 0, 20, t);
                L(0.08f, 0.5f, 0.92f, 0.5f);
                break;
            case Icon.Local:
                dl.AddQuad(P(0.5f, 0.06f), P(0.92f, 0.28f), P(0.5f, 0.5f), P(0.08f, 0.28f), col, t);
                L(0.08f, 0.28f, 0.08f, 0.72f); L(0.92f, 0.28f, 0.92f, 0.72f); L(0.5f, 0.5f, 0.5f, 0.94f);
                L(0.08f, 0.72f, 0.5f, 0.94f); L(0.92f, 0.72f, 0.5f, 0.94f);
                break;
            case Icon.Grid:
                for (int i = 0; i < 4; i++)
                {
                    float v = 0.08f + i * 0.28f;
                    L(v, 0.08f, v, 0.92f);
                    L(0.08f, v, 0.92f, v);
                }
                break;
            case Icon.Angle:
                L(0.08f, 0.9f, 0.92f, 0.9f);
                L(0.08f, 0.9f, 0.75f, 0.15f);
                dl.PathArcTo(P(0.08f, 0.9f), s * 0.45f, -0.84f, 0f, 10);
                dl.PathStroke(col, ImDrawFlags.None, t);
                break;
            case Icon.Play:
                dl.AddTriangleFilled(P(0.18f, 0.08f), P(0.18f, 0.92f), P(0.9f, 0.5f), col);
                break;
            case Icon.Stop:
                dl.AddRectFilled(P(0.15f, 0.15f), P(0.85f, 0.85f), col, s * 0.08f);
                break;
            case Icon.Bake:
                dl.AddCircle(P(0.5f, 0.5f), s * 0.2f, col, 16, t);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.Tau / 8;
                    var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    L(0.5f + d.X * 0.32f, 0.5f + d.Y * 0.32f, 0.5f + d.X * 0.46f, 0.5f + d.Y * 0.46f);
                }
                break;
            case Icon.Save:
                dl.AddRect(P(0.08f, 0.08f), P(0.92f, 0.92f), col, s * 0.08f, ImDrawFlags.None, t);
                dl.AddRect(P(0.26f, 0.08f), P(0.74f, 0.36f), col, 0, ImDrawFlags.None, t);
                dl.AddRect(P(0.24f, 0.56f), P(0.76f, 0.92f), col, 0, ImDrawFlags.None, t);
                break;
            case Icon.Open:
                dl.AddQuad(P(0.06f, 0.2f), P(0.38f, 0.2f), P(0.46f, 0.32f), P(0.06f, 0.32f), col, t);
                dl.AddQuad(P(0.06f, 0.32f), P(0.94f, 0.32f), P(0.94f, 0.86f), P(0.06f, 0.86f), col, t);
                break;
            case Icon.New:
                dl.AddQuad(P(0.18f, 0.06f), P(0.62f, 0.06f), P(0.82f, 0.94f), P(0.18f, 0.94f), col, t);
                L(0.62f, 0.06f, 0.82f, 0.3f); L(0.82f, 0.3f, 0.82f, 0.94f);
                break;
            case Icon.Undo:
            case Icon.Redo:
            {
                bool undo = icon == Icon.Undo;
                Vector2 Q(float x, float y) => P(undo ? x : 1 - x, y);
                dl.PathArcTo(P(0.5f, 0.56f), s * 0.34f, undo ? -MathF.PI : -MathF.PI * 0.75f, undo ? MathF.PI * 0.25f : 0, 16);
                dl.PathStroke(col, ImDrawFlags.None, t);
                dl.AddLine(Q(0.16f, 0.56f), Q(0.02f, 0.38f), col, t);
                dl.AddLine(Q(0.16f, 0.56f), Q(0.36f, 0.44f), col, t);
                break;
            }
            case Icon.Camera:
                dl.AddRect(P(0.06f, 0.28f), P(0.68f, 0.78f), col, s * 0.06f, ImDrawFlags.None, t);
                dl.AddTriangle(P(0.68f, 0.53f), P(0.94f, 0.3f), P(0.94f, 0.76f), col, t);
                break;
            case Icon.Light:
                dl.AddCircle(P(0.5f, 0.4f), s * 0.28f, col, 16, t);
                L(0.38f, 0.74f, 0.62f, 0.74f); L(0.4f, 0.88f, 0.6f, 0.88f);
                break;
            case Icon.Start:
                dl.AddCircle(P(0.5f, 0.22f), s * 0.14f, col, 12, t);
                L(0.5f, 0.36f, 0.5f, 0.68f); L(0.5f, 0.68f, 0.3f, 0.94f); L(0.5f, 0.68f, 0.7f, 0.94f); L(0.24f, 0.48f, 0.76f, 0.48f);
                break;
            case Icon.Actor:
                dl.AddCircle(P(0.5f, 0.5f), s * 0.36f, col, 16, t);
                dl.AddCircleFilled(P(0.5f, 0.5f), s * 0.12f, col, 10);
                break;
            case Icon.Building:
                dl.AddRect(P(0.14f, 0.3f), P(0.86f, 0.94f), col, 0, ImDrawFlags.None, t);
                L(0.06f, 0.36f, 0.5f, 0.06f); L(0.5f, 0.06f, 0.94f, 0.36f);
                dl.AddRect(P(0.42f, 0.62f), P(0.58f, 0.94f), col, 0, ImDrawFlags.None, t);
                break;
            case Icon.Wall:
                // Drawn from a start point: a thick bar with a square handle at each end.
                L(0.18f, 0.82f, 0.82f, 0.18f);
                dl.AddRectFilled(P(0.04f, 0.68f), P(0.32f, 0.96f), col);
                dl.AddRect(P(0.68f, 0.04f), P(0.96f, 0.32f), col, 0, ImDrawFlags.None, t);
                break;
            case Icon.Room:
                dl.AddRect(P(0.08f, 0.08f), P(0.92f, 0.92f), col, 0, ImDrawFlags.None, t);
                L(0.5f, 0.08f, 0.5f, 0.5f); L(0.5f, 0.5f, 0.92f, 0.5f);
                break;
            case Icon.Door:
                L(0.08f, 0.92f, 0.92f, 0.92f);
                L(0.2f, 0.92f, 0.2f, 0.12f);
                dl.PathArcTo(P(0.2f, 0.92f), s * 0.7f, -MathF.PI * 0.5f, 0f, 14);
                dl.PathStroke(col, ImDrawFlags.None, t * 0.7f);
                break;
            case Icon.Window:
                dl.AddRect(P(0.12f, 0.12f), P(0.88f, 0.88f), col, 0, ImDrawFlags.None, t);
                L(0.5f, 0.12f, 0.5f, 0.88f); L(0.12f, 0.5f, 0.88f, 0.5f);
                break;
            case Icon.Hole:
                dl.AddRect(P(0.1f, 0.1f), P(0.9f, 0.9f), col, 0, ImDrawFlags.None, t);
                L(0.1f, 0.1f, 0.9f, 0.9f); L(0.9f, 0.1f, 0.1f, 0.9f);
                break;
            case Icon.Storeys:
                dl.AddQuad(P(0.5f, 0.06f), P(0.94f, 0.28f), P(0.5f, 0.5f), P(0.06f, 0.28f), col, t);
                L(0.06f, 0.5f, 0.5f, 0.72f); L(0.5f, 0.72f, 0.94f, 0.5f);
                L(0.06f, 0.72f, 0.5f, 0.94f); L(0.5f, 0.94f, 0.94f, 0.72f);
                break;
            case Icon.Exit:
                L(0.56f, 0.08f, 0.12f, 0.08f); L(0.12f, 0.08f, 0.12f, 0.92f); L(0.12f, 0.92f, 0.56f, 0.92f);
                Arrow(0.4f, 0.5f, 0.94f, 0.5f, 0.22f);
                break;
            case Icon.Plan:
                dl.AddRect(P(0.08f, 0.08f), P(0.92f, 0.92f), col, 0, ImDrawFlags.None, t);
                L(0.08f, 0.55f, 0.6f, 0.55f); L(0.6f, 0.08f, 0.6f, 0.92f);
                dl.AddCircleFilled(P(0.32f, 0.32f), s * 0.07f, col, 8);
                break;
            case Icon.Eye:
                dl.AddEllipse(P(0.5f, 0.5f), new Vector2(s * 0.44f, s * 0.26f), col, 0, 20, t);
                dl.AddCircleFilled(P(0.5f, 0.5f), s * 0.12f, col, 10);
                break;
            case Icon.Plus:
                L(0.5f, 0.12f, 0.5f, 0.88f); L(0.12f, 0.5f, 0.88f, 0.5f);
                break;
            case Icon.Pan:   // arrows four ways
                Arrow(0.5f, 0.5f, 0.5f, 0.06f); Arrow(0.5f, 0.5f, 0.5f, 0.94f); Arrow(0.5f, 0.5f, 0.06f, 0.5f); Arrow(0.5f, 0.5f, 0.94f, 0.5f);
                break;
            case Icon.Zoom:   // a magnifying glass
                dl.AddCircle(P(0.42f, 0.42f), s * 0.3f, col, 20, t);
                L(0.63f, 0.63f, 0.92f, 0.92f);
                break;
            case Icon.Trash:
                L(0.12f, 0.22f, 0.88f, 0.22f); L(0.38f, 0.22f, 0.42f, 0.08f); L(0.42f, 0.08f, 0.58f, 0.08f); L(0.58f, 0.08f, 0.62f, 0.22f);
                dl.AddQuad(P(0.22f, 0.22f), P(0.78f, 0.22f), P(0.72f, 0.94f), P(0.28f, 0.94f), col, t);
                break;
        }
    }
}
