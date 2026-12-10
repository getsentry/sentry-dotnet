namespace Sentry.Compiler.Extensions.Tests;

public class RoslynCompatibilityTests
{
    [Fact]
    public void CompilerExtensions_ReferenceTheRoslynVersionOfTheirPackageFolder()
    {
        var roslyn = typeof(BuildPropertySourceGenerator).Assembly
            .GetReferencedAssemblies()
            .Single(assembly => assembly.Name == "Microsoft.CodeAnalysis");

        roslyn.Version.Should().Be(new Version(4, 3, 0, 0), "Sentry.csproj packs the extensions under analyzers/dotnet/roslyn4.3");
    }
}
