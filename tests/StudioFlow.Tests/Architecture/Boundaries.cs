using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using StudioFlow.Application.Delivery;
using StudioFlow.Infrastructure;

namespace StudioFlow.Tests.Architecture;

public sealed class Boundaries
{
    internal static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "StudioFlow.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Run inside StudioFlow.slnx.");
    }

    private static void Rule(bool allowed, string id, string file, string found, string fix,
        string example = "docs/architecture/decisions/adr-001-local-dotnet.md")
    {
        Assert.True(allowed, $"[{id}] {Path.GetRelativePath(Root(), file)} · {found}. {fix}. See {example}.");
    }

    [Fact]
    public void Architecture_ShouldRequireInwardReferences_WhenCheckingProjects()
    {
        var folder = Path.Join(Root(), "src");
        foreach (var file in ProjectFiles(folder))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var xml = XDocument.Load(file);
            var references = xml.Descendants("ProjectReference")
                .Select(r => (string?)r.Attribute("Include") ?? "")
                .Select(path => Path.GetRelativePath(folder, Path.GetFullPath(path.Replace('\\', '/'), Path.GetDirectoryName(file)!)).Replace('\\', '/'))
                .Order(StringComparer.Ordinal).ToArray();
            string[] expected = name switch
            {
                "StudioFlow.Application" => [],
                "StudioFlow.Infrastructure" => ["StudioFlow.Application"],
                "StudioFlow.Web" or "StudioFlow.Cli" or "StudioFlow.Runner" => ["StudioFlow.Application", "StudioFlow.Infrastructure"],
                _ => throw new Xunit.Sdk.XunitException($"[SFARCH001] {file} · Define the new project’s dependency direction in ADR 001 and this check.")
            };
            var paths = expected.Select(project => $"{project}/{project}.csproj");
            Rule(paths.SequenceEqual(references), "SFARCH001", file, $"references [{string.Join(", ", references)}]",
                $"Expected [{string.Join(", ", expected)}]. Move adapter contracts inward and implementations to Infrastructure");
        }
        foreach (var file in ProjectFiles(folder).Concat(ProjectFiles(Path.Join(Root(), "tests"))))
        {
            var xml = XDocument.Load(file);
            foreach (var dependency in xml.Descendants("PackageReference"))
            {
                var package = dependency.Attribute("Include")?.Value ?? dependency.ToString();
                Rule(dependency.Attribute("Version") is null && dependency.Element("Version") is null &&
                    dependency.Attribute("VersionOverride") is null && dependency.Element("VersionOverride") is null, "SFARCH002", file, package,
                    "Use central package versions. Move the version to PackageVersion", "Directory.Packages.props");
                Rule(!dependency.ToString().Contains("MediatR", StringComparison.OrdinalIgnoreCase), "SFARCH003", file,
                    package, "Inject a plain handler directly", "src/StudioFlow.Infrastructure/Studio.cs");
            }
        }
        var sdk = Path.Join(Root(), "global.json");
        using var document = JsonDocument.Parse(File.ReadAllText(sdk));
        var pin = document.RootElement.GetProperty("sdk");
        Rule(pin.GetProperty("version").GetString() == "11.0.101" && pin.GetProperty("rollForward").GetString() == "disable" &&
            !pin.GetProperty("allowPrerelease").GetBoolean(), "SFARCH004", sdk, "SDK pin changed",
            "Restore stable 11.0.101 or agree an SDK update and revise ADR 001");
    }

    [Fact]
    public void Architecture_ShouldRejectOutwardDependencies_WhenCheckingCompiledAssemblies()
    {
        foreach (var assembly in new[] { typeof(IRuns).Assembly, typeof(Studio).Assembly })
        {
            var name = assembly.GetName().Name!;
            var project = Path.Join(Root(), "src", name, name + ".csproj");
            foreach (var reference in assembly.GetReferencedAssemblies().Select(r => r.Name!))
            {
                var local = reference.StartsWith("StudioFlow.", StringComparison.Ordinal);
                var inward = name == "StudioFlow.Infrastructure" && reference == "StudioFlow.Application";
                var web = reference.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal);
                Rule((!local || inward) && !web, "SFARCH001", project, $"compiled against {reference}",
                    "Keep host types in their host and reference Application contracts from Infrastructure");
            }
        }
    }

    [Fact]
    public void UseCases_ShouldStayFreeOfAdapters_WhenScanningApplicationBoundaries()
    {
        var root = Root();
        var application = Path.Join(root, "src", "StudioFlow.Application");
        var sources = Sources(application).Select(file => (Path.GetRelativePath(root, file), File.ReadAllText(file)));

        var problems = ApplicationBoundaries.Inspect(sources, fixture: false);

        Assert.True(problems.Length == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Web_ShouldExposeOnlyLocalPagesAndEvents_WhenCheckingHostConfiguration()
    {
        var root = Root();
        var web = Path.Join(root, "src", "StudioFlow.Web");
        var sources = Sources(web).Select(file => (Path.GetRelativePath(root, file), File.ReadAllText(file)));

        var problems = HostProblems(sources);

        Assert.True(problems.Length == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData("app.MapPost(\"/queue\", Handle);", "SFARCH007", "Razor")]
    [InlineData("app.MapGet(\"/runs\", LocalChanges.Stream);", "SFARCH007", "Razor")]
    [InlineData("app.MapGet(\"/events/{key}\", Other.Stream);", "SFARCH007", "Razor")]
    [InlineData("server.Listen(IPAddress.Any, port);", "SFARCH008", "IPAddress.Loopback")]
    [InlineData("server.ListenAnyIP(port);", "SFARCH008", "IPAddress.Loopback")]
    public void Web_ShouldIdentifyTheFileAndRemedy_WhenAnEndpointCrossesTheBoundary(string code, string rule, string fix)
    {
        const string setup = """
            server.Listen(IPAddress.Loopback, port);
            app.MapRazorPages();
            app.MapGet("/events/{key}", LocalChanges.Stream);
            """;

        var findings = HostProblems([("LocalWeb.cs", setup), ("Change.cs", code)]);

        Assert.Matches($@"^\[{rule}\] Change.cs:1 .*{fix}", Assert.Single(findings));
    }

    private static string[] HostProblems(IEnumerable<(string Path, string Text)> sources)
    {
        var problems = new List<string>();
        var foundPages = false;
        var foundListener = false;
        var streams = 0;
        foreach (var (path, text) in sources)
        {
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            if (root.DescendantNodes().OfType<SimpleNameSyntax>().Any(node => node.Identifier.ValueText == "BrowserBoard"))
            {
                problems.Add($"[SFARCH007] {path} — Keep fixture boards in tests/StudioFlow.BrowserHost.");
            }

            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var target = Method(call);
                var arguments = call.ArgumentList.Arguments;
                var location = $"{path}:{call.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                if (target == "MapRazorPages")
                {
                    foundPages = true;
                }

                if (target == "MapGet" && arguments.Count == 2 &&
                    arguments[0].Expression is LiteralExpressionSyntax { Token.ValueText: "/events/{key}" } &&
                    arguments[1].Expression is MemberAccessExpressionSyntax
                    { Expression: IdentifierNameSyntax { Identifier.ValueText: "LocalChanges" }, Name.Identifier.ValueText: "Stream" })
                {
                    streams++;
                }
                else if (target is "MapGet" or "MapPost" or "MapControllers" or "MapPut" or "MapPatch" or "MapDelete" or
                    "MapMethods" or "MapControllerRoute" or "MapGroup" or "Map")
                {
                    problems.Add($"[SFARCH007] {location} — {target}. Use Razor Page handlers and keep the local event stream as the only API.");
                }

                if (target == "Listen" && arguments.FirstOrDefault()?.Expression is MemberAccessExpressionSyntax
                    { Expression: IdentifierNameSyntax { Identifier.ValueText: "IPAddress" }, Name.Identifier.ValueText: "Loopback" })
                {
                    foundListener = true;
                }
                else if (target is "Listen" or "ListenAnyIP" or "ListenLocalhost" or "ListenUnixSocket" or "ListenNamedPipe" or "UseUrls")
                {
                    problems.Add($"[SFARCH008] {location} — {target}. Bind Kestrel only to IPAddress.Loopback.");
                }
            }
        }
        if (!foundPages || !foundListener || streams != 1)
        {
            problems.Add("[SFARCH008] src/StudioFlow.Web/LocalWeb.cs — Restore Razor Pages, one local event stream and the loopback listener.");
        }

        return [.. problems];
    }

    private static string Method(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => ""
    };

    [Fact]
    public void RazorPages_ShouldStayInTheirFeatureFolders_WhenCheckingRoutes()
    {
        var pages = Path.Join(Root(), "src", "StudioFlow.Web", "Pages");
        foreach (var (area, name, route) in new[]
        {
            ("Setup", "Settings", "/projects/{key}/settings"),
            ("Setup", "ProjectSetup", "/projects/{key}/setup"),
            ("Work", "Feature", "/projects/{key}/features/{id:int?}"),
            ("Runner", "Runs", "/projects/{key}/runs/{runId:guid?}")
        })
        {
            var page = Path.Join(pages, area, name + ".cshtml");
            Rule(File.Exists(page) && File.Exists(page + ".cs"), "SFARCH009", page,
                "Page and handler are not together", "Keep the page and code-behind in the owning feature folder",
                "docs/development/frontend.md");
            Rule(File.ReadLines(page).FirstOrDefault() == $"@page \"{route}\"", "SFARCH010", page,
                $"Expected public route {route}", "Keep the external route stable when moving the Razor files",
                "docs/development/frontend.md");
        }
    }

    private static IEnumerable<string> ProjectFiles(string path) => SourceTree(path, "*.csproj");
    private static string[] Sources(string path) => SourceTree(path, "*.cs").ToArray();
    private static IEnumerable<string> SourceTree(string path, string pattern) =>
        Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(path, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

    [Fact]
    public void Guidance_ShouldKeepTheAgreedStructure_WhenCheckingTheLocalRepo()
    {
        var root = Root();
        foreach (var file in new[] { "README.md", "AGENTS.md", "docs/README.md", "docs/product/README.md",
            "docs/product/requirements.md", "docs/development/README.md", "docs/development/backend.md",
            "docs/architecture/README.md", "docs/architecture/storage.md", "docs/acceptance.md", "docs/decisions/README.md" })
        {
            Rule(File.Exists(Path.Join(root, file)), "SFDOC001", Path.Join(root, file), "Missing project guidance",
                "Restore the agreed document", "AGENTS.md");
        }

        foreach (var (area, type) in new[] { ("product", "bdr"), ("architecture", "adr") })
        {
            var decisions = Path.Join(root, "docs", area, "decisions");
            Rule(Directory.Exists(decisions) && Directory.EnumerateFiles(decisions, type + "-*.md").Any(),
                "SFDOC002", decisions, $"Missing {type} records", "Restore the indexed decisions", "docs/decisions/README.md");
        }
        foreach (var extra in new[] { "LICENSE", "ai-rules", "agent-rules" })
        {
            Rule(!Path.Exists(Path.Join(root, extra)), "SFDOC003", Path.Join(root, extra), "Outside the local guidance structure",
                "Keep the agreed root and use the existing docs", "AGENTS.md");
        }
    }
}
