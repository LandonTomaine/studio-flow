using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Features;

public sealed class GitHandoffTests
{
    [Fact]
    public async Task Checkpoint_ShouldRequireExactArtifacts_WhenVerifyingFetchedTrunk()
    {
        var root = Path.Combine(Path.GetTempPath(), "studio-flow-git-" + Guid.NewGuid().ToString("N"));
        var home = Path.Join(root, "home");
        var feature = Path.Join(home, "studioflow", "features", "10");
        Directory.CreateDirectory(feature);
        async Task Git(params string[] args)
        {
            var result = await Checkout.Run(home, default, ["-c", "user.name=Studio Flow tests",
                "-c", "user.email=test@example.invalid", "-c", "commit.gpgSign=false", .. args]);
            Assert.True(result.Code == 0, args.First());
        }
        async Task Track(params string[] paths)
        {
            await Git("add", "--", paths[0]);
            foreach (var path in paths.Skip(1))
            {
                await Git("add", "--", path);
            }

            await Git("commit", "-m", "Test shared checkpoint");
            await Git("update-ref", "refs/remotes/origin/main", "HEAD");
        }
        try
        {
            var pilot = new Pilot();
            pilot.Data.Documents["PRD.md"] = "# Café · Review\n\nUnicode and exact line endings.\n";
            pilot.Ready();
            var draft = pilot.Data.Cases.Single();
            var checkpoint = pilot.Data.Shared! with
            {
                Cases = [new CaseDecision(draft.Key, draft.Fingerprint, "Evidence", 15)]
            };
            var project = Pilot.Work with { Home = home, Directories = new() { ["app"] = home } };
            var files = new FeatureFilesStore(new LocalFiles(Path.Join(root, "local")), new Checkout());
            var read = new ReadFeature(files);
            await Git("init", "-b", "main");
            await Git("remote", "add", "origin", Pilot.Remote);
            await Git("config", "core.autocrlf", "false");
            files.SavePending(project, checkpoint);
            files.Prepare(project, checkpoint);
            foreach (var (name, content) in pilot.Data.Documents.Where(d => Workflow.Required.ContainsKey(d.Key)))
            {
                await File.WriteAllTextAsync(Path.Join(feature, name), content);
            }

            var cases = Path.Join(feature, "cases.json");
            LocalFiles.Write(cases, pilot.Data.Cases);
            await Track(Path.Join(feature, "checkpoint.json"));
            var onlyReceipt = await read.Handle(project, 10, default);
            Assert.False(onlyReceipt.Shared);
            Assert.Equal("1.1", onlyReceipt.Step.Number);
            Assert.Contains(".md", onlyReceipt.Git.Problem);
            await Track(Path.Join(feature, "PRD.md"), Path.Join(feature, "TDD.md"));
            var missingCases = await read.Handle(project, 10, default);
            Assert.False(missingCases.Shared);
            Assert.Contains("cases.json", missingCases.Git.Problem);
            await Track(cases);
            Assert.True((await read.Handle(project, 10, default)).Shared);
            LocalFiles.Write(cases, new[] { draft with { Title = "Other content" } });
            await Track(cases);
            LocalFiles.Write(cases, pilot.Data.Cases);
            var localOnly = await read.Handle(project, 10, default);
            Assert.False(localOnly.Shared);
            Assert.Contains("case drafts", localOnly.Git.Problem);
            Assert.False(localOnly.ApprovedStory(11, "app", Digest.Story(pilot.Story)));
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(root)) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && Path.GetFileName(root).StartsWith("studio-flow-git-", StringComparison.Ordinal))
            {
                if (OperatingSystem.IsWindows())
                {
                    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var path in Directory.EnumerateFiles(root, "*", options))
                    {
                        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                    }
                }
                Directory.Delete(root, true);
            }
        }
    }
}
