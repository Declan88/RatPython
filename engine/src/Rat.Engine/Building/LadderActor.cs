using System.Numerics;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Building;

/// <summary>
/// A ladder standing on the actor's origin, climbed from its front (+Z side). The engine builds the rails and rungs;
/// what climbing means is the game's: it sets <see cref="MakeClimbVolume"/> to spawn its own climbable volume, which
/// the ladder then owns (rebuilt with it, never saved). Not solid by default, like Source's ladders.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Ladder")]
public partial class LadderActor : BuilderActor
{
    [Property(Category = "Ladder", Min = 0.3)] public float Height = 3f;
    /// <summary>Between the rails' centres.</summary>
    [Property(Category = "Ladder", Min = 0.2)] public float Width = 0.5f;
    [Property(Category = "Ladder", Min = 0.1)] public float RungSpacing = 0.3f;
    [Property(Category = "Ladder", Min = 0.01)] public float RailSize = 0.05f;
    [Property(Category = "Ladder", Min = 0.005)] public float RungRadius = 0.02f;
    /// <summary>How far the climbable space reaches out in front of the ladder.</summary>
    [Property(Category = "Ladder", Min = 0.05)] public float ClimbDepth = 0.3f;
    [Property(Category = "Materials")] public string Material = "";

    /// <summary>Set by the game: spawn a climbable volume for this ladder (world centre and rotation, half sizes; the
    /// thinnest horizontal half size is the climbing direction), through <see cref="SpawnHelper{T}"/>.</summary>
    public static Action<LadderActor, Transform, Vector3> MakeClimbVolume;

    public LadderActor()
    {
        Collision = false;
    }

    public int RungCount => Math.Max(0, (int)MathF.Floor((Height - 0.05f) / MathF.Max(0.05f, RungSpacing)));

    /// <summary>Spawns an actor owned by this ladder (for <see cref="MakeClimbVolume"/>).</summary>
    public T SpawnHelper<T>(Transform transform, string name = null) where T : Actor => SpawnGenerated<T>(transform, name);

    protected override void Build(MeshBuilder mesh)
    {
        float hw = Width * 0.5f, r = RailSize * 0.5f;
        foreach (float x in new[] { -hw, hw })
            mesh.Box(Material, new Vector3(x, Height * 0.5f, 0), new Vector3(r, Height * 0.5f, r * 1.4f), bottom: false);
        for (int i = 1; i <= RungCount; i++)
        {
            float y = i * RungSpacing;
            mesh.Cylinder(Material, new Vector3(-hw + r, y, 0), new Vector3(hw - r, y, 0), RungRadius, 8, caps: false);
        }
    }

    protected override void AfterBuild(Transform transform)
    {
        if (MakeClimbVolume == null || World == null) return;
        var local = new Vector3(0, Height * 0.5f, ClimbDepth * 0.5f);
        var centre = transform.TransformPosition(local);
        var half = new Vector3(Width * 0.5f + RailSize, Height * 0.5f, ClimbDepth * 0.5f) * Vector3.Abs(transform.Scale);
        MakeClimbVolume(this, new Transform(centre, transform.Rotation), half);
    }
}
