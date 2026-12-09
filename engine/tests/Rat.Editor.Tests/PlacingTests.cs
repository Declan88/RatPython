using System.Numerics;
using Rat.Building;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Objects;
using Xunit;

namespace Rat.Editor.Tests;

/// <summary>Dropping Build tiles into the level, raised floors and ramps inside a building, and the palette's
/// icons.</summary>
public class PlacingTests
{
    static EditorContext Empty()
    {
        var ctx = new EditorContext();
        ctx.SetWorld(World.CreateEmpty(WorldType.Editor, name: "Placing"), null);
        return ctx;
    }

    static PlaceItem Item(string cls, PlaceKind kind = PlaceKind.Actor) =>
        new(cls ?? kind.ToString(), Icon.Actor, cls == null ? null : RatClasses.All.First(c => c.Name == cls), kind, null);

    static int Count(EditorContext ctx) => ctx.World.Actors.Count(a => !a.IsTransient && !a.IsPendingKill && a is not WorldSettings);

    [Fact]
    public void DroppedBuildersAreCentredWhereTheyLand()
    {
        var ctx = Empty();
        Placing.Drop(ctx, Item("BuildingActor"), new Vector3(20.2f, 0, -7.9f), null, 0);
        var b = Assert.IsType<BuildingActor>(ctx.Selection.Primary);
        var c = b.Result.Bounds.Center;
        Assert.Equal(20f, c.X, 1);    // on the grid, the 10 x 8 footprint's middle under the drop point
        Assert.Equal(-8f, c.Z, 1);
        Assert.Equal(1, b.Storeys);
        ctx.Undo.Undo();
        Assert.Equal(0, Count(ctx));
    }

    [Fact]
    public void RoomsAndOpeningsWorkOnTheBuildingTheyLandOn()
    {
        var ctx = Empty();
        var house = ctx.World.SpawnActor<BuildingActor>(new Transform(Vector3.Zero));
        house.Storeys = 2;
        house.RerunConstruction();
        Placing.Drop(ctx, Item(null, PlaceKind.Room), new Vector3(3, 0, 3), house, 1);
        Assert.True(ctx.Interior.Active);
        Assert.Equal(1, ctx.Interior.Storey);
        Assert.Equal(InteriorTool.Room, ctx.Interior.Tool);
        ctx.Interior.Leave();

        Placing.Drop(ctx, Item(null, PlaceKind.Opening), new Vector3(3, 0, 3), house, 0);
        Assert.Equal(InteriorTool.Door, ctx.Interior.Tool);
        ctx.Interior.Leave();

        // Out in the open: an opening needs a building; a room makes a small one.
        int before = Count(ctx);
        Placing.Drop(ctx, Item(null, PlaceKind.Opening), new Vector3(40, 0, 40), null, 0);
        Assert.Equal(before, Count(ctx));
        Placing.Drop(ctx, Item(null, PlaceKind.Room), new Vector3(40, 0, 40), null, 0);
        var room = Assert.IsType<BuildingActor>(ctx.Selection.Primary);
        Assert.Equal("Room", room.Name);
        Assert.Single(room.FoundRooms);
        Assert.False(ctx.Interior.Active);
    }

    [Fact]
    public void RaisingARoomCarriesTheRampsEndingInIt()
    {
        var ctx = Empty();
        var house = ctx.World.SpawnActor<BuildingActor>(new Transform(Vector3.Zero));
        ctx.Interior.Enter(house);
        ctx.Interior.Edit("Draw walls", b => b.Interior.Add(ctx.Interior.NewWall(new Vector2(5, 0.2f), new Vector2(5, 7.8f))));
        ctx.Interior.RaiseRoom(new Vector2(2, 4), 0.5f);
        var info = Assert.Single(house.Zones);
        Assert.Equal(0.5f, info.FloorHeight, 3);

        ctx.Interior.AddRamp(new Vector2(8, 4), new Vector2(3, 4));
        var ramp = Assert.Single(house.Ramps);
        Assert.Equal(0f, ramp.StartHeight);
        Assert.Equal(0.5f, ramp.EndHeight, 3);       // it ends in the raised room
        Assert.Equal(new Part(PartKind.Ramp, 0), ctx.Interior.Selected);
        Assert.Equal(new Part(PartKind.Ramp, 0), ctx.Interior.HitTest(new Vector2(7, 4.2f), 0.05f));

        ctx.Interior.RaiseRoom(new Vector2(2, 4), InteriorView.FloorStep);
        Assert.Equal(0.75f, house.Ramps[0].EndHeight, 3);
        Assert.Equal(0f, house.Ramps[0].StartHeight);
        ctx.Undo.Undo();
        Assert.Equal(0.5f, house.Ramps[0].EndHeight, 3);
        Assert.Equal(0.5f, house.Zones[0].FloorHeight, 3);

        ctx.Interior.Selected = new Part(PartKind.Ramp, 0);
        Assert.True(ctx.Interior.DeleteSelected());
        Assert.Empty(house.Ramps);
        Assert.Equal("Delete ramp", ctx.Undo.UndoName);
    }

    [Fact]
    public void EveryPaletteIconParses()
    {
        foreach (var (icon, spec) in Widgets.SvgIcons)
        {
            var lines = SvgIcon.Polylines(spec);
            Assert.NotEmpty(lines);
            Assert.All(lines, l => Assert.All(l, p => Assert.True(p.X is >= -0.5f and <= 24.5f && p.Y is >= -0.5f and <= 24.5f, $"{icon}: {p}")));
        }
        // Arcs come out round: the opening's arch tops out at y = 10 (centre 12,13, radius 3).
        var arch = SvgIcon.Polylines(Widgets.SvgIcons[Icon.Opening])[1];
        Assert.Equal(10f, arch.Min(p => p.Y), 2);
    }
}
