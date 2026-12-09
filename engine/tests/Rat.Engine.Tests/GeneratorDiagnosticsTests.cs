using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Rat.Engine.Generators;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>Runs the source generator on small snippets and checks the errors it reports.</summary>
public class GeneratorDiagnosticsTests
{
    static string[] Diagnose(string source)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var compilation = CSharpCompilation.Create("Snippet", [CSharpSyntaxTree.ParseText(source)],
            refs.Append(MetadataReference.CreateFromFile(typeof(Rat.Objects.RatObject).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create(new RatObjectGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diags);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        return diags.Concat(errors).Select(d => d.Id).Distinct().ToArray();
    }

    [Fact]
    public void ValidClassCompilesCleanly() =>
        Assert.Empty(Diagnose("""
            using Rat.Objects;
            public partial class Good : RatObject { [Property] public int A; [Property] public System.Collections.Generic.List<Good> Refs; }
            public partial class Outer { public partial class Inner : Good { } }
            """));

    [Fact]
    public void NonPartialClassIsAnError() =>
        Assert.Contains("RAT001", Diagnose("using Rat.Objects; public class Bad : RatObject { }"));

    [Fact]
    public void UnsupportedTypeIsAnError() =>
        Assert.Contains("RAT002", Diagnose("using Rat.Objects; public partial class Bad : RatObject { [Property] public System.IO.Stream S; }"));

    [Fact]
    public void ReadonlyFieldIsAnError() =>
        Assert.Contains("RAT003", Diagnose("using Rat.Objects; public partial class Bad : RatObject { [Property] public readonly int X; }"));

    [Fact]
    public void NestedInNonPartialIsAnError() =>
        Assert.Contains("RAT003", Diagnose("using Rat.Objects; public class Outer { public partial class Bad : RatObject { } }"));
}
