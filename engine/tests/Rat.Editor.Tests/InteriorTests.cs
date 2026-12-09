using System.Numerics;
using Rat.Building;
using Rat.Framework;
using Xunit;

namespace Rat.Editor.Tests;

/// <summary>Editing a building from the inside, headless: going in and out, drawing rooms, doors, holes, deleting,
/// and undo of each.</summary>
public class InteriorTests
{
    static (EditorContext ctx, BuildingActor house) Setup(int storeys = 2)
    {
        var ctx = new EditorContext();
        ctx.SetWorld(World.CreateEmpty(WorldType.Editor, name: "Inside"), null);
        var house = ctx.World.SpawnActor<BuildingActor>(new Transform(Vector3.Zero));
        house.Name = "House";
        house.Storeys = storeys;
        house.RerunConstruction();
        return (ctx, house);
    }

    [Fact]
    public void GoingInCutsAwayAndLeavingRestores()
    {
        var (ctx, house) = Setup(3);
        float fullTop = house.Result.Bounds.Max.Y;
        float ShownTop() => house.Result.Sections.Where(kv => house.PieceShown(BuildResult.PieceOf(kv.Key)))
            .SelectMany(kv => kv.Value.Positions).Max(p => p.Y);
        Assert.Equal(fullTop, ShownTop(), 3);
        ctx.Interior.Enter(house, 1);
        Assert.True(ctx.Interior.Active);
        Assert.Same(house, ctx.Selection.Primary);
        Assert.Equal(1, house.CutawayStorey);
        Assert.Equal(fullTop, house.Result.Bounds.Max.Y, 3);   // still built whole (a bake stays good)...
        Assert.Equal(2 * house.StoreyHeight - house.FloorThickness, ShownTop(), 3);   // ...shown to the 1st floor's ceiling
        Assert.False(ctx.Undo.CanUndo);   // looking isn't an edit

        // In a room (below the cut) the building shows whole, roof and all.
        ctx.Interior.CutAway = false;
        Assert.Equal(-1, house.CutawayStorey);
        Assert.Equal(fullTop, ShownTop(), 3);
        ctx.Interior.CutAway = true;
        Assert.Equal(1, house.CutawayStorey);

        ctx.Selection.Clear();   // picking something else leaves
        Assert.False(ctx.Interior.Active);
        Assert.Equal(-1, house.CutawayStorey);
        Assert.Equal(fullTop, ShownTop(), 3);
    }

    [Fact]
    public void TurningTheCameraOffThePlanOrTiltShowsTheRoofAgain()
    {
        var (ctx, house) = Setup();
        var camera = new EditorCamera();
        var view = new InteriorView(ctx, camera);
        ctx.Interior.Enter(house, 0);
        view.Follow();
        Assert.True(view.InPlanView);
        Assert.Equal(0, house.CutawayStorey);
        Assert.True(camera.View.Orthographic);
        camera.Position += new Vector3(1, 2, 0);   // panning and zooming stay in it
        view.Follow();
        Assert.True(view.InPlanView);

        // Orbiting off straight down: neither view, the building whole and in perspective.
        void Turn(float yaw, float pitch)
        {
            camera.View.Yaw += yaw;
            camera.View.Pitch = pitch;
            camera.View.UpdateVectors();
            view.Follow();
        }
        Turn(0, -60);
        Assert.False(view.InPlanView || view.InTiltedView);
        Assert.Equal(-1, house.CutawayStorey);
        Assert.False(camera.View.Orthographic);

        // Seen at an angle, the mouse works on the floor where it points (not on the cut, nearer the camera).
        Assert.True(ctx.Interior.OnFloor);
        var aim = new Vector3(3, 0, 4);
        Assert.True(ctx.Interior.PlanPoint(camera.Position, Vector3.Normalize(aim - camera.Position), out var at));
        Assert.Equal(3f, at.X, 1);
        Assert.Equal(4f, at.Y, 1);

        // T: the tilted view cuts away again, until the camera turns off it.
        view.ToggleTilt();
        Assert.True(view.InTiltedView);
        Assert.True(ctx.Interior.OnFloor);
        Assert.Equal(0, house.CutawayStorey);
        camera.Position += new Vector3(1, 0, 0);
        view.Follow();
        Assert.True(view.InTiltedView);
        Turn(10, camera.View.Pitch);
        Assert.False(view.InTiltedView);
        Assert.Equal(-1, house.CutawayStorey);

        // Looking straight down from over the storey again is the plan view.
        Turn(0, -89);
        Assert.True(view.InPlanView);
        Assert.False(ctx.Interior.OnFloor);
        Assert.Equal(0, house.CutawayStorey);
    }

    [Fact]
    public void ARoomDrawnAgainstTheWallJoinsTheBuildingOnThatStoreyOnly()
    {
        var (ctx, house) = Setup();
        float h = house.StoreyHeight;
        // The front wall (0,0)-(10,0): a door at x = 2, a first-floor window at x = 7; one on the east wall at z = 2.
        house.Openings.Clear();
        house.Openings.Add(new WallOpening { Position = 2, Width = 0.9f, Height = 2.1f });
        house.Openings.Add(new WallOpening { Position = 7, Bottom = h + 1, Width = 1, Height = 1.2f });
        house.Openings.Add(new WallOpening { Position = 12, Bottom = 1, Width = 1, Height = 1.2f });
        house.RerunConstruction();
        ctx.Interior.Enter(house, 0);
        // Drawn from the inside corner out past the front: its sides line up with the building's.
        ctx.Interior.AddRoom(new(0.2f, 0.2f), new(5.5f, -2));
        var outline = PathMath.Flatten(house.Footprint, true).Points;
        Assert.Equal(6, outline.Count);
        Assert.Equal(10 * 8 + 5.5f * 2, MathF.Abs(PathMath.SignedArea(outline)), 3);
        foreach (var v in new Vector2[] { new(0, -2), new(5.5f, -2), new(5.5f, 0), new(10, 0), new(10, 8), new(0, 8) })
            Assert.Contains(outline, p => Vector2.Distance(p, v) < 1e-4f);
        // Only on the ground floor: the first floor keeps the old outline, as a part of its own (with its window).
        Assert.Equal(1, house.FootprintStoreys);
        var upstairs = Assert.Single(house.Parts);
        Assert.Equal((1, 1, 4), (upstairs.Storey, upstairs.Storeys, upstairs.Points.Count));
        var window = Assert.Single(upstairs.Openings);
        Assert.Equal(new Vector2(7, 0), PathMath.Sample(PathMath.Flatten(upstairs.Points, true), window.Position, out _));
        Assert.Single(house.FoundRooms, r => r.Storey == 1);
        // The old wall between them is an inside wall on the ground floor, from face to face.
        var divider = Assert.Single(house.Interior);
        Assert.Equal((0, house.WallThickness), (divider.Storey, divider.Thickness));
        Assert.Equal(0f, divider.Start.Y, 3);
        Assert.Equal(0.2f, MathF.Min(divider.Start.X, divider.End.X), 3);
        Assert.Equal(5.3f, MathF.Max(divider.Start.X, divider.End.X), 3);
        Assert.Equal(2, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.NotSame(house.RoomAt(0, new(3, -1)), house.RoomAt(0, new(3, 4)));
        // The door went into it; the east one stays where it was.
        var doorAt = divider.Start + Vector2.Normalize(divider.End - divider.Start) * Assert.Single(divider.Openings).Position;
        Assert.Equal(2f, doorAt.X, 3);
        var east = Assert.Single(house.Openings);
        Assert.Equal(new Vector2(10, 2), PathMath.Sample(PathMath.Flatten(house.Footprint, true), east.Position, out _));

        ctx.Undo.Undo();
        Assert.Equal(4, house.Footprint.Count);
        Assert.Empty(house.Parts);
        Assert.Empty(house.Interior);
        Assert.Equal(3, house.Openings.Count);
    }

    [Fact]
    public void ARoomDrawnAwayFromTheBuildingIsPartOfItAndJoinsUpLater()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.Tool = InteriorTool.Room;
        ctx.Interior.AddRoom(new Vector2(15, 0), new Vector2(19, 4));
        Assert.Same(house, ctx.Interior.Building);
        var part = Assert.Single(house.Parts);
        Assert.Equal((0, 1), (part.Storey, part.Storeys));
        Assert.Equal(2, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.Empty(house.Interior);

        // A corridor drawn between them joins them into one outline, an inside wall at each end.
        ctx.Interior.AddRoom(new Vector2(10, 1), new Vector2(15, 3));
        Assert.Empty(house.Parts);
        Assert.Equal(12, house.Footprint.Count);
        Assert.Equal(2, house.Interior.Count);
        Assert.All(house.Interior, w => Assert.Equal(0, w.Storey));
        Assert.Equal(3, house.FoundRooms.Count(r => r.Storey == 0));
        ctx.Undo.Undo();
        Assert.Single(house.Parts);
        Assert.Equal(4, house.Footprint.Count);
        ctx.Undo.Undo();
        Assert.Empty(house.Parts);
    }

    [Fact]
    public void RoomsDrawnOnTheGridShareTheirWalls()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        // From the building's corner (the outside walls' middle line, on the grid): one wall, on the grid, ending there.
        ctx.Interior.AddRoom(new Vector2(0, 0), new Vector2(5, 8));
        var wall = Assert.Single(house.Interior);
        Assert.Equal((5f, 5f), (wall.Start.X, wall.End.X));
        Assert.Equal((0f, 8f), (MathF.Min(wall.Start.Y, wall.End.Y), MathF.Max(wall.Start.Y, wall.End.Y)));
        var west = house.RoomAt(0, new Vector2(2.5f, 4));
        Assert.Equal(0.2f, west.Area.Outline.Min(p => p.X), 3);    // built to the faces all the same
        Assert.Equal(4.8f, west.Area.Outline.Max(p => p.X), 3);
        // A room drawn a little off that wall shares it rather than standing a second wall beside it.
        ctx.Interior.AddRoom(new Vector2(5.3f, 0), new Vector2(10, 4));
        Assert.Equal(2, house.Interior.Count);
        Assert.DoesNotContain(house.Interior, w => MathF.Abs(w.Start.X - 5.3f) < 1e-3f || MathF.Abs(w.End.X - 5.3f) < 1e-3f);
        var added = house.Interior[1];
        Assert.Equal((4f, 4f), (added.Start.Y, added.End.Y));
        Assert.Equal(3, house.FoundRooms.Count);
    }

    [Fact]
    public void AnAreaWalledOffOutsideBecomesPartOfTheBuilding()
    {
        var (ctx, house) = Setup(1);
        // Walls closing off an area against the east wall, outside the building (as an older level might have).
        house.Interior.Add(new InteriorWall { Start = new(10, 2), End = new(14, 2), Thickness = 0.4f });
        house.Interior.Add(new InteriorWall { Start = new(14, 2), End = new(14, 6), Thickness = 0.4f });
        house.Interior.Add(new InteriorWall { Start = new(14, 6), End = new(10, 6), Thickness = 0.4f });
        house.RerunConstruction();
        ctx.Interior.Enter(house);   // going in takes it in
        Assert.Equal(8, house.Footprint.Count);
        Assert.Equal(10 * 8 + 4 * 4, MathF.Abs(PathMath.SignedArea(PathMath.Flatten(house.Footprint, true).Points)), 3);
        var divider = Assert.Single(house.Interior);   // its walls are outside walls; the old one between, an inside wall
        Assert.Equal((10f, 10f), (divider.Start.X, divider.End.X));
        Assert.Equal(2, house.FoundRooms.Count);
        ctx.Undo.Undo();
        Assert.Equal(4, house.Footprint.Count);
        Assert.Equal(3, house.Interior.Count);
    }

    [Fact]
    public void PickedPartsSnapToTheGrid()
    {
        var (ctx, house) = Setup(1);
        var In = ctx.Interior;
        ctx.Settings.GridSize = 0.5f;
        ctx.Settings.GridSnap = false;   // asked for, it snaps all the same
        In.Enter(house);
        In.Edit("Draw walls", b =>
        {
            var w = In.NewWall(new Vector2(1.13f, 2.27f), new Vector2(4.9f, 2.27f));
            w.Openings.Add(new WallOpening { Position = 1.3f, Width = 0.9f, Height = 2.1f });
            b.Interior.Add(w);
            b.Footprint[1] = new PathPoint(10.2f, 0.1f);
        });
        In.AddRoom(new Vector2(15.2f, 0.3f), new Vector2(19.2f, 4.3f));
        In.Selected = new Part(PartKind.Wall, 0);
        In.AddToSelection(new Part(PartKind.Corner, 1, -1));
        In.AddToSelection(new Part(PartKind.Opening, 0, 0));
        In.AddToSelection(new Part(PartKind.Room, At: new Vector2(17, 2)));
        In.SnapSelectionToGrid();
        var wall = house.Interior[0];
        Assert.Equal(new Vector2(1, 2.5f), wall.Start);
        Assert.Equal(new Vector2(5, 2.5f), wall.End);
        Assert.Equal(1.5f, wall.Openings[0].Position, 3);        // its middle at x = 2.5
        Assert.Equal(new Vector2(10, 0), house.Footprint[1].Position);
        var room = Assert.Single(house.Parts);
        Assert.Equal(new Vector2(15, 0.5f), room.Points[0].Position);   // moved whole: still 4 m square
        Assert.Equal(new Vector2(19, 4.5f), room.Points[2].Position);
        ctx.Undo.Undo();   // one step
        Assert.Equal(new Vector2(1.13f, 2.27f), house.Interior[0].Start);
        Assert.Equal(new Vector2(15.2f, 0.3f), house.Parts[0].Points[0].Position);
    }

    [Fact]
    public void RoomsCanBeRemoved()
    {
        var (ctx, house) = Setup(1);
        var In = ctx.Interior;
        In.Enter(house);
        // Removed: one room fewer on the ground floor.
        bool Delete(Vector2 at)
        {
            int before = house.FoundRooms.Count(r => r.Storey == 0);
            In.RemoveRoom(at);
            return house.FoundRooms.Count(r => r.Storey == 0) == before - 1;
        }
        // The only room: that's the whole building, refused (and the menu says why).
        Assert.NotNull(In.WhyNotRemove(new Vector2(5, 4)));
        Assert.False(Delete(new Vector2(5, 4)));
        Assert.Equal(4, house.Footprint.Count);

        // A room on its own: its part goes.
        In.AddRoom(new Vector2(15, 0), new Vector2(19, 4));
        Assert.True(Delete(new Vector2(17, 2)));
        Assert.Empty(house.Parts);
        ctx.Undo.Undo();
        Assert.Single(house.Parts);
        ctx.Undo.Undo();

        // A room standing free in another: its walls go.
        In.AddRoom(new Vector2(2, 2), new Vector2(5, 5));
        Assert.Equal(4, house.Interior.Count);
        Assert.True(Delete(new Vector2(3.5f, 3.5f)));
        Assert.Empty(house.Interior);
        Assert.Single(house.FoundRooms);
        ctx.Undo.Undo();
        ctx.Undo.Undo();

        // A room against the outside walls: the outline goes round where it was; the wall it shared is gone, and so
        // is the door in its outside wall, while the window in the wall that stays stays where it was.
        house.Openings.Add(new WallOpening { Position = 2, Width = 0.9f, Height = 2.1f });
        house.Openings.Add(new WallOpening { Position = 7, Bottom = 1, Width = 1, Height = 1.2f });
        house.RerunConstruction();
        In.AddRoom(new Vector2(0, 0), new Vector2(5, 8));
        Assert.Single(house.Interior);
        Assert.True(Delete(new Vector2(2.5f, 4)));
        Assert.Equal(40f, MathF.Abs(PathMath.SignedArea(PathMath.Flatten(house.Footprint, true).Points)), 3);
        Assert.Empty(house.Interior);
        Assert.Single(house.FoundRooms);
        var window = Assert.Single(house.Openings);
        Assert.Equal(new Vector2(7, 0), PathMath.Sample(PathMath.Flatten(house.Footprint, true), window.Position, out _));
        ctx.Undo.Undo();
        Assert.Equal(4, house.Footprint.Count);
        Assert.Equal(2, house.Openings.Count);
    }

    [Fact]
    public void DoorsSitOnTheGridAndCanBeDrawn()
    {
        var (ctx, house) = Setup(1);
        var In = ctx.Interior;
        In.Enter(house);
        ctx.Settings.GridSnap = true;
        ctx.Settings.GridSize = 0.5f;
        static bool OnGrid(float v) => MathF.Abs(v / 0.5f - MathF.Round(v / 0.5f)) < 1e-3f;
        // A wall starting off the grid: a door's middle goes onto a grid line across it, not whole steps from its start.
        house.Interior.Add(In.NewWall(new Vector2(0.3f, 3), new Vector2(9.7f, 3)));
        house.RerunConstruction();
        Assert.Equal(2.5f, 0.3f + In.OnGrid(0, 2.0f), 3);

        // Drawn along it: both ends on the grid, as wide as drawn.
        var drawn = In.DrawnOpening(0, 1.0f, 2.6f);
        Assert.NotNull(drawn);
        Assert.Equal(1.5f, drawn.Value.Width, 3);
        Assert.True(OnGrid(0.3f + drawn.Value.U - drawn.Value.Width * 0.5f) && OnGrid(0.3f + drawn.Value.U + drawn.Value.Width * 0.5f));
        // Drawn backwards just the same; a click (or a drag shorter than the narrowest door) isn't a drawn one.
        Assert.Equal(drawn, In.DrawnOpening(0, 2.6f, 1.0f));
        Assert.Null(In.DrawnOpening(0, 1.0f, 1.1f));
        In.AddOpening(0, drawn.Value.U, door: true, drawn.Value.Width);
        var door = Assert.Single(house.Interior[0].Openings);
        Assert.Equal(1.5f, door.Width, 3);
        Assert.True(InteriorEditor.IsDoor(door));
        // Not past the wall's end.
        Assert.True(In.DrawnOpening(0, 8f, 20f).Value is var end && end.U + end.Width * 0.5f <= 9.4f + 1e-3f);

        // In the outside wall: ends on the grid, and kept to the side it was started on (in from the corner).
        int outside = InteriorEditor.OutsideWall(-1);
        var path = In.OutsidePathOf(-1);
        float side = path.SegmentU1(0);
        var o = In.DrawnOpening(outside, side - 3.2f, side + 2f);
        Assert.NotNull(o);
        Assert.True(o.Value.U + o.Value.Width * 0.5f <= side - house.WallThickness * 0.5f + 1e-3f);
        foreach (float u in new[] { o.Value.U - o.Value.Width * 0.5f, o.Value.U + o.Value.Width * 0.5f })
        {
            var p = PathMath.Sample(path, u, out var dir);
            Assert.True(MathF.Abs(dir.X) < 1e-3f ? OnGrid(p.Y) : OnGrid(p.X), $"{p} off the grid");
        }

        // Grid snapping off: where it's put.
        ctx.Settings.GridSnap = false;
        Assert.Equal(2.0f, In.OnGrid(0, 2.0f), 4);
    }

    [Fact]
    public void ARoomWithRoomsAllRoundIsMadeEmptyOrMerged()
    {
        var (ctx, house) = Setup(1);
        var In = ctx.Interior;
        In.Enter(house);
        // A strip along the front, one wall across the whole building; over it, a room between two side rooms with
        // two rooms behind it. The middle room shares the most wall with the strip (6 m, against 3 m and 2 m).
        house.Interior.Add(In.NewWall(new Vector2(0, 3), new Vector2(10, 3)));
        house.Interior.Add(In.NewWall(new Vector2(2, 3), new Vector2(2, 8)));
        house.Interior.Add(In.NewWall(new Vector2(8, 3), new Vector2(8, 8)));
        house.Interior.Add(In.NewWall(new Vector2(2, 5), new Vector2(8, 5)));
        house.Interior.Add(In.NewWall(new Vector2(5, 5), new Vector2(5, 8)));
        house.RerunConstruction();
        Assert.Equal(6, house.FoundRooms.Count(r => r.Storey == 0));
        var middle = new Vector2(5, 4);
        Assert.NotSame(house.RoomAt(0, middle), house.RoomAt(0, new Vector2(5, 1)));

        // Delete asks how: nothing changes until it's answered. It can't be removed (the outline can't go round it).
        In.Selected = new Part(PartKind.Room, At: middle);
        Assert.True(In.DeleteSelected());
        Assert.Equal([middle], In.RoomsToDelete);
        Assert.Equal(6, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.False(ctx.Undo.CanUndo);
        Assert.NotNull(In.WhyNotRemove(middle));
        In.CancelRoomDelete();
        // What it can merge into: everything round it, the most shared wall first.
        var targets = In.MergeTargets(middle);
        Assert.Equal(5, targets.Count);
        Assert.Same(house.RoomAt(0, new Vector2(5, 1)), targets[0].Room);
        Assert.Equal(6f, targets[0].Length, 2);

        // Made empty space: still a room inside its walls, nothing else changed; undone, a room again.
        Assert.True(In.EmptyRooms([middle]));
        Assert.True(house.RoomAt(0, middle).Info is { Empty: true });
        Assert.True(In.AllEmpty([middle]));
        Assert.Equal(6, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.Equal(5, house.Interior.Count);
        Assert.True(In.EmptyRooms([middle], empty: false));
        Assert.False(In.AllEmpty([middle]));
        ctx.Undo.Undo();
        ctx.Undo.Undo();
        Assert.Null(house.RoomAt(0, middle).Info);

        // Merged into a room of its choosing (the side room, 2 m): only the wall between them goes.
        Assert.True(In.MergeRoom(middle, new Vector2(1, 5)));
        Assert.Same(house.RoomAt(0, middle), house.RoomAt(0, new Vector2(1, 5)));
        Assert.Contains(house.Interior, w => w.Start == new Vector2(0, 3) && w.End == new Vector2(10, 3));
        Assert.DoesNotContain(house.Interior, w => w.Start.X == 2 && MathF.Min(w.Start.Y, w.End.Y) < 4.9f);
        ctx.Undo.Undo();

        // Merged into the strip in front.
        Assert.True(In.MergeRoom(middle, new Vector2(5, 1)));
        Assert.Equal(5, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.Same(house.RoomAt(0, middle), house.RoomAt(0, new Vector2(5, 1)));
        // Only the stretch between them went: the front wall still runs on beside the side rooms, and the rest stay.
        var front = house.Interior.Where(w => MathF.Abs(w.Start.Y - 3) < 1e-3f && MathF.Abs(w.End.Y - 3) < 1e-3f)
            .Select(w => (MathF.Min(w.Start.X, w.End.X), MathF.Max(w.Start.X, w.End.X))).OrderBy(s => s.Item1).ToList();
        Assert.Equal(2, front.Count);
        Assert.Equal(0f, front[0].Item1, 2);
        Assert.Equal(2f, front[0].Item2, 2);
        Assert.Equal(8f, front[1].Item1, 2);
        Assert.Equal(10f, front[1].Item2, 2);
        Assert.Equal(6, house.Interior.Count);
        ctx.Undo.Undo();
        Assert.Equal(6, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.Equal(5, house.Interior.Count);
    }

    [Fact]
    public void RoomsAreDraggedWhole()
    {
        var (ctx, house) = Setup(1);
        var In = ctx.Interior;
        In.Enter(house);
        void Drag(Vector2 at, Vector2 by)
        {
            var move = In.MoveOf(at);
            Assert.NotNull(move);
            var from = In.TakePositions();
            In.BeginChange("Move room");
            In.MoveRoom(move, from, by);
            In.EndChange();
            In.SettleRoom(move, from, by);
        }
        // A room on its own, with a zone set inside it: it all goes along.
        In.AddRoom(new Vector2(15, 0), new Vector2(19, 4));
        In.SetRoomFloor(new Vector2(17, 2), 0.5f);
        Drag(new Vector2(17, 2), new Vector2(2, 1));
        Assert.Equal(new Vector2(17, 1), house.Parts[0].Points[0].Position);
        Assert.Equal(0.5f, house.FloorLift(house.ZoneAt(0, new Vector2(19, 3))), 3);

        // Put over the building it goes back; put against it, it joins on.
        Drag(new Vector2(19, 3), new Vector2(-12, 0));
        Assert.Equal(new Vector2(17, 1), house.Parts[0].Points[0].Position);
        Drag(new Vector2(19, 3), new Vector2(-7, 0));
        Assert.Empty(house.Parts);
        Assert.Equal(8, house.Footprint.Count);
        Assert.Single(house.Interior);
        Assert.Equal(2, house.FoundRooms.Count);

        // A room standing free inside another: its walls move. One against the outside walls doesn't move alone.
        var (ctx2, house2) = Setup(1);
        ctx2.Interior.Enter(house2);
        ctx2.Interior.AddRoom(new Vector2(2, 2), new Vector2(5, 5));
        var free = ctx2.Interior.MoveOf(new Vector2(3.5f, 3.5f));
        Assert.Null(free.Part);
        Assert.Equal(4, free.Walls.Count);
        var was = ctx2.Interior.TakePositions();
        ctx2.Interior.MoveRoom(free, was, new Vector2(1, 0));
        Assert.Equal(3f, house2.Interior.Min(w => MathF.Min(w.Start.X, w.End.X)), 3);
        Assert.Equal(2, house2.FoundRooms.Count);
        ctx2.Interior.AddRoom(new Vector2(0.2f, 6), new Vector2(3, 7.8f));
        Assert.Null(ctx2.Interior.MoveOf(new Vector2(1, 7)));
    }

    [Fact]
    public void ANewStoreyStartsEmptyOrAsACopy()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        ctx.Interior.AddStorey(copy: false);
        Assert.Equal((2, 1, 1), (house.StoreyCount, house.FootprintTop, ctx.Interior.Storey));
        Assert.Empty(house.FoundRooms.Where(r => r.Storey == 1));
        // A room drawn on it stands on the storey below; one off the building up here is refused.
        ctx.Interior.AddRoom(new Vector2(19, 0), new Vector2(22, 3));
        Assert.Empty(house.Parts);
        ctx.Interior.AddRoom(new Vector2(1, 1), new Vector2(4, 5));
        var room = Assert.Single(house.Parts);
        Assert.Equal((1, 1), (room.Storey, room.Storeys));
        Assert.Single(house.FoundRooms, r => r.Storey == 1);

        // Copied up: the top storey's outline goes up one more, its walls copied.
        ctx.Interior.AddStorey(copy: true);
        Assert.Equal(3, house.StoreyCount);
        Assert.Equal(2, room.Storeys);
        Assert.Single(house.FoundRooms, r => r.Storey == 2);

        // A storey added in the details starts empty too.
        var (ctx2, house2) = Setup(1);
        var storeys = house2.Class.FindProperty("Storeys");
        house2.Storeys = 2;
        house2.PostEditChange(storeys);
        Assert.Equal(1, house2.FootprintTop);
        Assert.Empty(house2.FoundRooms.Where(r => r.Storey == 1));
    }

    [Fact]
    public void ARoomStickingOutThroughTheWallIsRefused()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house, 0);
        ctx.Interior.AddRoom(new(2, 3), new(5, -2));
        Assert.Equal(4, house.Footprint.Count);
        Assert.Empty(house.Interior);
        Assert.False(ctx.Undo.CanUndo);
    }

    [Fact]
    public void CutawayIsNeverSaved()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house, 1);
        Assert.DoesNotContain("Cutaway", LevelSerializer.ActorToJson(house));
    }

    [Fact]
    public void ARoomInACornerAddsOnlyTheMissingWalls()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house);
        var inner = house.InnerOutline;
        var min = new Vector2(inner.Min(p => p.X), inner.Min(p => p.Y));
        Assert.Single(house.FoundRooms, r => r.Storey == 0);

        ctx.Interior.AddRoom(min, min + new Vector2(4, 3));
        Assert.Equal(2, house.Interior.Count);   // the outside walls already close two sides
        Assert.All(house.Interior, w => Assert.Equal(0, w.Storey));
        Assert.Equal(2, house.FoundRooms.Count(r => r.Storey == 0));
        Assert.Equal(PartKind.Room, ctx.Interior.Selected.Kind);
        var room = house.RoomAt(0, ctx.Interior.Selected.At);
        Assert.NotNull(room);
        Assert.InRange(MathF.Abs(room.Area.Area), 10.5f, 12f);   // 4 x 3, less half a wall on two sides

        ctx.Undo.Undo();
        Assert.Empty(house.Interior);
        Assert.Single(house.FoundRooms, r => r.Storey == 0);
        Assert.Equal(0, house.CutawayStorey);   // undo keeps the inside view
    }

    [Fact]
    public void UncoveredSkipsWalledParts()
    {
        var parts = InteriorEditor.Uncovered(new Vector2(0, 0), new Vector2(10, 0), [(new Vector2(2, 0), new Vector2(4, 0)), (new Vector2(3, 0), new Vector2(6, 0)), (new Vector2(0, 1), new Vector2(10, 1))]);
        Assert.Equal(2, parts.Count);
        Assert.Equal(new Vector2(0, 0), parts[0].Item1);
        Assert.Equal(new Vector2(2, 0), parts[0].Item2);
        Assert.Equal(new Vector2(6, 0), parts[1].Item1);
        Assert.Equal(new Vector2(10, 0), parts[1].Item2);
    }

    [Fact]
    public void NewDoorsTakeTheWidthSetForThem()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        Assert.False(ctx.Interior.DoorWidthSet);
        Assert.Equal(0.9f, ctx.Interior.OpeningDefaults(0, door: true).Width);
        Assert.Equal(1.1f, ctx.Interior.OpeningDefaults(-1, door: true).Width);
        ctx.Interior.DoorWidth = 1.4f;
        ctx.Interior.AddOpening(0, 2f, door: true);
        ctx.Interior.AddOpening(-1, 3f, door: true);
        Assert.Equal(1.4f, house.Interior[0].Openings[0].Width);
        Assert.Equal(1.4f, house.Openings[^1].Width);
        ctx.Interior.AddOpening(-1, 6f, door: false);
        Assert.NotEqual(1.4f, house.Openings[^1].Width);   // windows keep their own
        ctx.Interior.DefaultDoorWidth();
        Assert.Equal(0.9f, ctx.Interior.OpeningDefaults(0, door: true).Width);
    }

    [Fact]
    public void ASolidRoomDrawnAgainstAnOpenWallShutsItOff()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.OpenWalls = true;
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        ctx.Interior.OpenWalls = false;
        // A room on the far side, half the wall's length: that half goes solid, the rest stays open.
        ctx.Interior.AddRoom(new Vector2(5, 0.2f), new Vector2(9.8f, 4f));
        var on = house.Interior.Where(w => MathF.Abs(w.Start.X - 5) < 1e-3f && MathF.Abs(w.End.X - 5) < 1e-3f).ToList();
        Assert.Equal(2, on.Count);
        var solid = Assert.Single(on, w => !w.Open);
        Assert.Equal(3.8f, Vector2.Distance(solid.Start, solid.End), 3);
        Assert.Equal(3.8f, Vector2.Distance(Assert.Single(on, w => w.Open).Start, Assert.Single(on, w => w.Open).End), 3);
        Assert.Equal(3, house.FoundRooms.Count);
        ctx.Undo.Undo();
        Assert.True(Assert.Single(house.Interior).Open);

        // The same room drawn with open walls leaves the open wall as it is.
        ctx.Interior.OpenWalls = true;
        ctx.Interior.AddRoom(new Vector2(5, 0.2f), new Vector2(9.8f, 4f));
        Assert.All(house.Interior, w => Assert.True(w.Open));
    }

    [Fact]
    public void DoorsGoInInsideAndOutsideWalls()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house, 1);
        ctx.Interior.BeginChange("Draw walls");
        house.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f)));
        ctx.Interior.EndChange();
        ctx.Interior.AddOpening(0, 2f, door: true);
        Assert.Single(house.Interior[0].Openings);
        Assert.Equal(0f, house.Interior[0].Openings[0].Bottom);
        Assert.Equal(new Part(PartKind.Opening, 0, 0), ctx.Interior.Selected);

        ctx.Interior.AddOpening(-1, 3f, door: false);
        var window = house.Openings[^1];
        Assert.Equal(house.StoreyHeight + house.SillHeight, window.Bottom, 3);   // on this storey, at the sill
        Assert.Equal(1, ctx.Interior.StoreyOf(window));

        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Empty(house.Openings);
        ctx.Undo.Undo();
        Assert.Single(house.Openings);
    }

    [Fact]
    public void FloorHolesNeedAnUpperStorey()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house, 0);
        ctx.Interior.AddHole(new Vector2(1, 1), new Vector2(3, 4));
        Assert.Empty(house.FloorHoles);
        ctx.Interior.SetStorey(1);
        ctx.Interior.AddHole(new Vector2(1, 1), new Vector2(3, 4));
        Assert.Single(house.FloorHoles);
        Assert.Equal(1, house.FloorHoles[0].Storey);
        Assert.Equal(new Part(PartKind.Hole, 0), ctx.Interior.HitTest(new Vector2(2, 2), 0.05f));
    }

    [Fact]
    public void HitTestFindsWallsBeforeRooms()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house);
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        Assert.Equal(new Part(PartKind.Wall, 0), ctx.Interior.HitTest(new Vector2(5.05f, 4), 0.05f));
        Assert.Equal(PartKind.Room, ctx.Interior.HitTest(new Vector2(2, 4), 0.05f).Kind);
        Assert.Equal(PartKind.None, ctx.Interior.HitTest(new Vector2(-3, 4), 0.05f).Kind);
        Assert.Equal(2, house.FoundRooms.Count(r => r.Storey == 0));

        ctx.Interior.Selected = new Part(PartKind.Wall, 0);
        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Single(house.FoundRooms, r => r.Storey == 0);   // the two rooms merged
    }

    [Fact]
    public void UndoingTheBuildingAwayLeavesIt()
    {
        var ctx = new EditorContext();
        ctx.SetWorld(World.CreateEmpty(WorldType.Editor, name: "Inside"), null);
        BuildingActor house = null;
        ctx.Undo.Begin("Add building");
        house = ctx.World.SpawnActor<BuildingActor>(new Transform(Vector3.Zero));
        ctx.Undo.Created(house);
        ctx.Undo.End();
        ctx.Interior.Enter(house);
        ctx.Undo.Undo();
        ctx.Interior.Validate();
        Assert.False(ctx.Interior.Active);
        Assert.Null(ctx.Interior.Building);
    }

    [Fact]
    public void RoomsGetCeilingLightsThatFollowTheirSettings()
    {
        var (ctx, house) = Setup();
        int Lights() => ctx.World.Actors.Count(a => a is PointLight && a.Owner == house && !a.IsPendingKill);
        int all = Lights();
        Assert.True(all >= 2);   // every room on both storeys has at least one
        Assert.All(ctx.World.Actors.OfType<PointLight>(), l => Assert.True(l.IsTransient));   // never saved

        ctx.Interior.Enter(house, 0);
        Assert.Equal(all, Lights());   // cutting away only hides the storey above: its lights stay (and stay baked)
        ctx.Interior.Leave();

        var room = house.FoundRooms.First(r => r.Storey == 0);
        ctx.Undo.Record("No lights", [house], () =>
        {
            house.Rooms.Add(new RoomInfo { Storey = 0, Seed = BuildingActor.RoomMiddle(room.Area), Lights = 0 });
            house.RerunConstruction();
        });
        Assert.Equal(all / 2, Lights());   // one room on each storey: the ground floor's are gone

        house.RoomLights = false;
        house.RerunConstruction();
        Assert.Equal(0, Lights());
    }

    [Fact]
    public void OpenWallsSplitRoomsWhoseEdgesTiltTheirFloors()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.OpenWalls = true;
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        Assert.True(house.Interior[0].Open);
        Assert.Equal(2, house.FoundRooms.Count);
        var at = new Vector2(7.5f, 4);
        var room = house.ZoneAt(0, at);
        Assert.Equal(5f, room.Area.Outline.Min(p => p.X), 3);   // no wall to stop short of

        // Lift the edge on the open wall: the floor slopes down to the far side, which stays put.
        int edge = Enumerable.Range(0, room.Area.Outline.Count).First(e => MathF.Abs(InteriorEditor.EdgeFrame(room.Area, e).Mid.X - 5) < 0.01f);
        ctx.Interior.SetEdgeHeight(at, edge, 0.8f);
        room = house.ZoneAt(0, at);
        Assert.Equal(0.8f, house.FloorHeightAt(room, new Vector2(5, 4)), 2);
        Assert.Equal(0.4f, house.FloorHeightAt(room, new Vector2(7.4f, 1)), 2);
        Assert.Equal(0f, house.FloorHeightAt(room, new Vector2(9.8f, 4)), 2);
        Assert.Equal(0.4f, ctx.Interior.FloorAt(new Vector2(7.4f, 6)), 2);   // what new ramps start from

        // Raising the room keeps its slope; levelling the edge flattens it.
        ctx.Interior.SetRoomFloor(at, house.FloorLift(room) + 0.5f);
        room = house.ZoneAt(0, at);
        Assert.Equal(1.3f, house.FloorHeightAt(room, new Vector2(5, 4)), 2);
        ctx.Interior.SetEdgeHeight(at, edge, 0.5f);
        Assert.Equal(Vector2.Zero, house.ZoneAt(0, at).Info.FloorSlope);
        Assert.Equal(0.5f, house.FloorLift(house.ZoneAt(0, at)), 2);

        // Ceilings: lowered, kept a metre over the floor; back at the storey's it's the storey's own again, and past it
        // (a one-storey building's flat roof) it goes up through the roof.
        ctx.Interior.SetRoomCeiling(at, 2.5f);
        Assert.Equal(2.5f, house.CeilingAt(house.ZoneAt(0, at)), 2);
        ctx.Interior.SetRoomCeiling(at, 1f);
        Assert.Equal(1.5f, house.CeilingAt(house.ZoneAt(0, at)), 2);
        ctx.Interior.SetRoomCeiling(at, house.StoreyHeight - house.FloorThickness);
        Assert.Equal(0f, house.ZoneAt(0, at).Info.CeilingHeight);
        ctx.Interior.SetRoomCeiling(at, 6f);
        Assert.Equal(6f, house.CeilingAt(house.ZoneAt(0, at)), 2);
        ctx.Undo.Undo();
        ctx.Undo.Undo();
        Assert.Equal(1.5f, house.CeilingAt(house.ZoneAt(0, at)), 2);

        // Doors don't go in open walls: they have nothing to cut.
        ctx.Interior.OpenWalls = false;
        Assert.False(ctx.Interior.NewWall(Vector2.Zero, Vector2.One).Open);
    }

    [Fact]
    public void LoopCutsAndInsetsMakeZonesThatKeepTheirHeights()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.RaiseRoom(new Vector2(5, 4), 0.5f);

        // A cut across the middle, square to the nearest edge (the long one): one room, two zones, both still raised.
        ctx.Interior.LoopCut(new Vector2(5.1f, 4));
        var cut = Assert.Single(house.Borders);
        Assert.Equal(5f, cut.Points[0].Position.X, 3);
        Assert.Single(house.FoundRooms);
        Assert.Equal(2, house.FoundRooms[0].Zones.Count);
        Assert.All(house.FoundRooms[0].Zones, z => Assert.Equal(0.5f, house.FloorLift(z), 3));
        Assert.Equal(new Part(PartKind.Border, 0), ctx.Interior.Selected);
        ctx.Undo.Undo();
        Assert.Empty(house.Borders);

        // Three at once, evenly spread; then an inset in the first zone, raised on its own.
        ctx.Interior.LoopCut(new Vector2(5, 4), 3);
        Assert.Equal(3, house.Borders.Count);
        Assert.Equal(4, house.FoundRooms[0].Zones.Count);
        ctx.Interior.Inset(new Vector2(1.4f, 4), 0.5f);
        Assert.Equal(4, house.Borders.Count);
        Assert.True(house.Borders[3].Closed);
        Assert.Equal(5, house.FoundRooms[0].Zones.Count);
        Assert.Equal(0.5f, house.FloorLift(house.ZoneAt(0, new Vector2(1.4f, 4))), 3);
        ctx.Interior.SetRoomFloor(new Vector2(1.4f, 4), 1f);
        Assert.Equal(1f, house.FloorLift(house.ZoneAt(0, new Vector2(1.4f, 4))), 3);
        Assert.Equal(0.5f, house.FloorLift(house.ZoneAt(0, new Vector2(0.4f, 4))), 3);   // the ring round it
        Assert.Null(ctx.Interior.InsetLoop(new Vector2(1.4f, 4), 3f));   // deeper than the zone is wide

        // A zone's edge tilts it; steps build it as stairs.
        var at = new Vector2(3.8f, 4);
        var zone = house.ZoneAt(0, at);
        int edge = Enumerable.Range(0, zone.Area.Outline.Count).First(e => MathF.Abs(InteriorEditor.EdgeFrame(zone.Area, e).Mid.X - 5f) < 0.01f);
        ctx.Interior.SetEdgeHeight(at, edge, 1.1f);
        ctx.Interior.SetSteps(at, true);
        zone = house.ZoneAt(0, at);
        Assert.NotNull(house.StepsOf(zone));
        Assert.Equal(1.1f, house.FloorRange(zone).High, 2);

        // Several picked: moved together, deleted together (one undo step each).
        ctx.Interior.Selected = new Part(PartKind.Border, 0);
        ctx.Interior.AddToSelection(new Part(PartKind.Border, 3));
        Assert.True(ctx.Interior.MovesMany);
        var before = ctx.Interior.TakePositions();
        ctx.Interior.BeginChange("Move parts");
        ctx.Interior.MoveSelected(before, new Vector2(0.5f, 0));
        ctx.Interior.EndChange();
        Assert.Equal(before.Borders[0][0].Position.X + 0.5f, house.Borders[0].Points[0].Position.X, 3);
        Assert.Equal(before.Borders[3][0].Position.X + 0.5f, house.Borders[3].Points[0].Position.X, 3);
        Assert.Equal(before.Borders[1][0].Position.X, house.Borders[1].Points[0].Position.X, 3);   // not picked
        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Equal(2, house.Borders.Count);
        Assert.Equal("Delete 2 parts", ctx.Undo.UndoName);
        ctx.Undo.Undo();
        Assert.Equal(4, house.Borders.Count);

        // Shift+click toggling; two points in one zone are the same zone.
        ctx.Interior.Selected = new Part(PartKind.Room, At: new Vector2(0.4f, 4));
        ctx.Interior.AddToSelection(new Part(PartKind.Room, At: new Vector2(0.3f, 1)), toggle: true);
        Assert.Empty(ctx.Interior.Selection);
    }

    [Fact]
    public void CornersSplitAndDelete()
    {
        var (ctx, house) = Setup();
        ctx.Interior.Enter(house);
        ctx.Interior.SplitEdge(0);
        Assert.Equal(5, house.Footprint.Count);
        Assert.Equal(new Vector2(5, 0), house.Footprint[1].Position);
        Assert.Equal(new Part(PartKind.Corner, 1), ctx.Interior.Selected);
        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Equal(4, house.Footprint.Count);
        ctx.Undo.Undo();
        ctx.Undo.Undo();
        Assert.Equal(4, house.Footprint.Count);
        Assert.Equal(new Vector2(10, 0), house.Footprint[1].Position);
    }

    [Fact]
    public void CornersWallEndsAndBorderPointsMoveTogether()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(2, 4), new Vector2(9.8f, 4))));
        ctx.Interior.LoopCut(new Vector2(5, 2));
        int border = house.Borders.Count - 1;

        // The right-hand side of the building: two corners, the wall's end and one end of the cut.
        ctx.Interior.Selected = new Part(PartKind.Corner, 1);
        ctx.Interior.AddToSelection(new Part(PartKind.Corner, 2));
        ctx.Interior.AddToSelection(new Part(PartKind.WallEnd, 0, 1));
        Assert.True(ctx.Interior.MovesMany);
        var before = ctx.Interior.TakePositions();
        ctx.Interior.BeginChange("Move parts");
        ctx.Interior.MoveSelected(before, new Vector2(2, 0));
        ctx.Interior.EndChange();
        Assert.Equal(new Vector2(12, 0), house.Footprint[1].Position);
        Assert.Equal(new Vector2(12, 8), house.Footprint[2].Position);
        Assert.Equal(new Vector2(11.8f, 4), house.Interior[0].End);
        Assert.Equal(new Vector2(2, 4), house.Interior[0].Start);   // the other end stays
        Assert.Equal(new Vector2(0, 0), house.Footprint[0].Position);

        // Delete leaves picked corners alone when wall ends are picked too.
        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Equal(4, house.Footprint.Count);
        ctx.Undo.Undo();
        Assert.Equal(new Vector2(10, 0), house.Footprint[1].Position);

        // One point of a border on its own.
        var p0 = house.Borders[border].Points[0].Position;
        var p1 = house.Borders[border].Points[1].Position;
        ctx.Interior.Selected = new Part(PartKind.BorderPoint, border, 1);
        before = ctx.Interior.TakePositions();
        ctx.Interior.MoveSelected(before, new Vector2(0.5f, 0));
        Assert.Equal(p0, house.Borders[border].Points[0].Position);
        Assert.Equal(p1 + new Vector2(0.5f, 0), house.Borders[border].Points[1].Position);
    }

    [Fact]
    public void ATaperedRingSlopesDownToASunkenMiddle()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        ctx.Interior.Inset(new Vector2(5, 4), 2f);
        ctx.Interior.SetRoomFloor(new Vector2(5, 4), -1f);
        ctx.Interior.SetTaper(new Vector2(1, 4), true);
        var ring = house.ZoneAt(0, new Vector2(1, 4));
        Assert.True(ring.Info.Taper);
        var (low, high) = house.FloorRange(ring);
        Assert.Equal(-1f, low, 2);
        Assert.Equal(0f, high, 2);
        Assert.Equal("Taper floor", ctx.Undo.UndoName);
        ctx.Undo.Undo();
        Assert.False(house.ZoneAt(0, new Vector2(1, 4)).Info?.Taper ?? false);
    }

    [Fact]
    public void CeilingEdgesTiltTheCeilingAndCutsKeepIt()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        var at = new Vector2(5, 4);
        var zone = house.ZoneAt(0, at);
        float full = house.StoreyHeight - house.FloorThickness;
        int Edge(Func<Vector2, bool> where) => Enumerable.Range(0, zone.Area.Outline.Count).First(e => where(InteriorEditor.EdgeFrame(zone.Area, e).Mid));
        int left = Edge(m => m.X < 1), right = Edge(m => m.X > 9);

        // The left edge's ceiling down a metre, the right side staying at the top.
        ctx.Interior.SetCeilingEdge(at, left, full - 1f);
        Assert.Equal("Ceiling slope", ctx.Undo.UndoName);
        zone = house.ZoneAt(0, at);
        var leftMid = InteriorEditor.EdgeFrame(zone.Area, left).Mid;
        var rightMid = InteriorEditor.EdgeFrame(zone.Area, right).Mid;
        Assert.Equal(full - 1f, house.CeilingAt(zone, leftMid), 2);
        Assert.Equal(full, house.CeilingAt(zone, rightMid), 2);
        Assert.Equal(full - 1f, house.CeilingRange(zone).Low, 2);

        // The floor's edge handles are separate: tilting the floor leaves the ceiling.
        ctx.Interior.SetEdgeHeight(at, right, 0.5f);
        zone = house.ZoneAt(0, at);
        Assert.Equal(0.5f, house.FloorHeightAt(zone, rightMid), 2);
        Assert.Equal(full - 1f, house.CeilingAt(zone, leftMid), 2);

        // A cut across keeps the same ceiling plane on both sides.
        ctx.Interior.LoopCut(new Vector2(5, 4.1f));
        Assert.Equal(full - 1f, house.CeilingAt(house.ZoneAt(0, new(0.5f, 4)), leftMid), 2);
        Assert.Equal(full, house.CeilingAt(house.ZoneAt(0, new(9.5f, 4)), rightMid), 2);
        ctx.Undo.Undo();

        // Back level at the top: flat, the storey's own again.
        zone = house.ZoneAt(0, at);
        ctx.Interior.SetCeilingEdge(at, left, full);
        zone = house.ZoneAt(0, at);
        Assert.Equal(Vector2.Zero, zone.Info.CeilingSlope);
        Assert.Equal(0f, zone.Info.CeilingHeight);
    }

    [Fact]
    public void DraggingACeilingUpPastTheStoreyOpensTheOneAbove()
    {
        var (ctx, house) = Setup(2);
        ctx.Interior.Enter(house, 0);
        float h = house.StoreyHeight, full = h - house.FloorThickness;
        ctx.Interior.AddZoneBox(new Vector2(2, 2), new Vector2(8, 6));
        var at = new Vector2(5, 4);
        ctx.Interior.SetRoomCeiling(at, h + full);
        Assert.Equal(h + full, house.CeilingAt(house.ZoneAt(0, at)), 2);
        var over = house.ZoneAt(1, at);
        Assert.True(over.Open);
        Assert.Null(house.ZoneAt(1, new Vector2(1, 4)).Below);   // beside it, the first floor as it was

        // Up there it's the hall's: its floor can't be set from the first floor.
        ctx.Interior.SetStorey(1);
        string last = ctx.Undo.UndoName;
        ctx.Interior.SetRoomFloor(at, 0.5f);
        Assert.Equal(last, ctx.Undo.UndoName);
        Assert.True(house.ZoneAt(1, at).Open);

        // Back down to the storey's own height: the first floor closes over it again.
        ctx.Interior.SetStorey(0);
        ctx.Interior.SetRoomCeiling(at, full);
        Assert.Equal(0f, house.ZoneAt(0, at).Info.CeilingHeight);
        Assert.Null(house.ZoneAt(1, at).Below);
    }

    [Fact]
    public void NewWallsAreAsThickAsTheBuildingsUnlessSetHere()
    {
        var (ctx, house) = Setup(1);
        ctx.Interior.Enter(house);
        Assert.Equal(house.WallThickness, ctx.Interior.NewWall(new(1, 1), new(4, 1)).Thickness);
        house.WallThickness = 0.3f;
        Assert.Equal(0.3f, ctx.Interior.NewWall(new(1, 1), new(4, 1)).Thickness);
        ctx.Interior.WallThickness = 0.1f;
        Assert.True(ctx.Interior.WallThicknessSet);
        Assert.Equal(0.1f, ctx.Interior.NewWall(new(1, 1), new(4, 1)).Thickness);
        ctx.Interior.MatchBuildingThickness();
        Assert.Equal(0.3f, ctx.Interior.NewWall(new(1, 1), new(4, 1)).Thickness);
    }
}
