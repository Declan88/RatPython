using System.Numerics;
using Rat.Graphics;

namespace Rat.Editor;

/// <summary>
/// The viewport's camera, moved like Unreal's: hold the right mouse button to look and fly (WASD, Q/E down/up, the
/// wheel changes speed), drag the middle button to pan, the wheel alone to dolly, Alt + left drag to orbit round
/// what's selected, F to frame the selection.
/// </summary>
public sealed class EditorCamera
{
    public readonly Camera View = new() { Fov = 55f, Near = 0.05f, Far = 2000f, Sensitivity = 0.15f };
    /// <summary>The point orbiting turns round (the selection, or what was last framed).</summary>
    public Vector3 Pivot;

    public Vector3 Position
    {
        get => View.Position;
        set => View.Position = value;
    }

    public Vector3 Forward => View.Front;
    public Vector3 Right => View.Right;
    public Vector3 Up => Vector3.Normalize(Vector3.Cross(View.Right, View.Front));

    public EditorCamera()
    {
        View.Position = new Vector3(0, 8, 18);
        View.Yaw = -90f;
        View.Pitch = -25f;
        View.UpdateVectors();
        Pivot = Vector3.Zero;
    }

    /// <summary>Points the camera from <paramref name="from"/> at <paramref name="target"/>.</summary>
    public void LookAt(Vector3 from, Vector3 target)
    {
        var d = target - from;
        if (d.LengthSquared() < 1e-8f) return;
        d = Vector3.Normalize(d);
        View.Position = from;
        View.Yaw = MathF.Atan2(d.Z, d.X) * 180f / MathF.PI;
        View.Pitch = Math.Clamp(MathF.Asin(Math.Clamp(d.Y, -1f, 1f)) * 180f / MathF.PI, -89f, 89f);
        View.UpdateVectors();
        Pivot = target;
    }

    public void Look(float dx, float dy) => View.ProcessMouse(dx, dy);

    /// <summary>Flies along the view: <paramref name="move"/> is (right, up, forward) in -1..1.</summary>
    public void Fly(Vector3 move, float speed, float dt)
    {
        if (move == Vector3.Zero) return;
        var delta = (Right * move.X + Vector3.UnitY * move.Y + Forward * move.Z) * speed * dt;
        View.Position += delta;
        Pivot += delta;
    }

    /// <summary>Moves sideways and up with the view (a middle-button drag): <paramref name="metresPerPixel"/> at the
    /// pivot's distance keeps the point under the cursor under it.</summary>
    public void Pan(float dx, float dy, float metresPerPixel)
    {
        var delta = (-Right * dx + Up * dy) * metresPerPixel;
        View.Position += delta;
        Pivot += delta;
    }

    public void Dolly(float metres)
    {
        View.Position += Forward * metres;
    }

    /// <summary>Turns round <see cref="Pivot"/> (Alt + left drag).</summary>
    public void Orbit(float dx, float dy)
    {
        float distance = Vector3.Distance(View.Position, Pivot);
        if (distance < 0.01f) distance = 5f;
        View.Rotate(dx * View.Sensitivity, -dy * View.Sensitivity);
        View.Position = Pivot - View.Front * distance;
    }

    /// <summary>Frames a box: looks at its centre from far enough back to see all of it.</summary>
    public void Frame(Vector3 min, Vector3 max)
    {
        var centre = (min + max) * 0.5f;
        float radius = MathF.Max(0.5f, Vector3.Distance(min, max) * 0.5f);
        float distance = radius / MathF.Sin(View.Fov * MathF.PI / 360f) * 1.1f;
        View.Position = centre - View.Front * distance;
        Pivot = centre;
    }

    /// <summary>Metres per pixel at a distance, for a viewport <paramref name="height"/> pixels tall.</summary>
    public float MetresPerPixel(float distance, float height) =>
        (View.Orthographic ? View.OrthoHeight : 2f * distance * MathF.Tan(View.Fov * MathF.PI / 360f)) / MathF.Max(1f, height);

    /// <summary>The world ray through a viewport pixel (top-left origin).</summary>
    public (Vector3 origin, Vector3 direction) Ray(Vector2 pixel, Vector2 size)
    {
        float aspect = size.X / MathF.Max(1f, size.Y);
        float sx = pixel.X / size.X * 2f - 1f, sy = 1f - pixel.Y / size.Y * 2f;
        if (View.Orthographic)   // parallel rays, from across the view
            return (View.Position + (Right * sx * aspect + Up * sy) * (View.OrthoHeight * 0.5f), Forward);
        float t = MathF.Tan(View.Fov * MathF.PI / 360f);
        float x = sx * t * aspect;
        float y = sy * t;
        var dir = Vector3.Normalize(Forward + Right * x + Up * y);
        return (View.Position, dir);
    }

    /// <summary>A world point in viewport pixels, or null behind the camera.</summary>
    public Vector2? Project(Vector3 world, Vector2 size)
    {
        View.Aspect = size.X / MathF.Max(1f, size.Y);
        return View.WorldToScreen(world, (int)size.X, (int)size.Y) is { } p ? p : null;
    }
}
