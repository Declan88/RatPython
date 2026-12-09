using System.Numerics;
using Rat.Assets;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// A weapon's models (weapons_base.py's "models" and "animations" sections): the first-person arms and gun with their
/// sway, the world model held in the rat's hand, and the body pose for holding it. Read by <see cref="RatViewModel"/>
/// and <see cref="RatPlayerModel"/>.
/// </summary>
public partial class RatWeapon
{
    /// <summary>Vertical field of view (degrees) every viewmodel was posed at; the world's is wider.</summary>
    public const float DefaultViewmodelFov = 45f;

    // ---- first person
    /// <summary>The glb holding the arms (and normally the gun as a second rig).</summary>
    [Property(Category = "Viewmodel")] public string ViewmodelModel;
    [Property(Category = "Viewmodel", Min = 0)] public int ViewmodelArmsSkin;
    /// <summary>The gun from a separate file (null: <see cref="ViewmodelModel"/>). Its rig shares the arms' joint
    /// names, so one clip plays on both.</summary>
    [Property(Category = "Viewmodel")] public string ViewmodelGunModel;
    [Property(Category = "Viewmodel", Min = 0)] public int ViewmodelGunSkin = 1;
    /// <summary>The gun's mesh nodes in that file (null: every mesh on its rig), leaving out arms or leftover meshes.</summary>
    [Property(Category = "Viewmodel")] public List<string> ViewmodelGunNodes;
    /// <summary>The gun's alpha modes by material, and by node ahead of that (null keeps the authored mode).</summary>
    [Property(Category = "Viewmodel")] public Dictionary<string, AlphaModeKind> ViewmodelAlphaModes;
    [Property(Category = "Viewmodel")] public Dictionary<string, AlphaModeKind?> ViewmodelNodeAlphaModes;
    /// <summary>States that play once and drop back to idle (shoot, reload, draw...).</summary>
    [Property(Category = "Viewmodel")] public List<string> ViewmodelOneShotStates = ["shoot", "reload", "draw", "rack"];
    /// <summary>The first-person gun's bone at the barrel's end, and where the muzzle is in its frame.</summary>
    [Property(Category = "Viewmodel")] public string ViewmodelMuzzleBone;
    [Property(Category = "Viewmodel")] public Vector3 ViewmodelMuzzleOffset;
    /// <summary>Shifts the arms and gun in camera space (metres; +X right, +Y up, -Z forward).</summary>
    [Property(Category = "Viewmodel")] public Vector3 ViewmodelOffset;
    /// <summary>Horizontal field of view the viewmodel was authored at (Blender's camera); 0 for the default
    /// vertical <see cref="DefaultViewmodelFov"/>.</summary>
    [Property(Category = "Viewmodel", Min = 0)] public float ViewmodelFov;

    // Mouse-look sway: the gun lags behind a turn, then settles. Pivot in camera space; gain is degrees of lag per
    // degree turned (yaw, pitch), max clamps it, decay is how fast it settles (per second).
    [Property(Category = "Viewmodel Sway")] public Vector3 SwayPivot = new(0, -0.08f, -0.35f);
    [Property(Category = "Viewmodel Sway")] public Vector2 SwayGain = new(0.03f, 0.054f);
    [Property(Category = "Viewmodel Sway")] public Vector2 SwayMax = new(4f, 7f);
    [Property(Category = "Viewmodel Sway", Min = 0)] public float SwayDecay = 3f;

    // ---- third person
    /// <summary>The gun others see in the rat's hand.</summary>
    [Property(Category = "World Model")] public string WorldModel;
    [Property(Category = "World Model")] public List<string> WorldModelNodes;
    [Property(Category = "World Model")] public Dictionary<string, AlphaModeKind> WorldModelAlphaModes;
    [Property(Category = "World Model")] public Dictionary<string, AlphaModeKind?> WorldModelNodeAlphaModes;
    /// <summary>The rat's joint holding it, and its placement in that joint's frame (metres, euler degrees XYZ).</summary>
    [Property(Category = "World Model")] public string WorldModelBone = "ValveBiped.Bip01_R_Hand";
    [Property(Category = "World Model")] public Vector3 WorldModelPosition;
    [Property(Category = "World Model")] public Vector3 WorldModelRotation;
    [Property(Category = "World Model", Min = 0.001)] public float WorldModelScale = 1f;
    [Property(Category = "World Model")] public string WorldModelMuzzleBone;
    /// <summary>Metres from the camera past which the world model isn't drawn.</summary>
    [Property(Category = "World Model", Min = 0)] public float WorldModelMaxDrawDistance = 30f;

    // ---- the body's pose
    /// <summary>The rat's upper-body pose for holding this weapon, by state (idle; a state without one keeps idle's).</summary>
    [Property(Category = "Player Pose")] public Dictionary<string, WeaponClip> PlayerAnimations = new();
    /// <summary>Corrections to the hold pose per joint, component-space euler degrees (XYZ).</summary>
    [Property(Category = "Player Pose")] public Dictionary<string, Vector3> PlayerUpperRotation = new();
    /// <summary>Extra corrections while moving faster than <see cref="PlayerMovingSpeed"/> (the pose doesn't follow
    /// the running legs' twist).</summary>
    [Property(Category = "Player Pose")] public Dictionary<string, Vector3> PlayerMovingRotation = new();
    [Property(Category = "Player Pose", Min = 0)] public float PlayerMovingSpeed = 1f;

    /// <summary>The viewmodel's vertical FOV for a screen of <paramref name="aspect"/>, narrowed with the camera when it
    /// zooms in (<paramref name="cameraFov"/> under <paramref name="baseFov"/>) by the same tangent ratio.</summary>
    public float ViewmodelFovY(float aspect, float cameraFov, float baseFov)
    {
        static float Tan(float degrees) => MathF.Tan(degrees * MathF.PI / 360f);
        float tanHalf = ViewmodelFov <= 0 ? Tan(DefaultViewmodelFov) : Tan(ViewmodelFov) / aspect;
        tanHalf *= Tan(cameraFov) / Tan(baseFov);
        return 2f * MathF.Atan(tanHalf) * 180f / MathF.PI;
    }

    /// <summary>The model for the first-person gun (its own file, or the arms' file).</summary>
    public string ViewmodelGunPath => ViewmodelGunModel ?? ViewmodelModel;
}
