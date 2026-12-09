using System.Numerics;
using System.Text;
using ImGuiNET;
using Rat.Building;
using Rat.Core;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Editor;

/// <summary>Every actor in the level, in a filterable list (Unreal's Outliner). Click selects, Ctrl+click adds or
/// removes, Shift+click selects a run, double-click frames it in the viewport.</summary>
public sealed class OutlinerPanel
{
    readonly EditorContext _ctx;
    readonly ViewportPanel _viewport;
    string _filter = "";
    int _anchor = -1;

    public OutlinerPanel(EditorContext ctx, ViewportPanel viewport)
    {
        _ctx = ctx;
        _viewport = viewport;
    }

    public void Draw()
    {
        if (!ImGui.Begin("Outliner"))
        {
            ImGui.End();
            return;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##filter", "Search actors", ref _filter, 128);
        string filter = _filter.Trim();
        var actors = _ctx.World.Actors.Where(a => !a.IsTransient && !a.IsPendingKill &&
            (filter.Length == 0 || a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             (a.Class.DisplayName ?? a.Class.Name).Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();

        if (ImGui.BeginTable("##actors", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new Vector2(0, -ImGui.GetFrameHeightWithSpacing())))
        {
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 0.6f);
            ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthStretch, 0.4f);
            var io = ImGui.GetIO();
            for (int i = 0; i < actors.Count; i++)
            {
                var a = actors[i];
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                bool selected = _ctx.Selection.Contains(a);
                if (ImGui.Selectable($"{a.Name}##{a.Id}", selected, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick))
                {
                    if (io.KeyShift && _anchor >= 0 && _anchor < actors.Count)
                    {
                        int lo = Math.Min(_anchor, i), hi = Math.Max(_anchor, i);
                        _ctx.Selection.SetMany(actors.Skip(lo).Take(hi - lo + 1).ToList());
                    }
                    else
                    {
                        if (io.KeyCtrl) _ctx.Selection.Toggle(a);
                        else _ctx.Selection.Set(a);
                        _anchor = i;
                    }
                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    {
                        _ctx.Selection.Set(a);
                        _viewport.FrameSelection();
                    }
                }
                if (selected && _ctx.Selection.Primary == a && ImGui.IsWindowAppearing()) ImGui.SetScrollHereY();
                ImGui.TableSetColumnIndex(1);
                ImGui.TextColored(EditorTheme.TextDim, a.Class.DisplayName ?? a.Class.Name);
                if (_ctx.Interior.Active && _ctx.Interior.Building == a) InsideRows(_ctx.Interior);
            }
            ImGui.EndTable();
        }
        ImGui.TextColored(EditorTheme.TextDim, $"{actors.Count} actors" + (_ctx.Selection.Count > 0 ? $", {_ctx.Selection.Count} selected" : ""));
        ImGui.End();
    }

    /// <summary>The storeys of the building being edited, each with its rooms (click one to go to it).</summary>
    static void InsideRows(InteriorEditor inside)
    {
        float indent = ImGui.GetFontSize();
        for (int k = inside.StoreyCount - 1; k >= 0; k--)
        {
            var rooms = inside.Building.FoundRooms.Where(r => r.Storey == k).ToList();
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Indent(indent);
            if (ImGui.Selectable($"{InteriorEditor.StoreyName(k)}##storey{k}", k == inside.Storey && inside.Selected.Kind != PartKind.Room)) inside.SetStorey(k);
            ImGui.Unindent(indent);
            ImGui.TableSetColumnIndex(1);
            ImGui.TextColored(EditorTheme.TextDim, rooms.Count == 1 ? "1 room" : $"{rooms.Count} rooms");
            if (k != inside.Storey) continue;
            foreach (var room in rooms)
            {
                var at = InteriorEditor.LabelPoint(room.Area);
                bool selected = inside.Selected.Kind == PartKind.Room && inside.Building.RoomAt(k, inside.Selected.At) == room;
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Indent(indent * 2);
                if (ImGui.Selectable($"{room.Name}##room{k}.{room.Index}", selected)) inside.Selected = new Part(PartKind.Room, At: at);
                ImGui.Unindent(indent * 2);
                ImGui.TableSetColumnIndex(1);
                ImGui.TextColored(EditorTheme.TextDim, $"{MathF.Abs(room.Area.Area):0} m²");
            }
        }
    }
}

/// <summary>
/// Things to add to the level: the engine's build tools first, then every other placeable class, the game's own under
/// its name (RatWar's cheese pile), each in its category. Clicking one drops it where the view is looking.
/// </summary>
public sealed class PlacePanel
{
    readonly EditorContext _ctx;
    readonly ViewportPanel _viewport;
    string _filter = "";
    int _tab;   // 0: Build, 1: Place actors
    bool _dragged;   // the press under way turned into a drag (so its release isn't a click)
    readonly Dictionary<string, Vector2> _tileCentres = new();

    /// <summary>Where a Build tile was last drawn, in window pixels (scripted UI checks).</summary>
    public Vector2? TileCentre(string label) => _tileCentres.TryGetValue(label, out var c) ? c : null;

    public PlacePanel(EditorContext ctx, ViewportPanel viewport)
    {
        _ctx = ctx;
        _viewport = viewport;
    }

    /// <summary>The Build palette (the design mockup's): sections of tiles, each an engine builder or a tool that
    /// works on the building it's dropped on.</summary>
    static readonly (string Section, (string Label, Icon Icon, string Class, PlaceKind Kind, string Tip)[] Tiles)[] Palette =
    [
        ("Structure", [
            ("Wall", Icon.Wall, "WallActor", PlaceKind.Actor, "A wall along a path, with openings"),
            ("Opening", Icon.Opening, null, PlaceKind.Opening, "Drop on a building to put doors and windows in its walls"),
            ("Room", Icon.Room, null, PlaceKind.Room, "Drop on a building to draw rooms inside it; anywhere else adds a one-room building"),
            ("Building", Icon.Building, "BuildingActor", PlaceKind.Actor, "Outside walls round a footprint, storeys, rooms and a roof"),
            ("Roof", Icon.Roof, "RoofActor", PlaceKind.Actor, "A roof on its own: flat, gable, hip, shed"),
            ("Arch & tunnel", Icon.Arch, "TunnelActor", PlaceKind.Actor, "An arch or tunnel along a path"),
        ]),
        ("Ground", [
            ("Floor slab", Icon.Slab, "FloorSlabActor", PlaceKind.Actor, "A flat slab from an outline, with holes"),
            ("Terrain", Icon.Terrain, "TerrainActor", PlaceKind.Actor, "Ground you can raise and lower"),
            ("Water", Icon.Water, "WaterActor", PlaceKind.Actor, "A water surface"),
        ]),
        ("Access & edges", [
            ("Stairs", Icon.Stairs, "StairsActor", PlaceKind.Actor, "A flight of stairs, with landings"),
            ("Ladder", Icon.Ladder, "LadderActor", PlaceKind.Actor, "A ladder"),
            ("Railing", Icon.Railing, "RailingActor", PlaceKind.Actor, "A railing or fence along a path"),
            ("Along path", Icon.AlongPath, "AlongPathActor", PlaceKind.Actor, "Copies of a model spaced along a path"),
        ]),
        ("Utility", [
            ("Brush", Icon.Brush, "BrushActor", PlaceKind.Actor, "A box, wedge or cylinder for blocking out"),
            ("Light", Icon.Bulb, "PointLight", PlaceKind.Actor, "A point light"),
            ("Player start", Icon.Person, "PlayerStart", PlaceKind.Actor, "Where players appear"),
        ]),
    ];

    public void Draw()
    {
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _dragged = false;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !Placing.InFlight)
            Placing.Dragging = null;
        if (!ImGui.Begin("Place"))
        {
            ImGui.End();
            return;
        }
        if (_ctx.Interior.Active)
        {
            InsideTools(_ctx.Interior);
            ImGui.End();
            return;
        }
        Tabs();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##filter", _tab == 0 ? "Search tools" : "Search classes", ref _filter, 128);
        string filter = _filter.Trim();
        if (_tab == 0) BuildTiles(filter);
        else ActorList(filter);
        ImGui.End();
    }

    void Tabs()
    {
        float w = ImGui.GetContentRegionAvail().X;
        float h = MathF.Round(ImGui.GetFontSize() * 1.9f);
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        string[] names = ["Build", "Place actors"];
        // An inset track with the chosen tab raised out of it.
        dl.AddRectFilled(p, p + new Vector2(w, h), ImGui.GetColorU32(EditorTheme.Well), ImGui.GetStyle().FrameRounding);
        float tw = (w - 4) / names.Length;
        for (int i = 0; i < names.Length; i++)
        {
            var a = p + new Vector2(2 + i * tw, 2);
            var b = a + new Vector2(tw, h - 4);
            ImGui.SetCursorScreenPos(a);
            if (ImGui.InvisibleButton($"tab{i}", b - a)) _tab = i;
            bool hovered = ImGui.IsItemHovered();
            if (_tab == i) Widgets.Raised(dl, a, b, false, hovered, false);
            // The small font if the name won't fit in a narrow panel.
            var font = ImGui.CalcTextSize(names[i]).X < tw - 8 ? ImGui.GetIO().Fonts.Fonts[0] : ImGui.GetIO().Fonts.Fonts[2];
            var size = font.CalcTextSizeA(font.FontSize, float.MaxValue, 0, names[i]);
            var col = _tab == i ? EditorTheme.Text : hovered ? EditorTheme.Text : EditorTheme.TextDim;
            dl.AddText(font, font.FontSize, (a + b - size) * 0.5f, ImGui.GetColorU32(col), names[i]);
        }
        ImGui.SetCursorScreenPos(p + new Vector2(0, h + ImGui.GetStyle().ItemSpacing.Y));
    }

    void BuildTiles(string filter)
    {
        var io = ImGui.GetIO();
        float gap = MathF.Round(6 * ImGui.GetFontSize() / 15f);
        float w = ImGui.GetContentRegionAvail().X;
        // As many columns as fit tiles a little wider than the longest names (three in the usual layout).
        int cols = Math.Clamp((int)((w + gap) / (ImGui.GetFontSize() * 4.6f + gap)), 2, 4);
        float tw = MathF.Floor((w - gap * (cols - 1)) / cols);
        float th = MathF.Round(ImGui.GetFontSize() * 4.1f);
        var small = io.Fonts.Fonts.Size > 2 ? io.Fonts.Fonts[2] : io.Fonts.Fonts[0];
        foreach (var (section, tiles) in Palette)
        {
            var shown = tiles.Where(t => filter.Length == 0 || t.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(t => new PlaceItem(t.Label, t.Icon, t.Class == null ? null : RatClasses.All.FirstOrDefault(c => c.Name == t.Class), t.Kind, t.Tip))
                .Where(t => t.Kind != PlaceKind.Actor || t.Class != null)
                .ToList();
            if (shown.Count == 0) continue;
            Widgets.Section(section);
            var origin = ImGui.GetCursorScreenPos();
            for (int i = 0; i < shown.Count; i++)
            {
                var item = shown[i];
                var a = origin + new Vector2(i % cols * (tw + gap), i / cols * (th + gap));
                ImGui.SetCursorScreenPos(a);
                ImGui.PushID(item.Label);
                _tileCentres[item.Label] = a + new Vector2(tw, th) * 0.5f;
                bool clicked = ImGui.InvisibleButton("tile", new Vector2(tw, th));
                bool hovered = ImGui.IsItemHovered(), held = ImGui.IsItemActive();
                DragSource(item);
                bool active = Placing.Dragging == item || (Placing.Dragging?.Label == item.Label && Placing.InFlight);
                var dl = ImGui.GetWindowDrawList();
                Tile(dl, a, a + new Vector2(tw, th), active, hovered, held && !_dragged);
                var col = ImGui.GetColorU32(active ? EditorTheme.Amber : hovered ? Vector4.One : EditorTheme.TextIcon);
                float isz = MathF.Round(ImGui.GetFontSize() * 1.45f);
                float textH = small.FontSize;
                float top = a.Y + (th - isz - textH - gap * 0.8f) * 0.5f;
                Widgets.DrawIcon(dl, item.Icon, new Vector2(a.X + (tw - isz) * 0.5f, top), isz, col);
                // The name under it, small (cut short if it won't fit).
                var font = small;
                string label = Fit(font, item.Label, tw - 6);
                var ls = font.CalcTextSizeA(font.FontSize, float.MaxValue, 0, label);
                dl.AddText(font, font.FontSize, new Vector2(a.X + (tw - ls.X) * 0.5f, top + isz + gap * 0.8f + (textH - ls.Y) * 0.5f),
                    ImGui.GetColorU32(active ? EditorTheme.AmberText : EditorTheme.Text), label);
                if (hovered && Placing.Dragging == null) ImGui.SetTooltip($"{item.Tip}\nDrag into the view to place it (or click: where the view looks)");
                if (clicked && !_dragged) Click(item);
                ImGui.PopID();
            }
            int rows = (shown.Count + cols - 1) / cols;
            ImGui.SetCursorScreenPos(origin + new Vector2(0, rows * (th + gap) - gap));
            ImGui.Dummy(new Vector2(w, 1));
        }
    }

    /// <summary>A Build tile: raised (lit top, dark edge) like the mockup's, amber when it's the one being dragged.</summary>
    static void Tile(ImDrawListPtr dl, Vector2 a, Vector2 b, bool active, bool hovered, bool held)
    {
        float r = MathF.Round(ImGui.GetFontSize() * 0.5f);
        if (active)
        {
            dl.AddRectFilled(a - new Vector2(1), b + new Vector2(1), ImGui.GetColorU32(EditorTheme.Amber with { W = 0.12f }), r + 1);
            uint t = ImGui.GetColorU32(EditorTheme.Amber with { W = 0.28f }), bt = ImGui.GetColorU32(EditorTheme.Amber with { W = 0.07f });
            dl.AddRectFilled(a, b, ImGui.GetColorU32(EditorTheme.Well), r);
            dl.AddRectFilledMultiColor(a + new Vector2(1), b - new Vector2(1), t, t, bt, bt);
            dl.AddRect(a, b, ImGui.GetColorU32(EditorTheme.Amber), r);
            return;
        }
        if (held)
        {
            dl.AddRectFilled(a, b, ImGui.GetColorU32(EditorTheme.Well), r);
            dl.AddRect(a, b, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)), r);
            return;
        }
        Widgets.Shadow(dl, a, b);
        var top = new Vector4(0.149f, 0.169f, 0.2f, 1) + (hovered ? new Vector4(0.035f, 0.035f, 0.04f, 0) : Vector4.Zero);
        var bottom = new Vector4(0.11f, 0.125f, 0.149f, 1) + (hovered ? new Vector4(0.03f, 0.03f, 0.035f, 0) : Vector4.Zero);
        uint ct = ImGui.GetColorU32(top), cb = ImGui.GetColorU32(bottom);
        dl.AddRectFilled(a, b, cb, r);
        dl.AddRectFilledMultiColor(a + new Vector2(1, r * 0.5f), new Vector2(b.X - 1, b.Y - r * 0.5f), ct, ct, cb, cb);
        dl.AddRectFilled(a + new Vector2(1, 1), new Vector2(b.X - 1, a.Y + r), ct, r, ImDrawFlags.RoundCornersTop);
        dl.AddLine(new Vector2(a.X + r, a.Y + 1), new Vector2(b.X - r, a.Y + 1), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.07f)));
        dl.AddRect(a, b, ImGui.GetColorU32(hovered ? new Vector4(0.27f, 0.3f, 0.35f, 1) : new Vector4(0.169f, 0.188f, 0.22f, 1)), r);
    }

    static string Fit(ImFontPtr font, string text, float width)
    {
        if (font.CalcTextSizeA(font.FontSize, float.MaxValue, 0, text).X <= width) return text;
        for (int n = text.Length - 1; n > 1; n--)
        {
            string s = text[..n].TrimEnd() + "...";
            if (font.CalcTextSizeA(font.FontSize, float.MaxValue, 0, s).X <= width) return s;
        }
        return text;
    }

    /// <summary>Makes the last item a drag source for <paramref name="item"/> (the viewport is the drop target).</summary>
    void DragSource(PlaceItem item)
    {
        if (!ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceNoPreviewTooltip)) return;
        _dragged = true;
        Placing.Dragging = item;
        ImGui.SetDragDropPayload(Placing.Payload, IntPtr.Zero, 0);
        ImGui.EndDragDropSource();
    }

    /// <summary>A tile clicked rather than dragged: it goes where the view looks (Room and Opening work on the
    /// selected building, if there is one).</summary>
    void Click(PlaceItem item)
    {
        if (item.Kind != PlaceKind.Actor && _ctx.Selection.Primary is BuildingActor b)
        {
            Placing.Drop(_ctx, item, b.ActorLocation, b, 0);
            return;
        }
        Placing.Drop(_ctx, item, InFront(), null, 0);
    }

    void ActorList(string filter)
    {
        var classes = RatClasses.All.Where(c => c.Placeable && !c.IsAbstract && c.IsChildOf(Actor.StaticClass) &&
            (filter.Length == 0 || (c.DisplayName ?? c.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)));
        // Build tools first, the rest alphabetically by category.
        foreach (var group in classes.GroupBy(c => c.Category ?? "Other").OrderBy(g => g.Key == "Build" ? "" : g.Key))
        {
            Widgets.Section(group.Key);
            foreach (var cls in group.OrderBy(c => c.DisplayName ?? c.Name))
            {
                string name = cls.DisplayName ?? cls.Name;
                ImGui.PushID(cls.Name);
                bool clicked = ImGui.Selectable(name, Placing.Dragging?.Class == cls && Placing.InFlight);
                DragSource(new PlaceItem(name, Icon.Actor, cls, PlaceKind.Actor, null));
                if (ImGui.IsItemHovered() && Placing.Dragging == null) ImGui.SetTooltip($"Drag into the view to add a {name} (or click: where the view looks)");
                if (clicked && !_dragged) PlaceInFront(cls);
                ImGui.PopID();
            }
        }
    }

    static readonly (InteriorTool Tool, Icon Icon, string Name, string Key, string Tip)[] Tools =
    [
        (InteriorTool.Select, Icon.Select, "Select", "Q", "Pick and drag walls, their ends, doors and holes; click a room for its name and materials"),
        (InteriorTool.Wall, Icon.Wall, "Interior wall", "W", "Click corner after corner; ends snap to the outside walls and other walls"),
        (InteriorTool.Room, Icon.Room, "Room", "R", "Drag a rectangle: walls go round it where there aren't any yet"),
        (InteriorTool.Door, Icon.Door, "Door", "D", "Click a wall (inside or outside) to put a door in it, or drag along it to draw one that wide"),
        (InteriorTool.Window, Icon.Window, "Window", "5", "Click a wall to put a window in it, or drag along it to draw one that wide"),
        (InteriorTool.Hole, Icon.Hole, "Floor hole", "6", "Drag a rectangle to cut this floor (stairwells, shafts)"),
        (InteriorTool.Ramp, Icon.Ramp, "Ramp", "7", "Drag from a low floor to a higher one: a slope (or steps) between rooms at different heights"),
        (InteriorTool.Cut, Icon.Cut, "Loop cut", "C", "Click across a room to divide its floor into zones (same room, own heights); + / - for several cuts"),
        (InteriorTool.Inset, Icon.Inset, "Inset", "I", "Drag inwards from a zone: a zone inside it (a platform, a pit, a soffit)"),
        (InteriorTool.Zone, Icon.Zone, "Zone", "Z", "Drag a rectangle inside a room: a zone of its own (a platform in a corner)"),
    ];

    /// <summary>The tools for inside a building (approved design: they replace the actor list while inside).</summary>
    void InsideTools(InteriorEditor inside)
    {
        ImGui.PushFont(ImGui.GetIO().Fonts.Fonts[1]);
        ImGui.TextUnformatted($"Inside {inside.Building.Name}");
        ImGui.PopFont();
        ImGui.TextColored(EditorTheme.TextDim, InteriorEditor.StoreyName(inside.Storey));
        Widgets.Section("Draw");
        float h = MathF.Round(ImGui.GetFontSize() * 1.9f);
        foreach (var (tool, icon, name, key, tip) in Tools)
        {
            ImGui.PushID(name);
            bool active = inside.Tool == tool;
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            if (ImGui.InvisibleButton("t", new Vector2(w, h))) inside.Tool = tool;
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (active || hovered) Widgets.Raised(dl, p, p + new Vector2(w, h), active, hovered, ImGui.IsItemActive());
            var col = ImGui.GetColorU32(active ? EditorTheme.Amber : EditorTheme.Text);
            float isz = h * 0.5f;
            Widgets.DrawIcon(dl, icon, p + new Vector2(h * 0.3f, (h - isz) / 2), isz, col);
            dl.AddText(p + new Vector2(h * 0.3f + isz + ImGui.GetFontSize() * 0.6f, (h - ImGui.GetFontSize()) / 2), col, name);
            var ks = ImGui.CalcTextSize(key);
            if (h * 0.3f + isz + ImGui.GetFontSize() * 0.6f + ImGui.CalcTextSize(name).X + ks.X + h * 0.6f < w)
                dl.AddText(p + new Vector2(w - ks.X - h * 0.3f, (h - ImGui.GetFontSize()) / 2), ImGui.GetColorU32(EditorTheme.TextDim), key);
            if (hovered) ImGui.SetTooltip(tip);
            ImGui.PopID();
        }
        Widgets.Section("New walls");
        if (Widgets.TextButton("Solid", Icon.Wall, !inside.OpenWalls, "Walls are built (O switches)")) inside.OpenWalls = false;
        ImGui.SameLine();
        if (Widgets.TextButton("Open", Icon.Opening, inside.OpenWalls, "Only a line between rooms: one space, but each side keeps its own floor and ceiling heights (O switches)")) inside.OpenWalls = true;
        float t = inside.WallThickness;
        string reset = "Match building";
        float resetW = ImGui.CalcTextSize(reset).X + ImGui.GetFontSize() * 1.3f + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(inside.WallThicknessSet ? -resetW : -1);
        if (ImGui.DragFloat("##thick", ref t, 0.005f, 0.05f, 1f, inside.WallThicknessSet ? "%.2f m thick" : "%.2f m thick (the building's)"))
            inside.WallThickness = Math.Clamp(t, 0.05f, 1f);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Thickness of new walls. Until you change it, it's the building's wall thickness.");
        if (inside.WallThicknessSet)
        {
            ImGui.SameLine();
            if (Widgets.TextButton(reset, Icon.None, false, "New walls as thick as the building's walls again")) inside.MatchBuildingThickness();
        }
        if (inside.Tool == InteriorTool.Door)
        {
            Widgets.Section("New doors");
            float dw = inside.DoorWidth;
            string usual = "Usual";
            float usualW = ImGui.CalcTextSize(usual).X + ImGui.GetFontSize() * 1.3f + ImGui.GetStyle().ItemSpacing.X;
            ImGui.SetNextItemWidth(inside.DoorWidthSet ? -usualW : -1);
            if (ImGui.DragFloat("##doorwidth", ref dw, 0.01f, 0.3f, 6f, inside.DoorWidthSet ? "%.2f m wide" : "usual widths (0.9 in, 1.1 out)"))
                inside.DoorWidth = dw;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Width of every door you add from now on. Until you set one, inside doors are 0.9 m and outside doors 1.1 m.");
            if (inside.DoorWidthSet)
            {
                ImGui.SameLine();
                if (Widgets.TextButton(usual, Icon.None, false, "New doors at the usual widths again: 0.9 m inside, 1.1 m in the outside wall")) inside.DefaultDoorWidth();
            }
        }
        Widgets.Section("Storey");
        for (int k = inside.StoreyCount - 1; k >= 0; k--)
        {
            int rooms = inside.Building.FoundRooms.Count(r => r.Storey == k);
            if (ImGui.Selectable($"{InteriorEditor.StoreyName(k)}##{k}", k == inside.Storey)) inside.SetStorey(k);
            ImGui.SameLine();
            ImGui.TextColored(EditorTheme.TextDim, rooms == 0 ? "empty" : rooms == 1 ? "1 room" : $"{rooms} rooms");
        }
        if (Widgets.TextButton("Add storey", Icon.Storeys, false, "A new empty storey on top: draw rooms on it (each stands on the storey below)")) inside.AddStorey(copy: false);
        ImGui.SameLine();
        if (Widgets.TextButton("Copy up", Icon.None, false, "A new storey on top with the same outline, inside walls, doors and windows as the top one")) inside.AddStorey(copy: true);
        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(EditorTheme.TextDim, $"Walls you draw here belong to {inside.Building.Name} and this storey. Every closed area becomes a room by itself.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        if (Widgets.TextButton("Leave building", Icon.Exit, false, "Back to the whole level (Esc)")) inside.Leave();
    }

    /// <summary>What the view centre looks at: the first surface, else the ground plane, else a little way ahead.</summary>
    Vector3 InFront()
    {
        var cam = _viewport.Camera;
        var at = cam.Position + cam.Forward * 8f;
        if (PhysicsScene.Of(_ctx.World) is { } physics && physics.LineTrace(cam.Position, cam.Position + cam.Forward * 200f, out var hit, uint.MaxValue))
            at = hit.Position;
        else if (cam.Forward.Y < -0.05f)
            at = cam.Position + cam.Forward * (-cam.Position.Y / cam.Forward.Y);   // the ground plane
        return at;
    }

    /// <summary>Spawns <paramref name="cls"/> on whatever the view centre looks at (on the grid), selects it.</summary>
    public void PlaceInFront(RatClass cls) => Placing.Spawn(_ctx, cls, InFront(), centre: true, $"Add {cls.DisplayName ?? cls.Name}");
}

/// <summary>The game's and the engine's asset folders, browsable (the full content browser with thumbnails,
/// drag-and-drop and reference-fixing moves comes later).</summary>
public sealed class ContentPanel
{
    string _folder;
    string _filter = "";

    public void Draw()
    {
        if (!ImGui.Begin("Content"))
        {
            ImGui.End();
            return;
        }
        var roots = new[] { ("Game", Vfs.GameRoot), ("Engine", Vfs.EngineRoot) }.Where(r => r.Item2 != null && Directory.Exists(r.Item2)).ToArray();
        _folder ??= roots.FirstOrDefault().Item2;
        if (ImGui.BeginTable("##content", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Folders", ImGuiTableColumnFlags.WidthStretch, 0.28f);
            ImGui.TableSetupColumn("Files", ImGuiTableColumnFlags.WidthStretch, 0.72f);
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.BeginChild("##tree");
            foreach (var (name, path) in roots) FolderNode(name, path, true);
            ImGui.EndChild();
            ImGui.TableSetColumnIndex(1);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", "Search this folder", ref _filter, 128);
            string filter = _filter.Trim();
            ImGui.BeginChild("##files");
            if (_folder != null && Directory.Exists(_folder))
                foreach (var file in Directory.EnumerateFiles(_folder).Order())
                {
                    var name = Path.GetFileName(file);
                    if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                    ImGui.Selectable(name);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(VirtualPath(file));
                }
            ImGui.EndChild();
            ImGui.EndTable();
        }
        ImGui.End();
    }

    void FolderNode(string name, string path, bool root)
    {
        var subs = Directory.EnumerateDirectories(path).Where(d => Path.GetFileName(d) != "bin").Order().ToList();
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanFullWidth | (subs.Count == 0 ? ImGuiTreeNodeFlags.Leaf : 0) |
            (root ? ImGuiTreeNodeFlags.DefaultOpen : 0) | (path == _folder ? ImGuiTreeNodeFlags.Selected : 0);
        bool open = ImGui.TreeNodeEx($"{name}##{path}", flags);
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) _folder = path;
        if (!open) return;
        foreach (var d in subs) FolderNode(Path.GetFileName(d), d, false);
        ImGui.TreePop();
    }

    /// <summary>A file's path as levels and code name it (relative to its content root, forward slashes).</summary>
    public static string VirtualPath(string file)
    {
        foreach (var root in new[] { Vfs.GameRoot, Vfs.EngineRoot })
            if (root != null && file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(root, file).Replace('\\', '/');
        return file;
    }
}
