using System.Numerics;
using Rat.Building;
using Rat.Core;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Editor;

/// <summary>What a Build tile does when it lands in the world: add an actor, or (Room, Opening) work on the building
/// it's dropped on.</summary>
public enum PlaceKind { Actor, Room, Opening }

/// <summary>A tile of the Build palette, or a row of the actor list: what gets dragged into the viewport.</summary>
public sealed record PlaceItem(string Label, Icon Icon, RatClass Class, PlaceKind Kind, string Tip);

/// <summary>Adding things to the level by dragging them from the Place panel into the viewport (or clicking them,
/// which puts them where the view looks). Each add is one undo step and selects what was added.</summary>
public static class Placing
{
    /// <summary>The ImGui drag-and-drop payload type; the item itself is <see cref="Dragging"/>.</summary>
    public const string Payload = "RAT_PLACE";

    /// <summary>The item being dragged from the Place panel (null: none).</summary>
    public static PlaceItem Dragging;

    /// <summary>Whether ImGui has a drag and drop under way.</summary>
    public static unsafe bool InFlight => ImGuiNET.ImGui.GetDragDropPayload().NativePtr != null;

    /// <summary>Drops <paramref name="item"/> at <paramref name="at"/> (world space, on whatever was under the mouse;
    /// <paramref name="under"/> is that actor and <paramref name="storey"/> the storey of it, when it's a building).</summary>
    public static void Drop(EditorContext ctx, PlaceItem item, Vector3 at, Actor under, int storey)
    {
        switch (item.Kind)
        {
            case PlaceKind.Room when under is BuildingActor b:
                ctx.Interior.Enter(b, storey);
                ctx.Interior.Tool = InteriorTool.Room;
                ctx.Notify($"Inside {b.Name}: drag a rectangle to wall off a room");
                return;
            case PlaceKind.Room:
            {
                // Out in the open: a one-room building.
                var room = Spawn(ctx, BuildingActor.StaticClass, at, centre: true, "Add room", a =>
                {
                    var b = (BuildingActor)a;
                    b.Footprint = [new(0, 0), new(5, 0), new(5, 4), new(0, 4)];
                    b.Name = "Room";
                });
                if (room != null) ctx.Notify("Added a one-room building: double-click it to go inside");
                return;
            }
            case PlaceKind.Opening when under is BuildingActor b:
                ctx.Interior.Enter(b, storey);
                ctx.Interior.Tool = InteriorTool.Door;
                ctx.Notify($"Inside {b.Name}: click a wall for a door (5: window)");
                return;
            case PlaceKind.Opening:
                ctx.Notify("Drop an opening on a building to put doors and windows in its walls");
                return;
            default:
                if (item.Class != null) Spawn(ctx, item.Class, at, centre: true, $"Add {item.Label}");
                return;
        }
    }

    /// <summary>Adds an actor of <paramref name="cls"/> at a point (on the grid). Builders are moved so their shape is
    /// centred there rather than their corner. Null if it couldn't be made.</summary>
    public static Actor Spawn(EditorContext ctx, RatClass cls, Vector3 at, bool centre, string undoName, Action<Actor> setup = null)
    {
        at = ctx.Settings.SnapPoint(at);
        ctx.Undo.Begin(undoName);
        try
        {
            var actor = ctx.World.SpawnActor(cls, new Transform(at));
            if (actor == null) return null;
            if (setup != null)
            {
                setup(actor);
                actor.RerunConstruction();
            }
            if (centre && actor is BuilderActor { Result: { } r } && r.Bounds.IsValid)
            {
                var c = r.Bounds.Center;
                var shift = ctx.Settings.SnapPoint(new Vector3(at.X - c.X, 0, at.Z - c.Z));
                if (shift.LengthSquared() > 1e-6f)
                {
                    var t = actor.ActorTransform;
                    actor.ActorTransform = new Transform(t.Location + shift, t.Rotation, t.Scale);
                    actor.RerunConstruction();
                }
            }
            ctx.Undo.Created(actor);
            ctx.Selection.Set(actor);
            return actor;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Log.Warn($"[Editor] couldn't add {cls.Name}: {e.Message}");
            return null;
        }
        finally
        {
            ctx.Undo.End();
        }
    }
}
