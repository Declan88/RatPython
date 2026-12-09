using System.Numerics;
using Rat.Framework;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// Names over other players' heads (nametags.py): a small dark pill with the name, drawn on the canvas at the head's
/// projected spot. A tag hides when its rat is dead or gone, farther than <see cref="MaxDistance"/>, behind the
/// camera, or behind a wall: that last is a real line trace from the camera to the head, so walls hide the tag
/// exactly as they hide the rat. Which tags show is worked out each tick (<see cref="Update"/>); drawing only
/// projects them.
/// </summary>
public sealed class NameTags
{
    public const float HeadHeight = 1.85f, MaxDistance = 40f, FontSize = 22, Padding = 6;
    static readonly Vector4 PillColor = Rgba.Of(8, 10, 18, 170);

    readonly List<(string Name, Vector3 Head)> _shown = new();

    /// <summary>The tags showing: name and the world point the pill sits on.</summary>
    public IReadOnlyList<(string Name, Vector3 Head)> Shown => _shown;

    /// <summary>The name a rat's tag shows: its own (the test dummy's), the player's, else "Player".</summary>
    public static string NameOf(RatCharacter rat) =>
        rat.NameTag is { Length: > 0 } tag ? tag
        : rat.PlayerState?.PlayerName is { Length: > 0 } name ? name : "Player";

    /// <summary>Picks the tags to show for a camera at <paramref name="eye"/> looking along
    /// <paramref name="forward"/>, for everyone but <paramref name="viewer"/> (whose own head it is).</summary>
    public void Update(World world, Vector3 eye, Vector3 forward, Actor viewer)
    {
        _shown.Clear();
        if (world == null) return;
        var physics = PhysicsScene.Of(world);
        foreach (var rat in world.GetActors<RatCharacter>())
        {
            if (rat == viewer || rat.IsDead || rat.IsPendingKill || rat.HiddenInGame) continue;
            var head = rat.ActorLocation + new Vector3(0, HeadHeight - RatCharacter.Height / 2f, 0);
            var to = head - eye;
            // The cheap checks first: only a tag in front and in range is worth a trace.
            if (Vector3.Dot(to, forward) <= 0.1f || to.LengthSquared() > MaxDistance * MaxDistance) continue;
            if (physics != null && !physics.LineOfSight(eye, head, CollisionChannels.WorldStatic | CollisionChannels.WorldDynamic, viewer)) continue;
            _shown.Add((NameOf(rat), head));
        }
    }

    public void Draw(Canvas canvas)
    {
        foreach (var (name, head) in _shown)
        {
            if (canvas.Project(head) is not { } p) continue;
            var text = canvas.MeasureText(name, FontSize);
            var pill = new UIRect(p.X - text.X / 2 - Padding, p.Y - text.Y - 2 * Padding, text.X + 2 * Padding, text.Y + 2 * Padding);
            canvas.DrawRect(pill, PillColor);
            canvas.DrawText(name, new Vector2(p.X, pill.Y + Padding), FontSize, Theme.Text, TextAlign.Center);
        }
    }
}
