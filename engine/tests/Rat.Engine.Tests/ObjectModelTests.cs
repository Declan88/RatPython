using System.Numerics;
using System.Text.Json;
using Rat.Objects;
using Xunit;

namespace Rat.Engine.Tests;

public enum TestShape { Box, Cylinder, Wedge }

[RatStruct]
public partial struct TestOverride
{
    [Property] public float? Metallic;
    [Property] public string AlphaMode;
    [Property] public List<float> Pan;
}

[RatStruct]
public partial class TestSettings
{
    [Property] public int Texels = 8;
    [Property] public bool Enabled = true;
}

public partial class TestTexture : Asset { }

[RatClass(Placeable = true, Category = "Test", DisplayName = "Test Thing")]
public partial class TestThing : RatObject
{
    [Property(Category = "Shape", Min = 1, Max = 64)] public int Steps = 12;
    [Property(FormerNames = "OldHeight")] public float Height = 0.18f;
    [Property] public string Label = "thing";
    [Property] public bool Visible = true;
    [Property] public double Precise = 1.0 / 3.0;
    [Property] public Vector3 Offset = new(1, 2, 3);
    [Property] public Quaternion Rotation = Quaternion.Identity;
    [Property] public TestShape Shape = TestShape.Box;
    [Property] public List<string> Tags = new();
    [Property] public int[] Counts = [1, 2];
    [Property] public Dictionary<string, TestOverride> Overrides = new();
    [Property] public TestSettings Settings = new();
    [Property] public AssetRef<TestTexture> Texture;
    [Property] public TestThing Target;
    [Property(Transient = true)] public int RuntimeCounter;
    [Property] public float Radius { get; set; } = 2f;
    [Property] private int _secret = 5;

    public int Secret => _secret;
}

public partial class TestDerived : TestThing
{
    [Property(Replicated = true)] public float Health = 100;
}

public abstract partial class TestAbstract : RatObject
{
    [Property] public int Value;
}

public partial class TestNoDefaultCtor : RatObject
{
    public TestNoDefaultCtor(int x) { }
}

public class ObjectModelTests
{
    static string Json(RatObject o) => ObjectSerializer.ToJson(o);

    [Fact]
    public void ClassMetadataIsGenerated()
    {
        var c = TestThing.StaticClass;
        Assert.Equal("TestThing", c.Name);
        Assert.Equal("Rat.Engine.Tests.TestThing", c.FullName);
        Assert.Same(RatObject.StaticClass, c.Parent);
        Assert.True(c.Placeable);
        Assert.Equal("Test Thing", c.DisplayName);
        Assert.Same(c, new TestThing().Class);
        Assert.Same(TestDerived.StaticClass, new TestDerived().Class);
        Assert.True(TestDerived.StaticClass.IsChildOf(c));
        Assert.False(c.IsChildOf(TestDerived.StaticClass));
        Assert.True(new TestDerived().IsA(c));
    }

    [Fact]
    public void ClassesAreRegisteredFromThisAssembly()
    {
        Assert.Same(TestThing.StaticClass, RatClasses.Find("TestThing"));
        Assert.Same(TestThing.StaticClass, RatClasses.Find("Rat.Engine.Tests.TestThing"));
        Assert.Same(RatObject.StaticClass, RatClasses.Find("RatObject"));
        Assert.Contains(TestDerived.StaticClass, RatClasses.DerivedFrom(TestThing.StaticClass));
        Assert.DoesNotContain(TestAbstract.StaticClass, RatClasses.DerivedFrom(RatObject.StaticClass));
    }

    [Fact]
    public void PropertiesIncludeInheritedOnesFirst()
    {
        var names = TestDerived.StaticClass.Properties.Select(p => p.Name).ToList();
        Assert.Equal("Steps", names[0]);
        Assert.Equal("Health", names[^1]);
        Assert.Contains("_secret", names);
        var steps = TestThing.StaticClass.FindProperty("steps");
        Assert.Equal("Shape", steps.Category);
        Assert.Equal(1, steps.Min);
        Assert.Equal(64, steps.Max);
        Assert.True(TestDerived.StaticClass.FindProperty("Health").IsReplicated);
        Assert.False(TestThing.StaticClass.FindProperty("RuntimeCounter").IsSaved);
        Assert.Same(TestThing.StaticClass.FindProperty("Height"), TestThing.StaticClass.FindProperty("OldHeight"));
    }

    [Fact]
    public void FactoriesAndDefaults()
    {
        Assert.Null(TestAbstract.StaticClass.Factory);
        Assert.Null(TestNoDefaultCtor.StaticClass.Factory);
        var obj = TestDerived.StaticClass.Create("Hero");
        Assert.IsType<TestDerived>(obj);
        Assert.Equal("Hero", obj.Name);
        Assert.True(TestThing.StaticClass.Default.IsClassDefault);
        Assert.Same(TestThing.StaticClass.Default, TestThing.StaticClass.Default);
    }

    [Fact]
    public void UnchangedObjectWritesNothing()
    {
        Assert.Equal("{}", Json(new TestThing()));
    }

    [Fact]
    public void ChangedValuesRoundTrip()
    {
        var a = new TestDerived
        {
            Steps = 3,
            Height = 0.25f,
            Label = "stairs \"west\"",
            Visible = false,
            Precise = 0.1,
            Offset = new Vector3(-1.5f, 0, 1e-7f),
            Rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0.1f, 0),
            Shape = TestShape.Wedge,
            Tags = ["a", "b"],
            Counts = [9],
            Overrides = new() { ["Watermat"] = new TestOverride { Metallic = 0.5f, AlphaMode = "Blend", Pan = [0.03f, 0.015f] } },
            Settings = new TestSettings { Texels = 4 },
            Texture = "textures/skybox/borealis.png",
            Radius = 7.5f,
            Health = 55,
            RuntimeCounter = 99,
        };
        string json = Json(a);
        Assert.DoesNotContain("RuntimeCounter", json);
        Assert.DoesNotContain("Enabled", json);     // struct fields equal to their defaults are skipped

        var b = new TestDerived();
        ObjectSerializer.FromJson(json, b);
        foreach (var p in TestDerived.StaticClass.Properties.Where(p => p.IsSaved))
            Assert.True(p.Identical(a, b), $"{p.Name} differs after round trip");
        Assert.Equal(0, b.RuntimeCounter);
        Assert.Equal(json, Json(b));
        Assert.Equal(0.5f, b.Overrides["Watermat"].Metallic);
        Assert.Equal("textures/skybox/borealis.png", b.Texture.Path);
    }

    [Fact]
    public void PrivateFieldsAndPropertiesWork()
    {
        var a = new TestThing();
        ObjectSerializer.FromJson("""{ "_secret": 42, "Radius": 3 }""", a);
        Assert.Equal(42, a.Secret);
        Assert.Equal(3f, a.Radius);
    }

    [Fact]
    public void FormerNamesUnknownPropertiesAndBadValuesAreTolerated()
    {
        var a = new TestThing();
        var ctx = new ReadContext { Source = "test.ratlevel" };
        ObjectSerializer.FromJson("""
        {
            // comments are allowed in hand-edited files
            "OldHeight": 0.5,
            "NoSuchThing": 1,
            "Steps": "lots",
            "Shape": "cylinder",
            "Offset": 2,
        }
        """, a, ctx);
        Assert.Equal(0.5f, a.Height);
        Assert.Equal(12, a.Steps);                          // bad value skipped, default kept
        Assert.Equal(TestShape.Cylinder, a.Shape);          // enums are case-insensitive
        Assert.Equal(new Vector3(2), a.Offset);             // one number fills a vector
        Assert.Equal(2, ctx.Warnings.Count);
        Assert.Contains(ctx.Warnings, w => w.Contains("NoSuchThing"));
    }

    [Fact]
    public void NonFiniteFloatsRoundTrip()
    {
        var a = new TestThing { Height = float.NaN, Precise = double.PositiveInfinity };
        var b = new TestThing();
        ObjectSerializer.FromJson(Json(a), b);
        Assert.True(float.IsNaN(b.Height));
        Assert.Equal(double.PositiveInfinity, b.Precise);
    }

    [Fact]
    public void ObjectReferencesResolveThroughContext()
    {
        var target = new TestThing { Name = "Target" };
        var a = new TestThing { Target = target };
        string json = Json(a);
        Assert.Contains(target.Id.ToString("N"), json);

        var b = new TestThing();
        ObjectSerializer.FromJson(json, b, new ReadContext { Resolve = id => id == target.Id ? target : null });
        Assert.Same(target, b.Target);

        var ctx = new ReadContext { Resolve = _ => null };
        var c = new TestThing();
        ObjectSerializer.FromJson(json, c, ctx);
        Assert.Null(c.Target);
        Assert.Single(ctx.Warnings);
    }

    [Fact]
    public void CopyIsDeep()
    {
        var a = new TestThing { Tags = ["x"], Settings = new TestSettings { Texels = 2 } };
        a.Overrides["m"] = new TestOverride { Pan = [1f] };
        var b = new TestThing();
        ObjectSerializer.CopyProperties(a, b);
        a.Tags.Add("y");
        a.Settings.Texels = 3;
        a.Overrides["m"].Pan.Add(2f);
        Assert.Equal(["x"], b.Tags);
        Assert.Equal(2, b.Settings.Texels);
        Assert.Equal([1f], b.Overrides["m"].Pan);
    }

    [Fact]
    public void TypedAndBoxedAccess()
    {
        var p = (RatProperty<int>)TestThing.StaticClass.FindProperty("Steps");
        var a = new TestThing();
        p.Set(a, 20);
        Assert.Equal(20, a.Steps);
        TestThing.StaticClass.FindProperty("Label").SetBoxed(a, "boxed");
        Assert.Equal("boxed", a.Label);
        Assert.Equal(20, p.GetBoxed(a));
    }

    [Fact]
    public void StructInfoIsGenerated()
    {
        var info = TestOverride.StaticStruct;
        Assert.Equal(["Metallic", "AlphaMode", "Pan"], info.Fields.Select(f => f.Name));
        var v = info.FindField("AlphaMode").WithBoxed(default, "Mask");
        Assert.Equal("Mask", v.AlphaMode);
    }
}
