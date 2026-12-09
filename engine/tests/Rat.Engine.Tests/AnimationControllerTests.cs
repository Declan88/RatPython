using System.Numerics;
using Rat.Animation;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>The animation layers on a two-joint arm: a root and a child one metre up it.</summary>
public class AnimationControllerTests
{
    static Skeleton Arm()
    {
        var s = new Skeleton
        {
            Joints =
            [
                new Joint { Name = "root", Bind = JointPose.Identity, InverseBind = Matrix4x4.Identity },
                new Joint { Name = "tip", Parent = 0, Bind = JointPose.Identity with { T = Vector3.UnitY }, InverseBind = Matrix4x4.CreateTranslation(-Vector3.UnitY) },
            ],
        };
        return s;
    }

    /// <summary>A clip turning <paramref name="joint"/> about Z from 0 to <paramref name="degrees"/> over a second.</summary>
    static AnimationClip Turn(string name, int joint, float degrees, float seconds = 1f, int joints = 2)
    {
        var c = new AnimationClip(name, joints) { Duration = seconds };
        c.Rotation[joint] = new Track<Quaternion>
        {
            Times = [0, seconds],
            Values = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * MathF.PI / 180f)],
        };
        return c;
    }

    static float AngleZ(Quaternion q) => 2f * MathF.Atan2(q.Z, q.W) * 180f / MathF.PI;

    [Fact]
    public void OneShotHoldsItsLastFrameAndReportsFinished()
    {
        var a = new AnimationController(Arm());
        a.Play(Turn("raise", 0, 90), blend: 0, loop: false);
        a.Update(0.5f);
        Assert.False(a.Base.IsFinished);
        Assert.Equal(45, AngleZ(a.LastPose[0].R), 1);
        a.Update(2f);
        Assert.True(a.Base.IsFinished);
        Assert.Equal(90, AngleZ(a.LastPose[0].R), 1);
    }

    [Fact]
    public void BlendSharesOnePhaseAtTheHeaviestClipsPace()
    {
        var a = new AnimationController(Arm());
        var walk = Turn("walk", 0, 40, seconds: 1f);
        var run = Turn("run", 0, 80, seconds: 2f);
        a.Base.SetBlend([(walk, 0.75f), (run, 0.25f)], restart: true);
        a.Update(0.5f);   // walk dominates: half way through both
        Assert.Equal(0.75f * 20 + 0.25f * 40, AngleZ(a.LastPose[0].R), 1);
    }

    [Fact]
    public void TransitionFadesFromThePoseOnScreen()
    {
        var a = new AnimationController(Arm());
        a.Play(Turn("up", 0, 90, seconds: 0.001f), blend: 0, loop: false);
        a.Update(0.01f);
        Assert.Equal(90, AngleZ(a.LastPose[0].R), 1);
        a.Play(Turn("down", 0, 0), blend: 0.2f, loop: false);
        a.Update(0.1f);   // half way from 90 to 0
        Assert.Equal(45, AngleZ(a.LastPose[0].R), 2);
        a.Update(0.2f);
        Assert.Equal(0, AngleZ(a.LastPose[0].R), 1);
    }

    [Fact]
    public void ComponentSpaceOverrideKeepsTheChildsFacingWhateverItsParentDoes()
    {
        var a = new AnimationController(Arm());
        a.Play(Turn("lean", 0, 30, seconds: 0.001f), blend: 0, loop: false);   // the base turns the root 30
        a.Override.Play(Turn("hold", 1, 0, seconds: 0.001f), loop: false);     // the pose: everything level
        a.OverrideWeights = [0, 1];
        a.OverrideInComponentSpace = true;
        a.Update(0.01f);
        Assert.Equal(30, AngleZ(a.LastPose[0].R), 1);
        Assert.Equal(-30, AngleZ(a.LastPose[1].R), 1);   // the tip undoes its parent's lean: level in the model
        a.OverrideInComponentSpace = false;
        a.Update(0.01f);
        Assert.Equal(0, AngleZ(a.LastPose[1].R), 1);     // in local space it just copies the pose's 0
    }

    [Fact]
    public void RotationOffsetsTurnAboutTheModelsAxesThroughAScaledRoot()
    {
        var s = Arm();
        // An armature turned 90 degrees about Y and scaled (a unit conversion, as rat.glb's 0.024).
        s.RootTransform = Matrix4x4.CreateScale(0.024f) * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var a = new AnimationController(s);
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        a.RotationOffsets[1] = tilt;
        a.Update(0);
        // The tip's model rotation is the root's turn then the offset, in model space.
        Matrix4x4.Decompose(a.JointModelMatrix(1), out _, out var tipRotation, out _);
        var expected = tilt * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assert.True(MathF.Abs(Quaternion.Dot(tipRotation, expected)) > 0.9999f);
    }
}
