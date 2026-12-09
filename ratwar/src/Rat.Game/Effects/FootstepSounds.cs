using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Audio;
using Rat.Core;
using Rat.Framework;

namespace Rat.Game;

/// <summary>
/// Footstep sounds (footstep_materials.py): a random variant of the surface's set from audio/footsteps (dirt1.wav,
/// dirt2.wav..., found by name so adding a file is enough; unknown surfaces sound like concrete), as loud as Source's
/// UpdateStepSound makes it: walk and run volumes by surface, a landing at run volume, crouched 0.65 of that. Played
/// at the rat's feet, heard about 12 m away. Movement decides when a step falls (and replays other players' steps).
/// </summary>
public static class FootstepSounds
{
    public const string Folder = "audio/footsteps";
    public const string DefaultSurface = "concrete";
    public const float CrouchVolume = 0.65f;
    public static readonly SoundAttenuation Attenuation = new(1f, 12f);

    /// <summary>Source's (walk, run) volume pairs; every other surface is (0.2, 0.5).</summary>
    static readonly Dictionary<string, (float Walk, float Run)> Volumes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dirt"] = (0.25f, 0.55f), ["mud"] = (0.25f, 0.55f), ["duct"] = (0.4f, 0.7f), ["ladder"] = (0.5f, 0.5f), ["wade"] = (0.65f, 0.65f),
    };
    static readonly (float Walk, float Run) DefaultVolume = (0.2f, 0.5f);

    static Dictionary<string, List<string>> _sets;

    static Dictionary<string, List<string>> Sets()
    {
        if (_sets != null) return _sets;
        var sets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var pattern = new Regex(@"^([a-z]+?)\d+$", RegexOptions.IgnoreCase);
        foreach (var file in Vfs.ListFiles(Folder, ".wav").Order())
            if (pattern.Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } m)
            {
                var key = m.Groups[1].Value.ToLowerInvariant();
                if (!sets.TryGetValue(key, out var list)) sets[key] = list = new();
                list.Add(file);
            }
        return _sets = sets;
    }

    /// <summary>A random step sound for the surface (unknown or unset: concrete); null if there are none at all.</summary>
    public static string Pick(string surface, Random random = null)
    {
        var sets = Sets();
        if (!sets.TryGetValue(surface ?? DefaultSurface, out var choices) || choices.Count == 0)
            if (!sets.TryGetValue(DefaultSurface, out choices) || choices.Count == 0) return null;
        return choices[(random ?? Random.Shared).Next(choices.Count)];
    }

    /// <summary>How loud a step is (Source's fvol).</summary>
    public static float Volume(string surface, FootstepKind kind, bool crouched)
    {
        var pair = surface != null && Volumes.TryGetValue(surface, out var v) ? v : DefaultVolume;
        return (kind == FootstepKind.Walk ? pair.Walk : pair.Run) * (crouched ? CrouchVolume : 1f);
    }

    /// <summary>Plays <paramref name="movement"/>'s step on <paramref name="surface"/> at its feet.</summary>
    public static void Play(CharacterMovementComponent movement, string surface, FootstepKind kind)
    {
        if (movement?.World is not { } world || Pick(surface) is not { } sound) return;
        GameplayStatics.PlaySoundAtLocation(world, sound, movement.FeetLocation + new Vector3(0, 0.05f, 0), new SoundParams
        {
            Volume = Volume(surface, kind, movement.IsCrouched),
            Attenuation = Attenuation,
        });
    }
}
