using System.Collections;
using System.Numerics;
using System.Text;
using ImGuiNET;
using Rat.Building;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Editor;

/// <summary>
/// The selected actor's settings (Unreal's Details panel): its name, transform, and every visible property grouped by
/// category, each edited with a control for its type: numbers drag, vectors drag per axis, enums pick from a list,
/// colours open a picker, lists and structs fold open. Each edit is one undo step (a whole drag counts as one) and
/// rebuilds the actor.
/// </summary>
public sealed class DetailsPanel
{
    readonly EditorContext _ctx;
    bool _transaction;
    readonly byte[] _text = new byte[1024];

    // The shown actor's state before any edit (lists and structs are changed in place before the edit is known).
    Actor _snapshotOf;
    string _snapshot;

    public DetailsPanel(EditorContext ctx)
    {
        _ctx = ctx;
        ctx.Undo.Changed += () => _snapshotOf = null;
    }

    public void Draw()
    {
        if (!ImGui.Begin("Details"))
        {
            ImGui.End();
            return;
        }
        var actor = _ctx.Selection.Primary;
        if (actor == null)
        {
            ImGui.TextColored(EditorTheme.TextDim, "Select something in the viewport or the Outliner to see its settings.");
            ImGui.End();
            CloseIfIdle();
            return;
        }
        if (!_transaction && _snapshotOf != actor)
        {
            _snapshot = LevelSerializer.ActorToJson(actor);
            _snapshotOf = actor;
        }
        if (_ctx.Selection.Count > 1)
            ImGui.TextColored(EditorTheme.TextDim, $"{_ctx.Selection.Count} selected; showing {actor.Name}.");

        Header(actor);
        if (actor is BuildingActor building && BuildingRows(building))
        {
            ImGui.End();
            CloseIfIdle();
            return;
        }
        if (Category("Transform")) TransformRows(actor);
        // The actor's own settings first, the base classes' (Actor's tags and life span) last and folded.
        int own = Depth(actor.Class);
        foreach (var group in actor.Class.Properties.Where(p => p.IsVisible).GroupBy(p => p.Category ?? "Settings")
                     .OrderByDescending(g => g.Max(p => Depth(p.Owner))))
        {
            bool basic = group.Max(p => Depth(p.Owner)) <= Depth(Actor.StaticClass);
            if (!Category(group.Key, open: !basic || own <= Depth(Actor.StaticClass))) continue;
            if (!BeginRows(group.Key)) continue;
            foreach (var p in group) PropertyRow(actor, p);
            ImGui.EndTable();
        }
        ImGui.End();
        CloseIfIdle();
    }

    void Header(Actor actor)
    {
        var name = actor.Name ?? "";
        int n = Encoding.UTF8.GetBytes(name, _text);
        _text[n] = 0;
        ImGui.PushFont(ImGui.GetIO().Fonts.Fonts[1]);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##name", _text, (uint)_text.Length, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
        {
            string renamed = Encoding.UTF8.GetString(_text, 0, Array.IndexOf(_text, (byte)0)).Trim();
            if (renamed.Length > 0 && renamed != actor.Name)
                _ctx.Undo.Record($"Rename {actor.Name}", [actor], () => actor.Name = renamed);
        }
        ImGui.PopFont();
        ImGui.TextColored(EditorTheme.TextDim, actor.Class.DisplayName ?? actor.Class.Name);
        ImGui.Spacing();
    }

    static int Depth(RatClass c) => c?.Parent == null ? 0 : 1 + Depth(c.Parent);

    // ---------------------------------------------------------------- inside a building

    /// <summary>A building's way in, or while inside it, the selected room, wall, door or hole in place of the
    /// building's own settings (true: shown instead of them).</summary>
    bool BuildingRows(BuildingActor b)
    {
        var inside = _ctx.Interior;
        if (!inside.Active || inside.Building != b)
        {
            if (Widgets.TextButton("Edit inside", Icon.Building, false, "Draw walls and rooms storey by storey (or double-click the building)")) inside.Enter(b);
            ImGui.Spacing();
            return false;
        }
        ImGui.TextColored(EditorTheme.Amber, $"Inside, {InteriorEditor.StoreyName(inside.Storey).ToLowerInvariant()}");
        ImGui.SameLine();
        float w = ImGui.CalcTextSize("Leave").X + ImGui.GetFontSize() * 1.3f;
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - w));
        if (Widgets.TextButton("Leave", Icon.None, false, "Back to the whole level (Esc)")) inside.Leave();
        ImGui.Spacing();
        var part = inside.Selected;
        if (inside.Selection.Count > 1)
        {
            int zones = inside.Selection.Count(p => p.Kind == PartKind.Room);
            ImGui.PushFont(ImGui.GetIO().Fonts.Fonts[1]);
            ImGui.TextUnformatted($"{inside.Selection.Count} parts picked");
            ImGui.PopFont();
            var kinds = inside.Selection.GroupBy(p => p.Kind).Select(g => $"{g.Count()} {KindName(g.Key, g.Count())}");
            ImGui.TextColored(EditorTheme.TextDim, string.Join("  ·  ", kinds));
            ImGui.TextWrapped("Drag a picked part or square handle to move them all. Height handles move every picked zone together. Shift+click adds or takes one away.");
            int gone = inside.Selection.Count(p => p.Kind is not (PartKind.Room or PartKind.WallEnd or PartKind.BorderPoint or PartKind.Corner));
            if (gone > 0) DeleteButton(inside, $"Delete {gone} parts", "Zones go when their borders do; picked corners and wall ends stay");
            if (zones == 0) return true;
            ImGui.Spacing();
            ImGui.TextColored(EditorTheme.TextDim, "The last one picked:");
        }
        switch (part.Kind)
        {
            case PartKind.Room:
                RoomRows(b, inside, part);
                return true;
            case PartKind.Border:
            {
                var z = b.Borders[part.Index];
                ItemRows(b, "Borders", part.Index, "Zone border", z.Closed ? "Zone border (a loop: the zone inside it)" : "Zone border (a cut across)", ["Storey"]);
                ImGui.TextColored(EditorTheme.TextDim, "It divides the floor, not the room: each side keeps its own heights.");
                DeleteButton(inside, "Delete zone border", "The zones either side merge");
                return true;
            }
            case PartKind.Wall:
                ItemRows(b, "Interior", part.Index, "Wall", $"Wall, {Vector2.Distance(b.Interior[part.Index].Start, b.Interior[part.Index].End):0.##} m long", ["Storey"]);
                DeleteButton(inside, "Delete wall", "Rooms either side merge into one");
                return true;
            case PartKind.Opening:
            {
                var o = b.Interior[part.Index].Openings[part.Sub];
                OpeningRows(b, o, InteriorEditor.IsDoor(o) ? "Door in an inside wall" : "Window in an inside wall", "bottom above the floor");
                DeleteButton(inside, InteriorEditor.IsDoor(o) ? "Delete door" : "Delete window", null);
                return true;
            }
            case PartKind.OutsideOpening:
            {
                if (InteriorEditor.OpeningsOf(b, part.Sub) is not { } os || part.Index >= os.Count) return false;
                var o = os[part.Index];
                OpeningRows(b, o, InteriorEditor.IsDoor(o, inside.FloorHeight) ? "Door in the outside wall" : "Window in the outside wall", "bottom above the ground");
                DeleteButton(inside, InteriorEditor.IsDoor(o, inside.FloorHeight) ? "Delete door" : "Delete window", null);
                return true;
            }
            case PartKind.Corner when part.Sub >= 0:
                ImGui.TextUnformatted($"Corner {part.Index + 1} of a part of the building");
                ImGui.TextColored(EditorTheme.TextDim, "Drag it to move it; drag the round handle on an edge to bend it.");
                DeleteButton(inside, "Delete corner", null);
                return true;
            case PartKind.Corner:
                ItemRows(b, "Footprint", part.Index, "Corner", $"Corner {part.Index + 1} of the outside walls", []);
                ImGui.TextColored(EditorTheme.TextDim, "Bend: how far the wall to the next corner bows out (metres).");
                DeleteButton(inside, "Delete corner", null);
                return true;
            case PartKind.WallEnd:
                ImGui.TextUnformatted($"The {(part.Sub == 0 ? "start" : "end")} of an inside wall");
                ImGui.TextColored(EditorTheme.TextDim, "Drag it to move this end only. Shift+click other ends, corners or border points (or drag a box over them) to move them together.");
                return true;
            case PartKind.BorderPoint:
                ImGui.TextUnformatted($"Point {part.Sub + 1} of a zone border");
                ImGui.TextColored(EditorTheme.TextDim, "Drag it to reshape the border. Box or Shift+click more points to move them together.");
                return true;
            case PartKind.Hole:
                ItemRows(b, "FloorHoles", part.Index, "Floor hole", "Floor hole (cuts this floor and the ceiling under it)", ["Storey"]);
                DeleteButton(inside, "Delete floor hole", null);
                return true;
            case PartKind.Ramp:
            {
                var r = b.Ramps[part.Index];
                float rise = r.EndHeight - r.StartHeight, length = Vector2.Distance(r.Start, r.End);
                string slope = MathF.Abs(rise) < 0.01f ? "level" : $"{MathF.Abs(rise):0.##} m {(rise > 0 ? "up" : "down")} over {length:0.#} m ({MathF.Atan2(MathF.Abs(rise), MathF.Max(0.01f, length)) * 180f / MathF.PI:0}°)";
                ItemRows(b, "Ramps", part.Index, "Ramp", r.Steps ? $"Steps, {slope}" : $"Ramp, {slope}", ["Storey"]);
                ImGui.TextColored(EditorTheme.TextDim, "Heights are from the storey's floor; a room's floor height is in its own settings.");
                DeleteButton(inside, "Delete ramp", null);
                return true;
            }
        }
        ImGui.TextColored(EditorTheme.TextDim, "Click a room, wall, ramp, door or hole in the viewport to see its settings here. The building's own settings follow.");
        ImGui.Spacing();
        return false;
    }

    static string KindName(PartKind kind, int n)
    {
        string one = kind switch
        {
            PartKind.Room => "zone", PartKind.Wall => "wall", PartKind.Border => "border", PartKind.Opening or PartKind.OutsideOpening => "opening",
            PartKind.Hole => "hole", PartKind.Ramp => "ramp", PartKind.Corner => "corner",
            PartKind.WallEnd => "wall end", PartKind.BorderPoint => "border point", _ => "part",
        };
        return n == 1 ? one : one + "s";
    }

    void DeleteButton(InteriorEditor inside, string label, string tooltip)
    {
        ImGui.Spacing();
        if (Widgets.TextButton(label, Icon.Trash, false, tooltip)) inside.DeleteSelected();
    }

    /// <summary>One item of a list property of the building (an inside wall, a floor hole), field by field.</summary>
    void ItemRows(BuildingActor b, string property, int index, string what, string title, string[] hide)
    {
        var p = b.Class.FindProperty(property);
        if (p?.Codec is not IElementCodec { Element: IStructCodec sc } || p.GetBoxed(b) is not IList list || index >= list.Count) return;
        if (!Category(title)) return;
        if (!BeginRows(property)) return;
        object item = list[index];
        if (StructRows(b, sc, ref item, what, hide))
        {
            list[index] = item;
            b.PostEditChange(p);
        }
        ImGui.EndTable();
    }

    bool StructRows(Actor actor, IStructCodec sc, ref object item, string what, string[] hide)
    {
        bool changed = false;
        for (int i = 0; i < sc.Fields.Count; i++)
        {
            var f = sc.Fields[i];
            if (!f.IsVisible || hide.Contains(f.Name)) continue;
            ImGui.PushID(i);
            object fv = sc.GetField(item, i);
            if (Edit(Label(f), f.Tooltip, f.Codec, f, ref fv))
            {
                BeginEdit(actor, what);
                item = sc.WithField(item, i, fv);
                changed = true;
            }
            ImGui.PopID();
        }
        return changed;
    }

    void OpeningRows(BuildingActor b, WallOpening o, string title, string bottomNote)
    {
        var p = b.Class.FindProperty("Openings");
        if (p?.Codec is not IElementCodec { Element: IStructCodec sc }) return;
        if (!Category(title)) return;
        if (!BeginRows("opening")) return;
        object item = o;
        if (StructRows(b, sc, ref item, "Opening", []))
            b.PostEditChange(p);
        ImGui.EndTable();
        ImGui.TextColored(EditorTheme.TextDim, $"Position: metres along the wall to its middle; {bottomNote}.");
    }

    // A room's settings before it has any saved (shown, and added on the first edit).
    RoomInfo _pendingRoom;
    Vector2 _pendingAt;

    void RoomRows(BuildingActor b, InteriorEditor inside, Part part)
    {
        var room = b.RoomAt(inside.Storey, part.At);
        if (room == null) return;
        var p = b.Class.FindProperty("Rooms");
        if (p?.Codec is not IElementCodec { Element: IStructCodec sc }) return;
        ImGui.PushFont(ImGui.GetIO().Fonts.Fonts[1]);
        ImGui.TextUnformatted(room.Name);
        ImGui.PopFont();
        ImGui.TextColored(EditorTheme.TextDim, $"Room in {b.Name}, {InteriorEditor.StoreyName(room.Storey).ToLowerInvariant()}  ·  {MathF.Abs(room.Area.Area):0.#} m²");
        ImGui.Spacing();
        var info = room.Info;
        if (info == null)
        {
            if (_pendingRoom == null || _pendingAt != part.At)
            {
                _pendingRoom = new RoomInfo { Storey = room.Storey, Seed = InteriorEditor.LabelPoint(room.Area) };
                _pendingAt = part.At;
            }
            info = _pendingRoom;
        }
        if (Category("Room") && BeginRows("room"))
        {
            object item = info;
            // The roof switch only means something on the top storey of the room's part of the building.
            string[] hide = room.Block != null && room.Storey == room.Block.To - 1 ? ["Storey", "Seed"] : ["Storey", "Seed", "Roof"];
            if (StructRows(b, sc, ref item, "Room", hide))
            {
                if (room.Info == null)
                {
                    b.Rooms.Add((RoomInfo)item);
                    _pendingRoom = null;
                }
                b.PostEditChange(p);
            }
            ImGui.EndTable();
        }
        ZoneRows(b, inside, part);
        int walls = inside.StoreyWalls().Count(i =>
        {
            var w = b.Interior[i];
            var mid = (w.Start + w.End) * 0.5f;
            var n = PathMath.Left(PathMath.Dir(w.Start, w.End)) * (w.Thickness * 0.5f + 0.05f);
            return room.Contains(mid + n) || room.Contains(mid - n);
        });
        ImGui.Spacing();
        ImGui.TextColored(EditorTheme.TextDim, $"Made from {(walls == 1 ? "1 inside wall" : $"{walls} inside walls")} and the outside walls.");
        ImGui.TextWrapped("The room comes from its walls: move a wall and its rooms follow. Delete a wall and two rooms merge into one. Empty materials use the building's own.");
        DeleteButton(inside, "Delete room", "Make it empty space (its walls stay), merge it into a room next door, or remove it from the building (Delete)");
    }

    // A zone's heights before it has any saved (shown, and added on the first edit).
    FloorZone _pendingZone;
    Vector2 _pendingZoneAt;

    void ZoneRows(BuildingActor b, InteriorEditor inside, Part part)
    {
        var zone = inside.ZoneOf(part);
        if (zone == null) return;
        var p = b.Class.FindProperty("Zones");
        if (p?.Codec is not IElementCodec { Element: IStructCodec sc }) return;
        var info = zone.Info;
        if (info == null)
        {
            if (_pendingZone == null || _pendingZoneAt != part.At)
            {
                _pendingZone = new FloorZone { Storey = zone.Storey, Seed = InteriorEditor.ZonePoint(zone) };
                _pendingZoneAt = part.At;
            }
            info = _pendingZone;
        }
        string title = zone.Whole ? "Floor and ceiling" : $"Zone {zone.Index + 1} of {zone.Room.Zones.Count}  ·  {MathF.Abs(zone.Area.Area):0.#} m²";
        if (Category(title) && BeginRows("zone"))
        {
            object item = info;
            if (StructRows(b, sc, ref item, "Zone", ["Storey", "Seed"]))
            {
                if (zone.Info == null)
                {
                    b.Zones.Add((FloorZone)item);
                    _pendingZone = null;
                }
                b.PostEditChange(p);
            }
            ImGui.EndTable();
            ImGui.TextColored(EditorTheme.TextDim, "Heights from the storey's floor; slope is the rise per metre along x and z.");
        }
    }

    /// <summary>A category's full-width heading (raised, like a toolbar button); true while it is open.</summary>
    static bool Category(string name, bool open = true)
    {
        ImGui.PushStyleColor(ImGuiCol.Header, EditorTheme.Raised);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, EditorTheme.RaisedTop);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, EditorTheme.RaisedTop);
        bool expanded = ImGui.CollapsingHeader(name, open ? ImGuiTreeNodeFlags.DefaultOpen : 0);
        ImGui.PopStyleColor(3);
        return expanded;
    }

    /// <summary>Starts a category's two-column table (label, value).</summary>
    static bool BeginRows(string id)
    {
        if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp)) return false;
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 0.4f);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.6f);
        return true;
    }

    // ---------------------------------------------------------------- edits as undo steps

    /// <summary>Opens the undo step for an edit of <paramref name="actor"/> (once per drag or click).</summary>
    void BeginEdit(Actor actor, string what)
    {
        if (_transaction) return;
        _ctx.Undo.Begin($"Edit {what}");
        _ctx.Undo.Modify(actor, _snapshotOf == actor ? _snapshot : null);
        _transaction = true;
    }

    /// <summary>Closes the open step once no control is held any more (a drag ends, a text field loses focus).</summary>
    void CloseIfIdle()
    {
        if (!_transaction || ImGui.IsAnyItemActive()) return;
        _transaction = false;
        _ctx.Undo.End();
    }

    // ---------------------------------------------------------------- transform

    void TransformRows(Actor actor)
    {
        if (actor.RootComponent == null || !BeginRows("Transform")) return;
        var root = actor.RootComponent;
        var loc = root.RelativeLocation;
        if (LabelRow("Location") && DragVector("##loc", ref loc, 0.05f))
        {
            BeginEdit(actor, "Location");
            root.RelativeLocation = loc;
            actor.RerunConstruction();
        }
        var rot = Rotator.FromQuaternion(root.RelativeRotation);
        var euler = new Vector3(rot.Pitch, rot.Yaw, rot.Roll);
        if (LabelRow("Rotation", "Pitch, yaw, roll in degrees") && DragVector("##rot", ref euler, 0.5f))
        {
            BeginEdit(actor, "Rotation");
            root.RelativeRotation = new Rotator(euler.X, euler.Y, euler.Z).ToQuaternion();
            actor.RerunConstruction();
        }
        var scale = root.RelativeScale3D;
        if (LabelRow("Scale") && DragVector("##scale", ref scale, 0.01f))
        {
            BeginEdit(actor, "Scale");
            root.RelativeScale3D = scale;
            actor.RerunConstruction();
        }
        ImGui.EndTable();
    }

    static bool DragVector(string id, ref Vector3 v, float speed)
    {
        ImGui.SetNextItemWidth(-1);
        return ImGui.DragFloat3(id, ref v, speed, 0, 0, "%.3g");
    }

    // ---------------------------------------------------------------- properties

    static string Nice(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1]))) sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }

    static string Label(PropertyMeta p) => p.DisplayName ?? Nice(p.Name);

    /// <summary>Starts a row with a label (and its tooltip); the next control goes in the value column.</summary>
    static bool LabelRow(string label, string tooltip = null)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        ImGui.TableSetColumnIndex(1);
        return true;
    }

    void PropertyRow(Actor actor, RatProperty p)
    {
        ImGui.PushID(p.Name);
        object value = p.GetBoxed(actor);
        bool readOnly = !p.IsEditable;
        if (readOnly) ImGui.BeginDisabled();
        if (Edit(Label(p), p.Tooltip, p.Codec, p, ref value))
        {
            BeginEdit(actor, Label(p));
            p.SetBoxed(actor, value);
            actor.PostEditChange(p);
        }
        if (readOnly) ImGui.EndDisabled();
        ImGui.PopID();
    }

    /// <summary>One value's row (or rows, for lists and structs). Returns true when the value changed; lists and
    /// classes are changed in place and handed back too.</summary>
    bool Edit(string label, string tooltip, Codec codec, PropertyMeta meta, ref object value)
    {
        var type = codec.ValueType;
        switch (codec)
        {
            case IStructCodec sc when type != typeof(Vector2) && type != typeof(Vector3):
                return EditStruct(label, tooltip, sc, ref value);
            case IElementCodec ec when value is IList list:
                return EditList(label, tooltip, ec, list, ref value);
        }
        LabelRow(label, tooltip);
        ImGui.SetNextItemWidth(-1);
        double min = meta?.Min ?? double.NaN, max = meta?.Max ?? double.NaN;
        bool colour = meta?.Name.Contains("Color", StringComparison.OrdinalIgnoreCase) == true;
        switch (value)
        {
            case bool b:
                if (!ImGui.Checkbox("##v", ref b)) return false;
                value = b;
                return true;
            case int i:
            {
                int lo = double.IsNaN(min) ? int.MinValue : (int)min, hi = double.IsNaN(max) ? int.MaxValue : (int)max;
                if (!ImGui.DragInt("##v", ref i, 0.1f, lo, hi)) return false;
                value = Math.Clamp(i, lo, hi);
                return true;
            }
            case float f:
            {
                float lo = double.IsNaN(min) ? float.MinValue : (float)min, hi = double.IsNaN(max) ? float.MaxValue : (float)max;
                float speed = MathF.Max(0.001f, MathF.Abs(f) * 0.005f + 0.002f);
                if (!ImGui.DragFloat("##v", ref f, speed, lo, hi, "%.3g", ImGuiSliderFlags.AlwaysClamp)) return false;
                value = f;
                return true;
            }
            case double d:
            {
                float f = (float)d;
                if (!ImGui.DragFloat("##v", ref f, 0.01f, 0, 0, "%.4g")) return false;
                value = (double)f;
                return true;
            }
            case string s:
                return EditString(s, ref value);
            case Vector2 v2:
                if (!ImGui.DragFloat2("##v", ref v2, 0.02f, 0, 0, "%.3g")) return false;
                value = v2;
                return true;
            case Vector3 v3 when colour:
                if (!ImGui.ColorEdit3("##v", ref v3, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)) return false;
                value = v3;
                return true;
            case Vector3 v3:
                if (!ImGui.DragFloat3("##v", ref v3, 0.02f, 0, 0, "%.3g")) return false;
                value = v3;
                return true;
            case Vector4 v4 when colour:
                if (!ImGui.ColorEdit4("##v", ref v4, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR | ImGuiColorEditFlags.AlphaBar)) return false;
                value = v4;
                return true;
            case Vector4 v4:
                if (!ImGui.DragFloat4("##v", ref v4, 0.02f, 0, 0, "%.3g")) return false;
                value = v4;
                return true;
            case Quaternion q:
            {
                var r = Rotator.FromQuaternion(q);
                var e = new Vector3(r.Pitch, r.Yaw, r.Roll);
                if (!ImGui.DragFloat3("##v", ref e, 0.5f, 0, 0, "%.3g")) return false;
                value = new Rotator(e.X, e.Y, e.Z).ToQuaternion();
                return true;
            }
            case Enum en:
                return EditEnum(en, ref value);
        }
        if (type.IsEnum) return EditEnum((Enum)Enum.ToObject(type, 0), ref value);
        if (codec is IClassRefCodec cr) return EditClass(cr, ref value);
        if (codec is IObjectRefCodec or) return EditObject(or, ref value);
        if (type == typeof(string)) return EditString(null, ref value);
        ImGui.TextColored(EditorTheme.TextDim, value?.ToString() ?? "(none)");
        return false;
    }

    bool EditString(string s, ref object value)
    {
        s ??= "";
        int n = Encoding.UTF8.GetBytes(s.Length < 1000 ? s : s[..1000], _text);
        _text[n] = 0;
        if (!ImGui.InputText("##v", _text, (uint)_text.Length)) return false;
        value = Encoding.UTF8.GetString(_text, 0, Array.IndexOf(_text, (byte)0));
        return true;
    }

    static bool EditEnum(Enum current, ref object value)
    {
        var type = current.GetType();
        bool changed = false;
        if (ImGui.BeginCombo("##v", Nice(current.ToString())))
        {
            foreach (var option in Enum.GetValues(type))
            {
                bool selected = option.Equals(current);
                if (ImGui.Selectable(Nice(option.ToString()), selected) && !selected)
                {
                    value = option;
                    changed = true;
                }
                if (selected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    static bool EditClass(IClassRefCodec codec, ref object value)
    {
        var current = codec.ClassOf(value);
        bool changed = false;
        if (ImGui.BeginCombo("##v", current?.DisplayName ?? current?.Name ?? "None"))
        {
            if (ImGui.Selectable("None", current == null) && current != null)
            {
                value = codec.FromClass(null);
                changed = true;
            }
            foreach (var cls in RatClasses.All.Where(c => !c.IsAbstract && codec.BaseType.IsAssignableFrom(c.ClrType)).OrderBy(c => c.Name))
                if (ImGui.Selectable(cls.DisplayName ?? cls.Name, cls == current) && cls != current)
                {
                    value = codec.FromClass(cls);
                    changed = true;
                }
            ImGui.EndCombo();
        }
        return changed;
    }

    bool EditObject(IObjectRefCodec codec, ref object value)
    {
        var current = value as RatObject;
        bool changed = false;
        if (ImGui.BeginCombo("##v", current?.Name ?? "None"))
        {
            if (ImGui.Selectable("None", current == null) && current != null)
            {
                value = null;
                changed = true;
            }
            foreach (var a in _ctx.World.Actors.Where(a => !a.IsTransient && codec.ObjectType.IsInstanceOfType(a)))
                if (ImGui.Selectable($"{a.Name}##{a.Id}", a == current) && a != current)
                {
                    value = a;
                    changed = true;
                }
            ImGui.EndCombo();
        }
        return changed;
    }

    bool EditStruct(string label, string tooltip, IStructCodec codec, ref object value)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        bool open = ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.SpanFullWidth);
        if (tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        ImGui.TableSetColumnIndex(1);
        ImGui.TextColored(EditorTheme.TextDim, Summary(codec, value));
        if (!open) return false;
        bool changed = false;
        value ??= codec.CreateDefault();
        for (int i = 0; i < codec.Fields.Count; i++)
        {
            var f = codec.Fields[i];
            if (!f.IsVisible) continue;
            ImGui.PushID(i);
            object fv = codec.GetField(value, i);
            if (Edit(Label(f), f.Tooltip, f.Codec, f, ref fv))
            {
                value = codec.WithField(value, i, fv);
                changed = true;
            }
            ImGui.PopID();
        }
        ImGui.TreePop();
        return changed;
    }

    static string Summary(IStructCodec codec, object value)
    {
        if (value == null) return "";
        var parts = new List<string>();
        for (int i = 0; i < codec.Fields.Count && parts.Count < 3; i++)
        {
            var v = codec.GetField(value, i);
            string text = v switch
            {
                float f => f.ToString("0.##"),
                Vector2 v2 => $"{v2.X:0.##}, {v2.Y:0.##}",
                Vector3 v3 => $"{v3.X:0.##}, {v3.Y:0.##}, {v3.Z:0.##}",
                IList l => $"{l.Count}",
                null => "-",
                _ => v.ToString(),
            };
            parts.Add(text);
        }
        return string.Join("  ", parts);
    }

    bool EditList(string label, string tooltip, IElementCodec codec, IList list, ref object value)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        bool open = ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.SpanFullWidth);
        if (tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        ImGui.TableSetColumnIndex(1);
        ImGui.TextColored(EditorTheme.TextDim, list.Count == 1 ? "1 item" : $"{list.Count} items");
        bool changed = false;
        if (!list.IsFixedSize)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("+"))
            {
                // A new item copies the last one (the next path point starts where the last was), or a default.
                list.Add(list.Count > 0 ? codec.CloneElement(list[^1]) : codec.CreateElement());
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add an item");
        }
        if (!open) return changed;
        int remove = -1;
        for (int i = 0; i < list.Count; i++)
        {
            ImGui.PushID(i);
            object item = list[i];
            if (Edit($"[{i}]", null, codec.Element, null, ref item))
            {
                list[i] = item;
                changed = true;
            }
            if (!list.IsFixedSize)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("x")) remove = i;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this item");
            }
            ImGui.PopID();
        }
        if (remove >= 0)
        {
            list.RemoveAt(remove);
            changed = true;
        }
        ImGui.TreePop();
        value = list;
        return changed;
    }
}
