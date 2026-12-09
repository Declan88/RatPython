using System.Numerics;
using Rat.Audio;
using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>The game's sounds go through ShotEvents and the kill feed onto the current mixer.</summary>
[Collection("Engine")]
public class SoundTests
{
    /// <summary>Runs <paramref name="body"/> with a mixer installed (nothing mixes it, so voices stay put).</summary>
    static void WithMixer(Action<AudioMixer> body)
    {
        var mixer = new AudioMixer();
        AudioMixer.Current = mixer;
        try { body(mixer); }
        finally { AudioMixer.Current = null; }
    }

    [Fact]
    public void ShotsReloadsHitsAndKillsAreHeard()
    {
        WithMixer(mixer =>
        {
            using var m = Match.Start(new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));
            Assert.Equal(1, mixer.VoiceCount);            // the spawn sound
            var bob = m.AddPlayer("Bob");
            m.Run(1f);
            mixer.StopAll();
            m.LocalRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
            bob.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -5);
            var usp = m.LocalRat.Weapon;
            m.LocalRat.GetActorEyesViewPoint(out var eye, out _);

            usp.Fire(eye, Vector3.Normalize(new Vector3(0, 0.7f, -5) - eye));
            Assert.Equal(2, mixer.VoiceCount);            // the gunshot and a hitmarker
            m.Run(0.15f);
            usp.Fire(eye, Vector3.Normalize(new Vector3(0, 0.7f, -5) - eye));
            Assert.Equal(2, mixer.VoiceCount);            // each replaced the last of its kind

            mixer.StopAll();
            m.Run(usp.ClipTime("shoot"));
            Assert.True(usp.StartReload());
            m.Run(0.5f);
            Assert.Equal(0, mixer.VoiceCount);            // the clip comes out on frame 20 (0.67 s)
            m.Run(0.3f);
            Assert.Equal(1, mixer.VoiceCount);
            usp.Unequip();                                // put away: the rest never play
            m.Run(3f);
            Assert.Equal(1, mixer.VoiceCount);
        });
    }

    [Fact]
    public void WalkingIsHeardStepByStep()
    {
        WithMixer(mixer =>
        {
            using var m = Match.Start();
            m.Run(1f);
            mixer.StopAll();
            m.Run(1f);
            Assert.Equal(0, mixer.VoiceCount);            // standing still: no steps
            m.Key(Rat.Platform.Key.W);
            m.Run(1.3f);
            m.Key(Rat.Platform.Key.W, down: false);
            Assert.InRange(mixer.VoiceCount, 3, 5);       // running (0.3 s apart) once up to speed
        });
    }

    [Fact]
    public void StepsSoundLikeTheirSurfaceAtSourcesVolumes()
    {
        Assert.Matches(@"audio/footsteps/dirt\d\.wav$", FootstepSounds.Pick("dirt"));
        Assert.Matches(@"audio/footsteps/concrete\d\.wav$", FootstepSounds.Pick("unobtainium"));
        Assert.Matches(@"audio/footsteps/concrete\d\.wav$", FootstepSounds.Pick(null));
        Assert.Equal(0.2f, FootstepSounds.Volume("concrete", FootstepKind.Walk, crouched: false));
        Assert.Equal(0.55f, FootstepSounds.Volume("dirt", FootstepKind.Land, crouched: false));
        Assert.Equal(0.7f * 0.65f, FootstepSounds.Volume("duct", FootstepKind.Run, crouched: true), 5);
    }

    [Fact]
    public void TheMapAmbienceLoopsEverywhere()
    {
        WithMixer(mixer =>
        {
            using var m = Match.StartWith(p => { });
            var ambience = m.World.SpawnActor<AmbientSound>(Transform.Identity);
            ambience.Audio.Sound = "audio/crucial_urban_rooftop_ambloop01.wav";
            ambience.Audio.Spatial = false;
            ambience.Audio.Play();
            Assert.True(ambience.Audio.IsPlaying);
            ambience.Destroy();
            Assert.False(ambience.Audio.IsPlaying);
        });
    }
}
