using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using StudioFlow.Application.Delivery;

namespace StudioFlow.Tests.Architecture;

internal static class ApplicationBoundaries
{
    private const string FeatureFiles = "StudioFlow.Application.Features.IFeatureFiles";

    // Match the type that the compiler binds, including aliases and static imports.
    // A comment, sample string, path operation or embedded guide isn't adapter I/O.
    private const string ImplicitImports = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static readonly Lazy<MetadataReference[]> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(file => Path.GetDirectoryName(file) == Path.GetDirectoryName(typeof(object).Assembly.Location))
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray());

    internal static string[] Inspect(IEnumerable<(string Path, string Text)> files, bool fixture)
    {
        var trees = files.Select(file => CSharpSyntaxTree.ParseText(file.Text, path: file.Path)).ToArray();
        // Tiny regression fixtures consume the actual compiled ports. Production
        // checks bind the complete Application source together, including partials.
        var references = fixture ? References.Value.Append(MetadataReference.CreateFromFile(typeof(IRuns).Assembly.Location))
            : References.Value;
        var compilation = CSharpCompilation.Create("BoundaryCheck", [.. trees, CSharpSyntaxTree.ParseText(ImplicitImports)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        if (!fixture && compilation.GetTypeByMetadataName("StudioFlow.Application.Delivery.IRuns") is null)
        {
            return ["[SFARCH005] src/StudioFlow.Application/Delivery/Run.cs — Cannot bind IRuns. Check the source selection and update the slice checks if the port moved."];
        }

        if (!fixture && compilation.GetTypeByMetadataName(FeatureFiles) is null)
        {
            return ["[SFARCH005] src/StudioFlow.Application/Features/Checkpoint.cs — Cannot bind IFeatureFiles. Check the source selection and update the slice checks if the port moved."];
        }

        return trees.SelectMany(tree => Problems(compilation.GetSemanticModel(tree))).Distinct().ToArray();
    }

    private static IEnumerable<string> Problems(SemanticModel model)
    {
        var tree = model.SyntaxTree;
        foreach (var import in tree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            var path = import.Name?.ToString().Replace("global::", "");
            if (path?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true ||
                path?.StartsWith("StudioFlow.Infrastructure", StringComparison.Ordinal) == true)
            {
                yield return $"[SFARCH006] {tree.FilePath} · {path}. Define a port in Application and implement it in Infrastructure.";
            }
        }
        foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
        {
            var symbol = model.GetSymbolInfo(name).Symbol;
            var type = (symbol as INamedTypeSymbol ?? symbol?.ContainingType)?.ToDisplayString();
            if (type is null)
            {
                continue;
            }

            var line = name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var location = $"{tree.FilePath}:{line}";
            if (Adapter(type))
            {
                yield return $"[SFARCH006] {location} · {type}. Define a port in Application and implement it in Infrastructure. See docs/development/backend.md.";
            }

            if (symbol is not IMethodSymbol method || Owners(type, method.Name) is not { } owners)
            {
                continue;
            }

            var caller = model.GetEnclosingSymbol(name.SpanStart)?.ContainingType?.ToDisplayString();
            var area = type == FeatureFiles ? "Features" : "Delivery";
            if (owners.Any(owner => caller == $"StudioFlow.Application.{area}.{owner}.{owner}"))
            {
                continue;
            }

            var target = owners.Length == 0 ? "the CLI activity command" : string.Join(" or ", owners);
            yield return $"[SFARCH011] {location} · {type}.{method.Name}. Route this operation through {target}. See docs/development/backend.md.";
        }
    }

    private static bool Adapter(string type) =>
        type is "System.IO.File" or "System.IO.Directory" or "System.IO.FileInfo" or "System.IO.DirectoryInfo" or
            "System.IO.FileStream" or "System.IO.FileSystemWatcher" or "System.Diagnostics.Process" or "System.Diagnostics.ProcessStartInfo" ||
        type.StartsWith("System.Net.Http.", StringComparison.Ordinal) ||
        type.StartsWith("System.Net.Sockets.", StringComparison.Ordinal);

    // A viewer or supervised draft must never acquire execution or write authority.
    private static string[]? Owners(string type, string method) => (type, method) switch
    {
        (FeatureFiles, "SavePending") => ["RecordApproval", "PrepareCheckpoint"],
        (FeatureFiles, "Prepare") => ["PrepareCheckpoint"],
        (FeatureFiles, "SaveCheck") => ["CheckDelivery"],
        (FeatureFiles, "Select") => ["SelectCases"],
        (FeatureFiles, "Activity") => [], // Only the CLI writes local activity.
        ("StudioFlow.Application.Delivery.ControlRunner.IRunnerFiles", "SaveRunnerEnabled") => ["ControlRunner"],
        ("StudioFlow.Application.Delivery.IRuns", "Add") => ["QueueStory"],
        ("StudioFlow.Application.Delivery.IRuns", "AddContinuation") => ["ControlRun"],
        ("StudioFlow.Application.Delivery.IRuns", "Update") => ["ControlRun", "DriveRun", "PublishStory", "StoryHandoff", "WatchReviews"],
        ("StudioFlow.Application.Delivery.IConversations", "Create") or
        ("StudioFlow.Application.Delivery.IConversation", "Drive" or "Connect" or "SetReviewer" or "Interrupt") => ["DriveRun"],
        ("StudioFlow.Application.Delivery.PublishStory.IStoryPublisher", "Publish") => ["PublishStory"],
        ("StudioFlow.Application.Delivery.PublishDemo.IDemoAttachments", "Attach" or "AttachToPull") => ["PublishDemo"],
        ("StudioFlow.Application.Delivery.StoryHandoff.IStoryUpdates", "ToBuild") => ["QueueStory"],
        ("StudioFlow.Application.Delivery.StoryHandoff.IStoryUpdates", "ToValidate" or "Comment") => ["StoryHandoff"],
        _ => null
    };
}

public sealed class SliceTests
{
    [Theory]
    [InlineData("using Store = System.IO.File;", "Store.ReadAllText(path);")]
    [InlineData("using static System.IO.Directory;", "CreateDirectory(path);")]
    [InlineData("", "new HttpClient();")]
    [InlineData("using System.Diagnostics;", "Process.Start(path);")]
    public void Architecture_ShouldRequireAPort_WhenAHandlerPerformsIo(string imports, string operation)
    {
        var source = $"{imports} class View {{ void Read(string path) {{ {operation} }} }}";

        var problems = ApplicationBoundaries.Inspect([("View.cs", source)], fixture: true);

        Assert.Contains(problems, p => p.StartsWith("[SFARCH006] View.cs:1") && p.Contains("Define a port"));
    }

    [Theory]
    [InlineData("global::StudioFlow.Infrastructure.Azure")]
    [InlineData("Microsoft.AspNetCore.Mvc")]
    public void Architecture_ShouldKeepHostsAndAdaptersOutsideApplication_WhenAHandlerImportsThem(string dependency)
    {
        var source = $"using Adapter = {dependency}; class Handler {{ }}";

        var problems = ApplicationBoundaries.Inspect([("Handler.cs", source)], fixture: true);

        Assert.Contains("[SFARCH006] Handler.cs", Assert.Single(problems));
    }

    [Theory]
    [InlineData("runs.Add(run)", "QueueStory")]
    [InlineData("runs.AddContinuation(run, default)", "ControlRun")]
    [InlineData("sessions.Create()", "DriveRun")]
    [InlineData("conversation.Drive(run, string.Empty, null!, null!, default)", "DriveRun")]
    [InlineData("publisher.Publish(null!, run, string.Empty, null!, default)", "PublishStory")]
    [InlineData("demos.Attach(null!, null!, string.Empty, string.Empty, default)", "PublishDemo")]
    [InlineData("demos.AttachToPull(null!, null!, string.Empty, string.Empty, null!, default)", "PublishDemo")]
    [InlineData("updates.ToBuild(null!, null!, default)", "QueueStory")]
    [InlineData("updates.ToValidate(null!, null!, default)", "StoryHandoff")]
    [InlineData("features.SavePending(null!, null!)", "RecordApproval or PrepareCheckpoint")]
    [InlineData("features.Prepare(null!, null!)", "PrepareCheckpoint")]
    [InlineData("features.SaveCheck(null!, 1, 2, null!)", "CheckDelivery")]
    [InlineData("features.Select(null!, 1, [])", "SelectCases")]
    [InlineData("features.Activity(null!, 1, string.Empty)", "the CLI activity command")]
    [InlineData("runner.SaveRunnerEnabled(false)", "ControlRunner")]
    public void Architecture_ShouldNameTheOwner_WhenAPreviewAttemptsAWrite(string action, string owner)
    {
        var source = $$"""
            using StudioFlow.Application.Delivery;
            using StudioFlow.Application.Delivery.PublishStory;
            using StudioFlow.Application.Delivery.PublishDemo;
            using StudioFlow.Application.Delivery.StoryHandoff;
            using StudioFlow.Application.Delivery.ControlRunner;
            using Files = StudioFlow.Application.Features.IFeatureFiles;
            class Preview(IRuns runs, IConversations sessions, IConversation conversation, IStoryPublisher publisher, IStoryUpdates updates,
                Files features, IRunnerFiles runner, IDemoAttachments demos)
            {
                void Show(Run run) => {{action}};
            }
            """;

        var problems = ApplicationBoundaries.Inspect([("Preview.cs", source)], fixture: true);

        Assert.Matches($@"^\[SFARCH011\] Preview.cs:\d+ .*Route this operation through {owner}\.", Assert.Single(problems));
    }

    [Fact]
    public void Architecture_ShouldAllowFeatureReads_WhenAPreviewInspectsEvidence()
    {
        const string source = """
            using StudioFlow.Application.Features;
            class Preview(IFeatureFiles files)
            {
                void Show()
                {
                    files.Shared(null!, 1);
                    files.Read(null!, 1);
                    files.Checked(null!, 1, 2);
                    files.Inspect(null!, null!, default);
                }
            }
            """;

        Assert.Empty(ApplicationBoundaries.Inspect([("Preview.cs", source)], fixture: true));
    }

    [Fact]
    public void Architecture_ShouldAllowPurePathOperations_WhenExamplesMentionAdapters()
    {
        const string source = """
            class Example
            {
                // File.ReadAllText, Directory.CreateDirectory, HttpClient
                string Name(string path) => Path.GetFileName(path) + " System.Diagnostics.Process";
            }
            """;

        var problems = ApplicationBoundaries.Inspect([("Example.cs", source)], fixture: true);

        Assert.Empty(problems);
    }
}
