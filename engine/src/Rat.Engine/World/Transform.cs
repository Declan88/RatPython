using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

// Conventions (same as glTF and the renderer): right-handed, +Y up, actors face -Z, +X is right. Meters.

/// <summary>Location, rotation and scale (Unreal's FTransform). <c>a * b</c> applies <c>a</c> first, then <c>b</c>
/// (a child's relative transform times its parent's world transform gives the child's world transform).</summary>
[RatStruct]
public partial struct Transform : IEquatable<Transform>
{
    [Property] public Vector3 Location;
    [Property] public Quaternion Rotation;
    [Property] public Vector3 Scale;

    public Transform()
    {
        Location = Vector3.Zero;
        Rotation = Quaternion.Identity;
        Scale = Vector3.One;
    }

    public Transform(Vector3 location) : this(location, Quaternion.Identity, Vector3.One) { }
    public Transform(Vector3 location, Quaternion rotation) : this(location, rotation, Vector3.One) { }

    public Transform(Vector3 location, Quaternion rotation, Vector3 scale)
    {
        Location = location;
        Rotation = rotation;
        Scale = scale;
    }

    public static Transform Identity => new();

    public readonly Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public readonly Vector3 Right => Vector3.Transform(Vector3.UnitX, Rotation);
    public readonly Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);

    /// <summary>Row-vector matrix (System.Numerics convention): scale, then rotate, then translate.</summary>
    public readonly Matrix4x4 ToMatrix() =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Location);

    public readonly Vector3 TransformPosition(Vector3 p) => Location + Vector3.Transform(p * Scale, Rotation);
    public readonly Vector3 TransformVector(Vector3 v) => Vector3.Transform(v * Scale, Rotation);
    public readonly Vector3 TransformDirection(Vector3 d) => Vector3.Transform(d, Rotation);
    public readonly Vector3 InverseTransformPosition(Vector3 p) => SafeDivide(Vector3.Transform(p - Location, Quaternion.Conjugate(Rotation)), Scale);
    public readonly Vector3 InverseTransformDirection(Vector3 d) => Vector3.Transform(d, Quaternion.Conjugate(Rotation));

    public static Transform operator *(Transform a, Transform b) =>
        new(b.TransformPosition(a.Location), Quaternion.Normalize(Quaternion.Concatenate(a.Rotation, b.Rotation)), a.Scale * b.Scale);

    public readonly Transform Inverse()
    {
        var invRot = Quaternion.Conjugate(Rotation);
        var invScale = SafeDivide(Vector3.One, Scale);
        return new Transform(-Vector3.Transform(Location, invRot) * invScale, invRot, invScale);
    }

    /// <summary>This (world) transform expressed relative to <paramref name="parent"/>: <c>result * parent == this</c>.</summary>
    public readonly Transform GetRelativeTo(Transform parent)
    {
        var invRot = Quaternion.Conjugate(parent.Rotation);
        return new Transform(parent.InverseTransformPosition(Location),
            Quaternion.Normalize(Quaternion.Concatenate(Rotation, invRot)), SafeDivide(Scale, parent.Scale));
    }

    static Vector3 SafeDivide(Vector3 a, Vector3 b) =>
        new(b.X != 0 ? a.X / b.X : 0, b.Y != 0 ? a.Y / b.Y : 0, b.Z != 0 ? a.Z / b.Z : 0);

    public readonly bool Equals(Transform o) => Location == o.Location && Rotation == o.Rotation && Scale == o.Scale;
    public override readonly bool Equals(object obj) => obj is Transform t && Equals(t);
    public override readonly int GetHashCode() => HashCode.Combine(Location, Rotation, Scale);
    public static bool operator ==(Transform a, Transform b) => a.Equals(b);
    public static bool operator !=(Transform a, Transform b) => !a.Equals(b);

    public readonly bool NearlyEquals(Transform o, float tolerance = 1e-4f) =>
        Vector3.Distance(Location, o.Location) <= tolerance
        && MathF.Abs(MathF.Abs(Quaternion.Dot(Rotation, o.Rotation)) - 1f) <= tolerance
        && Vector3.Distance(Scale, o.Scale) <= tolerance;

    public override readonly string ToString() => $"(loc {Location}, rot {Rotator.FromQuaternion(Rotation)}, scale {Scale})";
}

/// <summary>
/// Pitch/yaw/roll in degrees (Unreal's FRotator), used for control rotation and editor display. Yaw turns about +Y
/// (positive = counter-clockwise seen from above, so yaw 90 faces -X), pitch about +X (positive = look up),
/// roll about the forward axis.
/// </summary>
[RatStruct]
public partial struct Rotator : IEquatable<Rotator>
{
    [Property] public float Pitch;
    [Property] public float Yaw;
    [Property] public float Roll;

    public Rotator(float pitch, float yaw, float roll)
    {
        Pitch = pitch;
        Yaw = yaw;
        Roll = roll;
    }

    public static Rotator Zero => default;

    const float Deg = MathF.PI / 180f;

    public readonly Quaternion ToQuaternion() => Quaternion.CreateFromYawPitchRoll(Yaw * Deg, Pitch * Deg, Roll * Deg);
    public readonly Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, ToQuaternion());
    /// <summary>Only the yaw part (for movement directions and pawns that stay upright).</summary>
    public readonly Rotator YawOnly => new(0, Yaw, 0);

    public static Rotator FromQuaternion(Quaternion q)
    {
        // Inverse of CreateFromYawPitchRoll (Y-X-Z order).
        float sinPitch = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinPitch) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinPitch) : MathF.Asin(sinPitch);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Rotator(pitch / Deg, yaw / Deg, roll / Deg);
    }

    /// <summary>Wraps an angle into (-180, 180].</summary>
    public static float NormalizeAxis(float degrees)
    {
        degrees %= 360f;
        if (degrees > 180f) degrees -= 360f;
        else if (degrees <= -180f) degrees += 360f;
        return degrees;
    }

    public readonly Rotator Normalized => new(NormalizeAxis(Pitch), NormalizeAxis(Yaw), NormalizeAxis(Roll));

    public static Rotator operator +(Rotator a, Rotator b) => new(a.Pitch + b.Pitch, a.Yaw + b.Yaw, a.Roll + b.Roll);
    public static Rotator operator -(Rotator a, Rotator b) => new(a.Pitch - b.Pitch, a.Yaw - b.Yaw, a.Roll - b.Roll);
    public readonly bool Equals(Rotator o) => Pitch == o.Pitch && Yaw == o.Yaw && Roll == o.Roll;
    public override readonly bool Equals(object obj) => obj is Rotator r && Equals(r);
    public override readonly int GetHashCode() => HashCode.Combine(Pitch, Yaw, Roll);
    public static bool operator ==(Rotator a, Rotator b) => a.Equals(b);
    public static bool operator !=(Rotator a, Rotator b) => !a.Equals(b);
    public override readonly string ToString() => $"(P {Pitch:0.##}, Y {Yaw:0.##}, R {Roll:0.##})";
}

/// <summary>How a component may move (Unreal's EComponentMobility).</summary>
public enum Mobility
{
    /// <summary>Never moves: lightmapped, batched, baked into the static shadow map.</summary>
    Static,
    /// <summary>Lights only: fixed position, baked contribution, still shadows movers in real time.</summary>
    Stationary,
    /// <summary>Moves at runtime: lit and shadowed in real time.</summary>
    Movable,
}

public enum AttachmentRule
{
    /// <summary>Keep the relative transform (the component jumps to the same offset from its new parent).</summary>
    KeepRelative,
    /// <summary>Keep the world transform (the relative transform is recomputed).</summary>
    KeepWorld,
    /// <summary>Snap onto the parent/socket (relative transform becomes identity).</summary>
    SnapToTarget,
}
