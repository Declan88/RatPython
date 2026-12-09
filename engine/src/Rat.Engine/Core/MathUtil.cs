using System.Numerics;
using System.Runtime.CompilerServices;

namespace Rat.Core;

/// <summary>
/// Math conventions on top of System.Numerics, matching the SDL GPU renderer.
///
/// System.Numerics uses row vectors (v' = v * M). A Matrix4x4 stored in memory row-major and read by HLSL as
/// column_major is exactly the transposed, column-vector matrix the shaders expect, so matrices upload as they are
/// and shaders write <c>mul(M, v)</c>. In C# the same chain composes left to right: <c>model * view * proj</c>.
///
/// Clip space is SDL's (Direct3D/Vulkan/Metal): depth 0..1. Camera projections use REVERSED Z (near plane at 1,
/// far at 0) for even depth precision; shadow and light projections use plain 0..1.
/// </summary>
public static class MathUtil
{
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Radians(float degrees) => degrees * Deg2Rad;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Degrees(float radians) => radians * Rad2Deg;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothStep(float t)
    {
        t = Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Reversed-Z perspective: depth 1 at <paramref name="near"/>, 0 at <paramref name="far"/>. Clear depth to
    /// 0 and test GREATER_OR_EQUAL. View depth from a stored value d: near * far / (d * (far - near) + near).</summary>
    public static Matrix4x4 Perspective(float fovYRadians, float aspect, float near, float far)
    {
        float f = 1f / MathF.Tan(fovYRadians * 0.5f);
        return new Matrix4x4
        {
            M11 = f / aspect,
            M22 = f,
            M33 = near / (far - near),
            M34 = -1f,
            M43 = near * far / (far - near),
        };
    }

    /// <summary>Reversed-Z orthographic, like <see cref="Perspective"/>: depth 1 at <paramref name="near"/>, 0 at
    /// <paramref name="far"/>, <paramref name="height"/> metres seen top to bottom.</summary>
    public static Matrix4x4 OrthoReversed(float height, float aspect, float near, float far) => new()
    {
        M11 = 2f / (height * aspect),
        M22 = 2f / height,
        M33 = 1f / (far - near),
        M43 = far / (far - near),
        M44 = 1f,
    };

    /// <summary>Plain perspective with depth 0 at <paramref name="near"/> and 1 at <paramref name="far"/> (light views).</summary>
    public static Matrix4x4 PerspectiveForward(float fovYRadians, float aspect, float near, float far) =>
        Matrix4x4.CreatePerspectiveFieldOfView(fovYRadians, aspect, near, far);

    /// <summary>Orthographic projection with depth 0 at <paramref name="near"/> and 1 at <paramref name="far"/>
    /// (distances along -Z, like glm.ortho).</summary>
    public static Matrix4x4 Ortho(float left, float right, float bottom, float top, float near, float far) =>
        Matrix4x4.CreateOrthographicOffCenter(left, right, bottom, top, near, far);

    /// <summary>glm.lookAt (right-handed). Matrix4x4.CreateLookAt is the same matrix; kept for symmetry.</summary>
    public static Matrix4x4 LookAt(Vector3 eye, Vector3 target, Vector3 up) => Matrix4x4.CreateLookAt(eye, target, up);

    /// <summary>Transforms a point (w = 1) including the perspective divide.</summary>
    public static Vector3 TransformPoint(in Matrix4x4 m, Vector3 p)
    {
        var v = Vector4.Transform(new Vector4(p, 1f), m);
        return new Vector3(v.X, v.Y, v.Z) / (MathF.Abs(v.W) > 1e-12f ? v.W : 1f);
    }

    public static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
    {
        float len = v.Length();
        return len > 1e-8f ? v / len : fallback;
    }

    /// <summary>
    /// Euler angles in RADIANS to a quaternion, matching the Python scenes' model matrix
    /// T * rotate(x) * rotate(y) * rotate(z) * S (column vectors: z applied first, then y, then x).
    /// Hamilton product a * b rotates by b first, so that is qx * qy * qz.
    /// </summary>
    public static Quaternion Euler(Vector3 radians)
    {
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, radians.X);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians.Y);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, radians.Z);
        return Quaternion.Normalize(qx * qy * qz);
    }

    public static Quaternion EulerDegrees(Vector3 degrees) => Euler(degrees * Deg2Rad);

    public static Matrix4x4 Trs(Vector3 t, Quaternion r, Vector3 s)
        => Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);

    /// <summary>Decomposes, returning identity parts if the matrix is degenerate.</summary>
    public static void Decompose(in Matrix4x4 m, out Vector3 t, out Quaternion r, out Vector3 s)
    {
        if (!Matrix4x4.Decompose(m, out s, out r, out t))
        {
            t = m.Translation;
            r = Quaternion.Identity;
            s = Vector3.One;
        }
    }

    public static float WrapDegrees(float a)
    {
        a %= 360f;
        if (a > 180f) a -= 360f;
        else if (a < -180f) a += 360f;
        return a;
    }

    /// <summary>Normalized-lerp between quaternions along the shortest arc.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        if (Quaternion.Dot(a, b) < 0f) b = -b;
        return Quaternion.Normalize(new Quaternion(
            a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t));
    }

    public static Vector3 ToVector3(this Vector4 v) => new(v.X, v.Y, v.Z);
}

/// <summary>Axis-aligned bounding box.</summary>
public struct Aabb
{
    public Vector3 Min, Max;

    public Aabb(Vector3 min, Vector3 max) { Min = min; Max = max; }

    public static Aabb Empty => new(new Vector3(float.MaxValue), new Vector3(float.MinValue));
    public readonly bool IsValid => Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;
    public readonly Vector3 Center => (Min + Max) * 0.5f;
    public readonly Vector3 Extents => (Max - Min) * 0.5f;

    public void Include(Vector3 p)
    {
        Min = Vector3.Min(Min, p);
        Max = Vector3.Max(Max, p);
    }

    public void Include(in Aabb b)
    {
        if (!b.IsValid) return;
        Min = Vector3.Min(Min, b.Min);
        Max = Vector3.Max(Max, b.Max);
    }

    /// <summary>The box of this box's 8 corners after <paramref name="m"/>.</summary>
    public readonly Aabb Transformed(in Matrix4x4 m)
    {
        if (!IsValid) return this;
        // Arvo's method: centre + |M| * extents.
        var c = Vector3.Transform(Center, m);
        var e = Extents;
        var x = new Vector3(MathF.Abs(m.M11), MathF.Abs(m.M12), MathF.Abs(m.M13)) * e.X;
        var y = new Vector3(MathF.Abs(m.M21), MathF.Abs(m.M22), MathF.Abs(m.M23)) * e.Y;
        var z = new Vector3(MathF.Abs(m.M31), MathF.Abs(m.M32), MathF.Abs(m.M33)) * e.Z;
        var ext = x + y + z;
        return new Aabb(c - ext, c + ext);
    }

    public readonly bool Contains(Vector3 p) =>
        p.X >= Min.X && p.Y >= Min.Y && p.Z >= Min.Z && p.X <= Max.X && p.Y <= Max.Y && p.Z <= Max.Z;

    public readonly bool Intersects(in Aabb b) =>
        Min.X <= b.Max.X && Max.X >= b.Min.X && Min.Y <= b.Max.Y && Max.Y >= b.Min.Y && Min.Z <= b.Max.Z && Max.Z >= b.Min.Z;
}

/// <summary>Deterministic, allocation-free PRNG (xorshift128+), shared by particles, spread and gibs.</summary>
public sealed class FastRandom
{
    private ulong _s0, _s1;

    public FastRandom(ulong seed = 0x9E3779B97F4A7C15UL)
    {
        _s0 = seed ^ 0xD1B54A32D192ED03UL;
        _s1 = (seed << 1) | 1UL;
        for (int i = 0; i < 8; i++) NextULong();
    }

    public static readonly FastRandom Shared = new((ulong)Environment.TickCount64);

    public ulong NextULong()
    {
        ulong s1 = _s0, s0 = _s1;
        _s0 = s0;
        s1 ^= s1 << 23;
        _s1 = s1 ^ s0 ^ (s1 >> 17) ^ (s0 >> 26);
        return _s1 + s0;
    }

    /// <summary>[0, 1)</summary>
    public float NextFloat() => (NextULong() >> 40) * (1f / (1UL << 24));
    public float Range(float lo, float hi) => lo + (hi - lo) * NextFloat();
    public int Range(int lo, int hiExclusive) => lo + (int)(NextULong() % (ulong)Math.Max(1, hiExclusive - lo));

    public Vector3 InsideUnitSphere()
    {
        while (true)
        {
            var v = new Vector3(Range(-1f, 1f), Range(-1f, 1f), Range(-1f, 1f));
            if (v.LengthSquared() <= 1f) return v;
        }
    }

    public Vector3 OnUnitSphere() => MathUtil.SafeNormalize(InsideUnitSphere(), Vector3.UnitY);
}
