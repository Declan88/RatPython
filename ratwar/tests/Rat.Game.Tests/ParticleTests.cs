using System.Numerics;
using Rat.Core;
using Rat.Framework;
using Rat.Game;
using Rat.Particles;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>The Source particle files and the effects of shooting: the files parse, their materials find images and
/// sheets, effects emit and finish, and shots flash at the muzzle and leave impacts.</summary>
[Collection("Engine")]
public class ParticleTests(ITestOutputHelper log)
{
    static IEnumerable<ParticleSystemDef> WithChildren(ParticleSystemDef d, HashSet<ParticleSystemDef> seen = null)
    {
        seen ??= new();
        if (!seen.Add(d)) yield break;
        yield return d;
        foreach (var (c, _) in d.Children)
            foreach (var x in WithChildren(c, seen)) yield return x;
    }

    [Fact]
    public void TheFilesParseIntoSystems()
    {
        Vfs.Init();
        foreach (var (file, expect) in new[]
        {
            (RatParticles.MuzzleFile, "muzzle_pistols"),
            (RatParticles.ImpactFile, "impact_concrete"),
            (RatParticles.RaygunFile, "bo3_raygun_muzzleflash"),
        })
        {
            var systems = PcfReader.Load(file);
            log.WriteLine($"{file}: {systems.Count} systems: {string.Join(", ", systems.Keys.Take(12))}");
            Assert.Contains(expect, systems.Keys);
            var def = systems[expect];
            Assert.NotEmpty(def.Emitters.Concat(def.Children.SelectMany(c => c.System.Emitters)));
        }
    }

    [Fact]
    public void TheGamesSystemsAreLoadedAndTheirMaterialsResolve()
    {
        Vfs.Init();
        RatParticles.EnsureLoaded();
        var lib = ParticleLibrary.Shared;
        foreach (var name in new[] { "muzzle_pistols", "impact_concrete", "impact_wood", "impact_metal", "impact_dirt",
                     "bo3_raygun_impact", "bo3_raygun_muzzleflash", RatParticles.Blood.Burst, RatParticles.Blood.Spurt, RatParticles.Blood.Cloud })
            Assert.NotNull(lib.Find(name));
        var all = lib.Definitions.Values.SelectMany(d => WithChildren(d)).Distinct().ToList();
        var missing = new List<string>();
        var unknown = new HashSet<string>();
        foreach (var d in all)
        {
            var m = lib.Material(d.Material);
            if (!string.IsNullOrEmpty(d.Material) && m.Image == null) missing.Add(d.Material);
            foreach (var f in d.Emitters.Concat(d.Initializers).Concat(d.Operators).Concat(d.Constraints))
                if (!lib.Modules.IsKnown(f.Name)) unknown.Add(f.Name);
        }
        log.WriteLine($"{all.Count} systems; no image for: {string.Join(", ", missing.Distinct())}");
        log.WriteLine($"unsupported functions: {string.Join(", ", unknown)}");
        // The impact smoke uses a sheet, with its fire frames filtered out.
        var smoke = lib.Material("particle/vistasmokev1_min_depth_nearcull");
        Assert.NotNull(smoke.Image);
        Assert.True(smoke.Rects.Length > 1);
        Assert.False(smoke.Additive);
        Assert.Equal(RatParticles.SmokeRadiusScale, lib.RadiusScaleFor("particle/vistasmokev1_min_depth_nearcull.vmt"));
        // These four have no image in the exported set (nor did they in the Python game): soft round sprites.
        Assert.Equal(["hd2/effects/glow/flare/flare_tiled_a_additive", "particles/ins_muzzleflash_split", "sprites/physg_glow1", "vgui/white"],
            missing.Select(ParticleLibrary.MaterialKey).Distinct().Order());
        Assert.Empty(unknown);
    }

    [Fact]
    public void AnImpactEmitsBouncesAndFinishes()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var particles = ParticleWorld.Of(m.World);
        Assert.NotNull(particles);
        particles.Clear();
        var fx = particles.SpawnSurface("impact_concrete", new Vector3(0, 0.05f, 0), Vector3.UnitY,
            new ParticleSpawnOptions { Size = RatParticles.ImpactSize }, RatParticles.ImpactGroup);
        Assert.NotNull(fx);
        m.Run(0.1f);
        int live = particles.ParticleCount;
        log.WriteLine($"{particles.Effects.Count} effects, {live} particles after 0.1 s");
        Assert.True(live > 0);
        // Nothing falls through the floor it was thrown off.
        foreach (var e in particles.Effects)
            for (int i = 0; i < e.Count; i++) Assert.True(e.Pos[i].Y > -0.05f, $"{e.Definition.Name} {e.Pos[i]}");
        m.Run(6f);
        Assert.Empty(particles.Effects);
    }

    [Fact]
    public void ImpactsAreCappedOldestFirst()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var particles = ParticleWorld.Of(m.World);
        particles.Clear();
        for (int i = 0; i < 30; i++)
            particles.SpawnSurface("impact_concrete", new Vector3(i * 0.1f, 0, 0), Vector3.UnitY, null, RatParticles.ImpactGroup);
        m.Run(0.1f);
        var groups = particles.Effects.Select(e => e.Options.Group).Distinct().ToList();
        Assert.Equal(RatParticles.MaxImpactEffects, groups.Count);
        Assert.Equal(30 - RatParticles.MaxImpactEffects + 1, groups.Min(g => g.Value.Id));
    }

    [Fact]
    public void AShotFlashesAndLeavesAnImpact()
    {
        using var m = Match.Start();
        m.Run(0.6f);
        var particles = ParticleWorld.Of(m.World);
        particles.Clear();
        var rat = m.LocalRat;
        rat.GetActorEyesViewPoint(out var eye, out _);
        var shot = rat.Weapon.Fire(eye, Vector3.Normalize(new Vector3(0, -1, -1)));   // at the floor ahead
        Assert.NotNull(shot);
        Assert.True(shot.Pellets[0].HasHit);
        var names = particles.Effects.Select(e => e.Definition.Name).ToList();
        log.WriteLine(string.Join(", ", names));
        Assert.Contains("muzzle_pistols", names);
        Assert.Contains(names, n => n.StartsWith("impact_"));
        m.Run(0.05f);
        Assert.True(particles.ParticleCount > 0);
    }

    [Fact]
    public void TheGoudaGunSpiralsAndBlastsInYellow()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var inv = m.LocalRat.Inventory;
        inv.Select(inv.Weapons.ToList().FindIndex(w => w is GoudaGunWeapon));
        var gouda = (GoudaGunWeapon)m.LocalRat.Weapon;
        m.Run(gouda.ClipTime("draw") + 0.2f);
        var particles = ParticleWorld.Of(m.World);
        particles.Clear();
        m.LocalRat.GetActorEyesViewPoint(out var eye, out _);
        Assert.NotNull(gouda.Fire(eye, Vector3.Normalize(new Vector3(0, -1, -2))));
        var names = particles.Effects.Select(e => e.Definition.Name).ToList();
        log.WriteLine(string.Join(", ", names));
        Assert.Contains("bo3_raygun_impact", names);
        Assert.Contains("bo3_raygun_muzzleflash", names);
        var spiral = Assert.Single(particles.Effects, e => e.Definition.Name.StartsWith("_tracer_spiral"));
        Assert.True(spiral.Count >= 6);
        m.Run(0.1f);
        var impact = particles.Effects.First(e => e.Definition.Name.StartsWith("bo3_raygun_impact") && e.Count > 0);
        var c = impact.Color[0] * 255f;
        Assert.InRange(c.X, 254f, 256f);
        Assert.InRange(c.Z, 29f, 121f);   // yellow, not the file's own colour
    }

    [Fact]
    public void ImpactSoundsAreFoundBySurface()
    {
        Vfs.Init();
        Assert.Contains("concrete_impact_bullet", ShotEffects.ImpactSounds.Pick("concrete"));
        Assert.Contains("wood_solid_impact_bullet", ShotEffects.ImpactSounds.Pick("wood"));
        Assert.Contains("concrete_impact_bullet", ShotEffects.ImpactSounds.Pick("no such surface"));
        Assert.Contains("concrete_impact_bullet", ShotEffects.ImpactSounds.Pick(null));
    }
}
