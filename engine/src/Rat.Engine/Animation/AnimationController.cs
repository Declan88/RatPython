using System.Numerics;

namespace Rat.Animation;

/// <summary>
/// One layer of animation: a single clip on its own clock, or a weighted set of clips (a blend space's samples)
/// sharing one normalized phase, so a walk and a run blended together keep their feet in step. A clip that does not
/// loop holds its last frame; <see cref="IsFinished"/> reports when its motion (<see cref="AnimationClip.MotionEnd"/>)
/// is over.
/// </summary>
public sealed class AnimTrack
{
    readonly List<(AnimationClip Clip, float Weight)> _clips = new();
    float _time, _phase;

    public bool Loop = true;
    public float Speed = 1f;
    public bool IsActive => _clips.Count > 0;
    public bool IsBlend { get; private set; }
    /// <summary>The single clip playing (null for a blend or nothing).</summary>
    public AnimationClip Clip => !IsBlend && _clips.Count > 0 ? _clips[0].Clip : null;
    /// <summary>Seconds into the single clip.</summary>
    public float Time { get => _time; set => _time = value; }
    public IReadOnlyList<(AnimationClip Clip, float Weight)> Clips => _clips;

    /// <summary>Plays <paramref name="clip"/> from <paramref name="startTime"/> (null clears the track).</summary>
    public void Play(AnimationClip clip, bool loop = true, float startTime = 0f)
    {
        _clips.Clear();
        IsBlend = false;
        if (clip != null) _clips.Add((clip, 1f));
        Loop = loop;
        _time = startTime;
    }

    /// <summary>Reweights a blend (every frame while it plays). <paramref name="restart"/> puts the phase back to 0,
    /// for entering the blend afresh.</summary>
    public void SetBlend(IEnumerable<(AnimationClip Clip, float Weight)> weights, bool restart = false)
    {
        _clips.Clear();
        foreach (var w in weights)
            if (w.Clip != null && w.Weight > 0) _clips.Add(w);
        IsBlend = true;
        Loop = true;
        if (restart) _phase = 0;
    }

    public void Clear() => _clips.Clear();

    /// <summary>A one-shot whose motion is over (never for a loop or a blend).</summary>
    public bool IsFinished => !IsBlend && !Loop && _clips.Count > 0 && _time >= _clips[0].Clip.MotionEnd;

    public void Advance(float dt)
    {
        if (_clips.Count == 0) return;
        dt *= Speed;
        if (!IsBlend)
        {
            float d = _clips[0].Clip.Duration;
            _time = d <= 0 ? 0 : Loop ? (_time + dt) % d : MathF.Min(_time + dt, d);
            return;
        }
        // The phase runs at the heaviest clip's pace.
        var dominant = _clips[0];
        foreach (var c in _clips)
            if (c.Weight > dominant.Weight) dominant = c;
        if (dominant.Clip.Duration > 0) _phase = (_phase + dt / dominant.Clip.Duration) % 1f;
    }

    /// <summary>Samples the track into <paramref name="pose"/>; false (pose untouched) when the track is empty.</summary>
    public bool Sample(Skeleton skeleton, Span<JointPose> pose, Span<JointPose> scratch)
    {
        if (_clips.Count == 0) return false;
        if (!IsBlend)
        {
            _clips[0].Clip.Sample(skeleton, _time, pose);
            return true;
        }
        float total = 0;
        foreach (var (clip, weight) in _clips)
        {
            clip.Sample(skeleton, _phase * clip.Duration, total == 0 ? pose : scratch);
            if (total > 0) Blend(pose, scratch, weight / (total + weight));
            total += weight;
        }
        return true;
    }

    /// <summary>pose = lerp(pose, other, w) per joint (rotations slerped along the short way).</summary>
    public static void Blend(Span<JointPose> pose, ReadOnlySpan<JointPose> other, float w)
    {
        for (int i = 0; i < pose.Length; i++) pose[i] = JointPose.Lerp(pose[i], other[i], w);
    }
}

/// <summary>
/// Drives one skeleton (the Python Scene's skeletal update, as Unreal's AnimInstance): a base track, an optional
/// upper-body track masked by per-joint weights, an optional override pose (a held weapon's arm pose) layered on top
/// in local or component space, and component-space rotation offsets (aim pitch, pose corrections). Transitions fade
/// from the pose that was actually on screen (<see cref="BeginTransition"/>), so leaving a blend or a layered pose
/// never jumps. Produces skinning matrices each <see cref="Update"/>.
/// </summary>
public sealed class AnimationController
{
    public Skeleton Skeleton { get; }
    public readonly AnimTrack Base = new(), Upper = new(), Override = new();
    /// <summary>Per joint, how much the upper track replaces the base (0..1; null: upper track unused).</summary>
    public float[] UpperWeights;
    /// <summary>Per joint, how much the override replaces what is below it.</summary>
    public float[] OverrideWeights;
    /// <summary>Blend the override by joint rotations relative to the skeleton root rather than to each parent, so
    /// a held weapon's arm pose keeps pointing where it was authored whatever the spine is doing.</summary>
    public bool OverrideInComponentSpace;
    /// <summary>Extra rotations per joint, in component space (fixed to the skeleton root): aim pitch, corrections.
    /// Applied after layering, before the transition fade.</summary>
    public readonly Dictionary<int, Quaternion> RotationOffsets = new();

    readonly JointPose[] _pose, _scratch, _layer, _snapshot, _last;
    readonly Matrix4x4[] _world;
    public readonly Matrix4x4[] Skinning;
    float _fadeElapsed, _fadeDuration;
    bool _fading, _hasLast;

    public AnimationController(Skeleton skeleton)
    {
        Skeleton = skeleton;
        int n = skeleton.Count;
        _pose = new JointPose[n];
        _scratch = new JointPose[n];
        _layer = new JointPose[n];
        _snapshot = new JointPose[n];
        _last = skeleton.BindPose();
        _world = new Matrix4x4[n];
        Skinning = new Matrix4x4[n];
        Skeleton.ComputeWorld(_last, _world);
        Skeleton.ComputeSkinning(_world, Skinning);
    }

    public AnimationClip Clip(string name) => name != null && Skeleton.Clips.TryGetValue(name, out var c) ? c : null;

    /// <summary>Fades from the current on-screen pose to whatever plays next over <paramref name="duration"/>
    /// seconds; 0 is a hard cut (and cancels a fade in progress).</summary>
    public void BeginTransition(float duration)
    {
        if (duration <= 0 || !_hasLast)
        {
            _fading = false;
            return;
        }
        _last.CopyTo(_snapshot, 0);
        _fadeElapsed = 0;
        _fadeDuration = duration;
        _fading = true;
    }

    /// <summary>Plays <paramref name="clip"/> on the base track with a fade (no-op if it's already playing,
    /// unless <paramref name="restart"/>).</summary>
    public void Play(AnimationClip clip, float blend = 0.1f, bool loop = true, bool restart = false)
    {
        if (!restart && Base.Clip == clip && Base.Loop == loop && clip != null) return;
        BeginTransition(blend);
        Base.Play(clip, loop);
    }

    /// <summary>World (model-space) matrix of joint <paramref name="index"/> from the last update.</summary>
    public Matrix4x4 JointModelMatrix(int index) => _world[index];

    /// <summary>The last pose produced (local, per joint).</summary>
    public ReadOnlySpan<JointPose> LastPose => _last;

    public void Update(float dt)
    {
        Base.Advance(dt);
        Upper.Advance(dt);
        Override.Advance(dt);
        var pose = _pose.AsSpan();
        if (!Base.Sample(Skeleton, pose, _scratch))
            for (int i = 0; i < pose.Length; i++) pose[i] = Skeleton.Joints[i].Bind;
        if (UpperWeights != null && Upper.Sample(Skeleton, _layer, _scratch))
            for (int i = 0; i < pose.Length; i++)
                if (UpperWeights[i] > 0) pose[i] = JointPose.Lerp(pose[i], _layer[i], UpperWeights[i]);
        if (OverrideWeights != null && Override.Sample(Skeleton, _layer, _scratch))
        {
            if (OverrideInComponentSpace) BlendComponentSpace(pose, _layer, OverrideWeights);
            else
                for (int i = 0; i < pose.Length; i++)
                    if (OverrideWeights[i] > 0) pose[i] = JointPose.Lerp(pose[i], _layer[i], OverrideWeights[i]);
        }
        if (RotationOffsets.Count > 0) ApplyRotationOffsets(pose);
        if (_fading)
        {
            _fadeElapsed += dt;
            float w = _fadeDuration <= 0 ? 1 : MathF.Min(1, _fadeElapsed / _fadeDuration);
            for (int i = 0; i < pose.Length; i++) pose[i] = JointPose.Lerp(_snapshot[i], pose[i], w);
            if (w >= 1) _fading = false;
        }
        pose.CopyTo(_last);
        _hasLast = true;
        Skeleton.ComputeWorld(pose, _world);
        Skeleton.ComputeSkinning(_world, Skinning);
    }

    /// <summary>Each joint's rotation relative to the skeleton root, parents first (joints are stored parent-first).</summary>
    void ComponentRotations(ReadOnlySpan<JointPose> pose, Span<Quaternion> result)
    {
        var joints = Skeleton.Joints;
        for (int i = 0; i < joints.Length; i++)
        {
            int p = joints[i].Parent;
            result[i] = p < 0 ? pose[i].R : result[p] * pose[i].R;
        }
    }

    /// <summary>Blends <paramref name="layer"/> into <paramref name="pose"/> by component-space rotation (translations
    /// and scales locally), then turns the result back into local rotations.</summary>
    void BlendComponentSpace(Span<JointPose> pose, ReadOnlySpan<JointPose> layer, float[] weights)
    {
        int n = pose.Length;
        Span<Quaternion> a = n <= 256 ? stackalloc Quaternion[n] : new Quaternion[n];
        Span<Quaternion> b = n <= 256 ? stackalloc Quaternion[n] : new Quaternion[n];
        ComponentRotations(pose, a);
        ComponentRotations(layer, b);
        var joints = Skeleton.Joints;
        for (int i = 0; i < n; i++)
        {
            float w = weights[i];
            if (w <= 0) continue;
            var blended = Quaternion.Slerp(a[i], b[i], w);
            a[i] = blended;
            pose[i].T = Vector3.Lerp(pose[i].T, layer[i].T, w);
            pose[i].S = Vector3.Lerp(pose[i].S, layer[i].S, w);
        }
        // Back to local: local = inverse(parent component) * component, using the blended parents.
        for (int i = n - 1; i >= 0; i--)
        {
            int p = joints[i].Parent;
            pose[i].R = Quaternion.Normalize(p < 0 ? a[i] : Quaternion.Inverse(a[p]) * a[i]);
        }
    }

    /// <summary>A component-space rotation R at a joint is inverse(parent) * R * parent in its parent's frame.</summary>
    void ApplyRotationOffsets(Span<JointPose> pose)
    {
        int n = pose.Length;
        Span<Quaternion> comp = n <= 256 ? stackalloc Quaternion[n] : new Quaternion[n];
        var joints = Skeleton.Joints;
        // Decomposed, not CreateFromRotationMatrix: a rig's root carries a unit-conversion scale (rat.glb's is 0.024).
        Matrix4x4.Decompose(Skeleton.RootTransform, out _, out var rootRotation, out _);
        for (int i = 0; i < n; i++)
        {
            int p = joints[i].Parent;
            var parent = p < 0 ? rootRotation : comp[p];
            if (RotationOffsets.TryGetValue(i, out var offset))
                pose[i].R = Quaternion.Normalize(Quaternion.Inverse(parent) * offset * parent * pose[i].R);
            comp[i] = parent * pose[i].R;
        }
    }
}
