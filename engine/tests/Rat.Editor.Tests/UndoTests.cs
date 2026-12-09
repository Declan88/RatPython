using System.Numerics;
using Rat.Building;
using Rat.Framework;
using Xunit;

namespace Rat.Editor.Tests;

/// <summary>Undo and redo of the editor's edits, headless: an editor world with builder actors, no window.</summary>
public class UndoTests
{
    static (EditorContext ctx, WallActor wall) Setup()
    {
        var ctx = new EditorContext();
        ctx.SetWorld(World.CreateEmpty(WorldType.Editor, name: "Undo"), null);
        var wall = ctx.World.SpawnActor<WallActor>(new Transform(new Vector3(1, 0, 2)));
        wall.Name = "Wall";
        return (ctx, wall);
    }

    [Fact]
    public void PropertyEditUndoesAndRedoes()
    {
        var (ctx, wall) = Setup();
        int before = wall.TriangleCount;
        ctx.Undo.Record("Edit height", [wall], () =>
        {
            wall.Height = 5f;
            wall.Points.Add(new PathPoint(4, 4));
            wall.PostEditChange(null);
        });
        Assert.True(ctx.Undo.CanUndo);
        Assert.Equal("Edit height", ctx.Undo.UndoName);
        Assert.NotEqual(before, wall.TriangleCount);

        ctx.Undo.Undo();
        Assert.Equal(3f, wall.Height);
        Assert.Equal(2, wall.Points.Count);
        Assert.Equal(before, wall.TriangleCount);   // rebuilt

        ctx.Undo.Redo();
        Assert.Equal(5f, wall.Height);
        Assert.Equal(3, wall.Points.Count);
        Assert.Same(wall, ctx.World.FindActor(wall.Id));   // changed in place, never replaced
    }

    [Fact]
    public void MoveAndRenameUndo()
    {
        var (ctx, wall) = Setup();
        ctx.Undo.Record("Move", [wall], () =>
        {
            wall.ActorLocation = new Vector3(5, 1, -3);
            wall.Name = "Moved";
            wall.RerunConstruction();
        });
        ctx.Undo.Undo();
        Assert.Equal(new Vector3(1, 0, 2), wall.ActorLocation);
        Assert.Equal("Wall", wall.Name);
        Assert.Equal(1f, wall.Result.Bounds.Min.X, 3);   // geometry followed
    }

    [Fact]
    public void DeleteUndoBringsTheSameActorBack()
    {
        var (ctx, wall) = Setup();
        var id = wall.Id;
        wall.Height = 4f;
        ctx.Selection.Set(wall);
        ctx.Undo.Record("Delete", [wall], () =>
        {
            ctx.World.DestroyActor(wall);
            ctx.Selection.Clear();
        });
        Assert.Null(ctx.World.FindActor(id));
        ctx.Undo.Undo();
        var back = Assert.IsType<WallActor>(ctx.World.FindActor(id));
        Assert.Equal(4f, back.Height);
        Assert.Equal("Wall", back.Name);
        Assert.Same(back, ctx.Selection.Primary);   // the selection comes back too
        ctx.Undo.Redo();
        Assert.Null(ctx.World.FindActor(id));
    }

    [Fact]
    public void CreateUndoRemovesIt()
    {
        var (ctx, _) = Setup();
        ctx.Undo.Begin("Add stairs");
        var stairs = ctx.World.SpawnActor<StairsActor>(Transform.Identity);
        ctx.Undo.Created(stairs);
        ctx.Undo.End();
        var id = stairs.Id;
        ctx.Undo.Undo();
        Assert.Null(ctx.World.FindActor(id));
        ctx.Undo.Redo();
        Assert.IsType<StairsActor>(ctx.World.FindActor(id));
    }

    [Fact]
    public void NestedAndEmptyTransactions()
    {
        var (ctx, wall) = Setup();
        ctx.Undo.Begin("Outer");
        ctx.Undo.Begin("Inner");
        ctx.Undo.Modify(wall);
        wall.Thickness = 0.5f;
        ctx.Undo.End();
        Assert.False(ctx.Undo.CanUndo);   // still open
        ctx.Undo.End();
        Assert.Equal("Outer", ctx.Undo.UndoName);

        // Touching without changing records nothing.
        ctx.Undo.Record("Nothing", [wall], () => { });
        Assert.Equal("Outer", ctx.Undo.UndoName);
    }

    [Fact]
    public void DirtyFollowsTheSavePoint()
    {
        var (ctx, wall) = Setup();
        ctx.Undo.MarkSaved();
        Assert.False(ctx.Undo.Dirty);
        ctx.Undo.Record("Edit", [wall], () => wall.Height = 2f);
        Assert.True(ctx.Undo.Dirty);
        ctx.Undo.Undo();
        Assert.False(ctx.Undo.Dirty);
        ctx.Undo.Redo();
        ctx.Undo.Undo();
        ctx.Undo.Record("Other", [wall], () => wall.Height = 6f);
        Assert.True(ctx.Undo.Dirty);
    }

    [Fact]
    public void ListEditUsesTheEarlierSnapshot()
    {
        // The Details panel grows a list in place before opening the undo step: the snapshot it took first is used.
        var (ctx, wall) = Setup();
        string snapshot = LevelSerializer.ActorToJson(wall);
        wall.Points.Add(new PathPoint(8, 0));
        ctx.Undo.Begin("Add point");
        ctx.Undo.Modify(wall, snapshot);
        wall.PostEditChange(null);
        ctx.Undo.End();
        ctx.Undo.Undo();
        Assert.Equal(2, wall.Points.Count);
    }

    [Fact]
    public void SnapshotsCopyWithNewIds()
    {
        var (ctx, wall) = Setup();
        var node = System.Text.Json.Nodes.JsonNode.Parse(LevelSerializer.ActorToJson(wall))!.AsObject();
        node.Remove("id");
        var copy = Assert.Single(LevelSerializer.SpawnFromJson(ctx.World, [node.ToJsonString()]));
        Assert.NotEqual(wall.Id, copy.Id);
        Assert.NotEqual(wall.Name, copy.Name);
        Assert.Equal(wall.ActorLocation, copy.ActorLocation);
        Assert.Equal(wall.TriangleCount, ((WallActor)copy).TriangleCount);
    }
}
