using System.CodeDom.Compiler;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StudioFlow.Tests.Architecture;

public sealed partial class TestNames
{
    [GeneratedRegex(@"^[A-Z][A-Za-z0-9]*_Should[A-Z][A-Za-z0-9]*_When[A-Z][A-Za-z0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    private static string? Problem(string type, string method) => Pattern().IsMatch(method) ? null :
        $"[SFTEST001] {type}.{method} · Name the subject, behavior and condition as X_Should_When. " +
        "Rename the method, e.g. QueueStory_ShouldRejectTicket_WhenColumnIsIneligible. See docs/quality.md.";

    private static bool Generated(MemberInfo member) => member.IsDefined(typeof(GeneratedCodeAttribute)) ||
        member.IsDefined(typeof(CompilerGeneratedAttribute));

    // Match real compiled attributes, including Theory and derived Facts. Use
    // the SDK's portable symbols to distinguish generated partial files.
    private static string? Source(MetadataReader? symbols, MethodInfo method)
    {
        if (symbols is null)
        {
            return null;
        }

        var state = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        var body = state?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? method;
        var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(body.MetadataToken);
        var document = symbols.GetMethodDebugInformation(handle).Document;
        return document.IsNil ? null : symbols.GetString(symbols.GetDocument(document).Name);
    }

    private static bool GeneratedSource(string? file) => file is not null &&
        (file.Replace('\\', '/').Contains("/obj/", StringComparison.OrdinalIgnoreCase)
         || new[] { ".g.cs", ".g.i.cs", ".generated.cs", ".designer.cs" }
             .Any(end => file.EndsWith(end, StringComparison.OrdinalIgnoreCase)));

    // The full gate supplies the same SDK-evaluated paths used to check TRX
    // coverage. Direct, focused xUnit runs still check their own assembly.
    private static IEnumerable<Assembly> Targets(string? manifest)
    {
        var current = typeof(TestNames).Assembly;
        yield return current;
        if (manifest is null)
        {
            yield break;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var paths = JsonSerializer.Deserialize<string[]>(manifest) ?? [];
        Assert.True(paths.Contains(current.Location, comparer),
            $"[SFTEST001] Missing {current.Location} in the solution test list. Check discovery in docs/quality.md.");
        foreach (string path in paths.Where(p => !comparer.Equals(current.Location, p)))
        {
            Assert.True(File.Exists(path), $"[SFTEST001] Missing {path}. Build the solution first. See docs/quality.md.");
            var assembly = Assembly.LoadFrom(path);
            Assert.True(comparer.Equals(assembly.Location, path),
                $"[SFTEST001] {path} conflicts with {assembly.Location}. Use distinct test assembly names. See docs/quality.md.");
            yield return assembly;
        }
    }

    private static string?[] Inspect(Assembly assembly)
    {
        var path = Path.ChangeExtension(assembly.Location, ".pdb");
        using var provider = File.Exists(path) ? MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(path)) : null;
        var symbols = provider?.GetMetadataReader();
        return assembly.GetTypes().Where(t => !Generated(t))
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(method => !Generated(method) && method.IsDefined(typeof(FactAttribute), inherit: true))
            .Where(method => !GeneratedSource(Source(symbols, method)))
            .Select(method => Problem($"{assembly.GetName().Name} · {method.DeclaringType!.FullName}", method.Name))
            .Where(problem => problem is not null).ToArray();
    }

    [Fact]
    public void TestNames_ShouldExplainBehavior_WhenMethodsAreXunitTests()
    {
        var issues = Targets(Environment.GetEnvironmentVariable("STUDIOFLOW_TEST_ASSEMBLIES"))
            .SelectMany(Inspect).ToArray();
        Assert.True(issues.Length == 0, string.Join(Environment.NewLine, issues));
    }

    [Theory]
    [InlineData("src/Example.g.cs", true)]
    [InlineData("src/Partial.Generated.cs", true)]
    [InlineData("src/obj/Release/net11.0/Example.cs", true)]
    [InlineData("tests/Delivery/CheckoutTests.cs", false)]
    [InlineData(null, false)]
    public void NamingRule_ShouldCheckOnlyOwnedMethods_WhenReadingSourcePaths(string? source, bool generated) =>
        Assert.Equal(generated, GeneratedSource(source));

    [Theory]
    [InlineData("QueueStory_ShouldRejectTicket_WhenColumnIsIneligible", true)]
    [InlineData("Works", false)]
    [InlineData("QueueStory_Should_When", false)]
    [InlineData("QueueStory_ShouldFail", false)]
    public void NamingRule_ShouldIdentifyTheMethod_WhenThePatternIsMissing(string method, bool valid)
    {
        var problem = Problem("ExampleTests", method);
        Assert.Equal(valid, problem is null);
        if (valid)
        {
            return;
        }

        Assert.Contains("SFTEST001", problem);
        Assert.Contains("ExampleTests." + method, problem);
        Assert.Contains("X_Should_When", problem);
    }
}
