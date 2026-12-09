using System.Numerics;
using Rat.Core;

namespace Rat.Graphics;

/// <summary>Yaw/pitch FPS camera (port of Modules/Camera/camera.py). Yaw -90 looks down -Z.</summary>
public sealed class Camera
{
    public Vector3 Position;
    public float Yaw = -90f, Pitch;
    public Vector3 Front = -Vector3.UnitZ;
    public Vector3 Up = Vector3.UnitY;
    public float Fov = 45f;   // vertical, degrees
    public float Aspect = 16f / 9f;
    public float Near = 0.1f, Far = 400f;
    public float Sensitivity = 0.1f;

    public Camera(Vector3 position = default) => Position = position;

    /// <summary>Above 0: an orthographic view (parallel lines of sight, no perspective) this many metres tall.</summary>
    public float OrthoHeight;
    public bool Orthographic => OrthoHeight > 0f;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Position + Front, Up);
    public Matrix4x4 Projection => Orthographic ? MathUtil.OrthoReversed(OrthoHeight, Aspect, Near, Far) : PerspectiveProjection;
    /// <summary>The perspective projection even when orthographic (the sky's directions).</summary>
    public Matrix4x4 PerspectiveProjection => MathUtil.Perspective(MathUtil.Radians(Fov), Aspect, Near, Far);
    public Matrix4x4 ViewProjection => View * Projection;

    public Vector3 FlatForward
    {
        get
        {
            var f = new Vector3(Front.X, 0f, Front.Z);
            float l = f.Length();
            return l > 1e-6f ? f / l : -Vector3.UnitZ;
        }
    }

    public Vector3 FlatRight => Vector3.Normalize(Vector3.Cross(FlatForward, Up));
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Front, Up));

    /// <summary>Mouse motion in pixels (screen y grows downward).</summary>
    public void ProcessMouse(float dx, float dy) => Rotate(dx * Sensitivity, -dy * Sensitivity);

    public void Rotate(float yawDegrees, float pitchDegrees)
    {
        Yaw += yawDegrees;
        Pitch = Math.Clamp(Pitch + pitchDegrees, -89f, 89f);
        UpdateVectors();
    }

    public void UpdateVectors()
    {
        float y = MathUtil.Radians(Yaw), p = MathUtil.Radians(Pitch);
        Front = Vector3.Normalize(new Vector3(MathF.Cos(y) * MathF.Cos(p), MathF.Sin(p), MathF.Sin(y) * MathF.Cos(p)));
    }

    /// <summary>World point → window pixels (top-left origin); null if behind the camera.</summary>
    public Vector2? WorldToScreen(Vector3 world, int width, int height)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), ViewProjection);
        if (clip.W <= 1e-4f) return null;
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        return new Vector2((ndc.X * 0.5f + 0.5f) * width, (1f - (ndc.Y * 0.5f + 0.5f)) * height);
    }
}

/// <summary>Six planes from a view-projection matrix; AABB test against them.</summary>
public struct Frustum
{
    private Vector4 _p0, _p1, _p2, _p3, _p4, _p5;

    public Frustum(in Matrix4x4 m)
    {
        // Row-vector matrices: clip = v * M, so plane rows come from the matrix columns.
        var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c3 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        // Clip depth is 0..w (reversed or not, the two depth planes are z >= 0 and z <= w).
        _p0 = Norm(c4 + c1); _p1 = Norm(c4 - c1);
        _p2 = Norm(c4 + c2); _p3 = Norm(c4 - c2);
        _p4 = Norm(c3); _p5 = Norm(c4 - c3);
    }

    private static Vector4 Norm(Vector4 p) => p / new Vector3(p.X, p.Y, p.Z).Length();

    private static bool Outside(in Vector4 p, in Aabb b)
    {
        var v = new Vector3(p.X >= 0 ? b.Max.X : b.Min.X, p.Y >= 0 ? b.Max.Y : b.Min.Y, p.Z >= 0 ? b.Max.Z : b.Min.Z);
        return p.X * v.X + p.Y * v.Y + p.Z * v.Z + p.W < 0f;
    }

    public readonly bool Intersects(in Aabb b) =>
        !(Outside(_p0, b) || Outside(_p1, b) || Outside(_p2, b) || Outside(_p3, b) || Outside(_p4, b) || Outside(_p5, b));

    public readonly bool IntersectsSphere(Vector3 c, float r)
    {
        static float D(in Vector4 p, Vector3 c) => p.X * c.X + p.Y * c.Y + p.Z * c.Z + p.W;
        return D(_p0, c) >= -r && D(_p1, c) >= -r && D(_p2, c) >= -r && D(_p3, c) >= -r && D(_p4, c) >= -r && D(_p5, c) >= -r;
    }
}
