using System.Numerics;
using Rat.Core;

namespace Rat.Animation;

/// <summary>Local joint transform.</summary>
public struct JointPose
{
    public Vector3 T;
    public Quaternion R;
    public Vector3 S;

    public static readonly JointPose Identity = new() { T = Vector3.Zero, R = Quaternion.Identity, S = Vector3.One };

    public readonly Matrix4x4 Matrix => MathUtil.Trs(T, R, S);

    public static JointPose Lerp(in JointPose a, in JointPose b, float w) => new()
    {
        T = Vector3.Lerp(a.T, b.T, w),
        R = MathUtil.Nlerp(a.R, b.R, w),
        S = Vector3.Lerp(a.S, b.S, w),
    };
}

public sealed class Joint
{
    public string Name;
    public int Parent = -1;
    public JointPose Bind;            // rest local transform
    public Matrix4x4 InverseBind;
}

/// <summary>A joint hierarchy (parents always before children) plus its animation clips.</summary>
public sealed class Skeleton
{
    public Joint[] Joints = [];
    /// <summary>World transform of whatever non-joint nodes sit above the root joint (an armature's own
    /// rotation/scale) - applied on top of every joint's world matrix.</summary>
    public Matrix4x4 RootTransform = Matrix4x4.Identity;
    public readonly Dictionary<string, AnimationClip> Clips = new(StringComparer.Ordinal);
    private Dictionary<string, int> _byName;

    public int Count => Joints.Length;

    public int IndexOf(string name)
    {
        _byName ??= Joints.Select((j, i) => (j.Name, i)).GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().i);
        return name != null && _byName.TryGetValue(name, out int i) ? i : -1;
    }

    public JointPose[] BindPose()
    {
        var p = new JointPose[Joints.Length];
        for (int i = 0; i < p.Length; i++) p[i] = Joints[i].Bind;
        return p;
    }

    /// <summary>Local poses → model-space joint matrices (including RootTransform).</summary>
    public void ComputeWorld(ReadOnlySpan<JointPose> local, Span<Matrix4x4> world)
    {
        for (int i = 0; i < Joints.Length; i++)
        {
            var m = local[i].Matrix;
            int p = Joints[i].Parent;
            world[i] = p >= 0 ? m * world[p] : m * RootTransform;
        }
    }

    /// <summary>Model-space joint matrices → skinning matrices (inverse bind applied).</summary>
    public void ComputeSkinning(ReadOnlySpan<Matrix4x4> world, Span<Matrix4x4> skin)
    {
        for (int i = 0; i < Joints.Length; i++) skin[i] = Joints[i].InverseBind * world[i];
    }

    /// <summary>Joint indices of the subtrees rooted at <paramref name="roots"/> (upper-body masks).</summary>
    public bool[] SubtreeMask(IEnumerable<string> roots)
    {
        var mask = new bool[Joints.Length];
        foreach (var r in roots)
        {
            int i = IndexOf(r);
            if (i >= 0) mask[i] = true;
        }
        for (int i = 0; i < Joints.Length; i++)
            if (!mask[i] && Joints[i].Parent >= 0 && mask[Joints[i].Parent]) mask[i] = true;
        return mask;
    }

    /// <summary>Per-joint weights from root-joint weights: a joint takes its nearest listed ancestor's weight.</summary>
    public float[] SubtreeWeights(IReadOnlyDictionary<string, float> roots)
    {
        var w = new float[Joints.Length];
        var set = new bool[Joints.Length];
        foreach (var (name, weight) in roots)
        {
            int i = IndexOf(name);
            if (i >= 0) { w[i] = weight; set[i] = true; }
        }
        for (int i = 0; i < Joints.Length; i++)
        {
            int p = Joints[i].Parent;
            if (!set[i] && p >= 0 && set[p]) { w[i] = w[p]; set[i] = true; }
        }
        return w;
    }
}

/// <summary>Keyframes for one joint property.</summary>
public sealed class Track<T> where T : struct
{
    public float[] Times;
    public T[] Values;
    public bool Step;
}

/// <summary>A clip: per-joint translation/rotation/scale tracks (null = joint uses its bind value).</summary>
public sealed class AnimationClip
{
    public string Name;
    public float Duration;
    public Track<Vector3>[] Translation;
    public Track<Quaternion>[] Rotation;
    public Track<Vector3>[] Scale;

    float _motionEnd = -1;

    /// <summary>When the clip stops moving: its length minus any trailing hold of the final pose (exporters pad
    /// clips to a shared timeline). What a one-shot waits for before it counts as finished.</summary>
    public float MotionEnd
    {
        get
        {
            if (_motionEnd >= 0) return _motionEnd;
            float latest = 0;
            for (int j = 0; j < Rotation.Length; j++)
            {
                latest = MathF.Max(latest, End(Translation[j], v => new Vector4(v, 0)));
                latest = MathF.Max(latest, End(Rotation[j], q => new Vector4(q.X, q.Y, q.Z, q.W)));
                latest = MathF.Max(latest, End(Scale[j], v => new Vector4(v, 0)));
            }
            return _motionEnd = latest > 0 ? MathF.Min(latest, Duration) : Duration;
        }
    }

    static float End<T>(Track<T> track, Func<T, Vector4> components) where T : struct
    {
        if (track == null || track.Times.Length < 2) return 0;
        var last = components(track.Values[^1]);
        for (int i = track.Times.Length - 2; i >= 0; i--)
        {
            var d = Vector4.Abs(components(track.Values[i]) - last);
            if (MathF.Max(MathF.Max(d.X, d.Y), MathF.Max(d.Z, d.W)) > 1e-4f) return track.Times[i + 1];
        }
        return track.Times[0];
    }

    public AnimationClip(string name, int jointCount)
    {
        Name = name;
        Translation = new Track<Vector3>[jointCount];
        Rotation = new Track<Quaternion>[jointCount];
        Scale = new Track<Vector3>[jointCount];
    }

    private static int Find(float[] times, float t, out float f)
    {
        int n = times.Length;
        if (n == 1 || t <= times[0]) { f = 0f; return 0; }
        if (t >= times[n - 1]) { f = 0f; return n - 1; }
        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (times[mid] <= t) lo = mid; else hi = mid;
        }
        float span = times[lo + 1] - times[lo];
        f = span > 1e-9f ? (t - times[lo]) / span : 0f;
        return lo;
    }

    /// <summary>Samples every joint at time t into <paramref name="pose"/> (joints without tracks keep bind).</summary>
    public void Sample(Skeleton skeleton, float t, Span<JointPose> pose)
    {
        var joints = skeleton.Joints;
        for (int j = 0; j < joints.Length; j++)
        {
            ref var p = ref pose[j];
            p = joints[j].Bind;
            var tt = Translation[j];
            if (tt != null)
            {
                int i = Find(tt.Times, t, out float f);
                p.T = f > 0f && !tt.Step ? Vector3.Lerp(tt.Values[i], tt.Values[i + 1], f) : tt.Values[i];
            }
            var rt = Rotation[j];
            if (rt != null)
            {
                int i = Find(rt.Times, t, out float f);
                p.R = f > 0f && !rt.Step ? Quaternion.Slerp(rt.Values[i], rt.Values[i + 1], f) : rt.Values[i];
            }
            var st = Scale[j];
            if (st != null)
            {
                int i = Find(st.Times, t, out float f);
                p.S = f > 0f && !st.Step ? Vector3.Lerp(st.Values[i], st.Values[i + 1], f) : st.Values[i];
            }
        }
    }
}
