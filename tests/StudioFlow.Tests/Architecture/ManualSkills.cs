namespace StudioFlow.Tests.Architecture;

// Verify explicit invocation and automatic call sites. Do not execute an audit.
public sealed class ManualSkills
{
    private static bool Manual(string yaml)
    {
        var lines = yaml.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#')).ToArray();
        if (lines.Count(line => line.TrimEnd() == "policy:") != 1 ||
            lines.Count(line => line.TrimStart().StartsWith("allow_implicit_invocation:")) != 1)
        {
            return false;
        }

        return lines.SkipWhile(line => line.TrimEnd() != "policy:").Skip(1).TakeWhile(line => line.StartsWith(' '))
            .Any(line => line.TrimEnd() == "  allow_implicit_invocation: false");
    }

    [Theory]
    [InlineData("audit-docs")]
    [InlineData("audit-architecture")]
    public void ManualAudits_ShouldRequireExplicitInvocation_WhenRegistered(string name)
    {
        var root = Boundaries.Root();
        var relative = $".agents/skills/{name}/agents/openai.yaml";
        var path = Path.Join(root, relative);
        Assert.True(File.Exists(path) && Manual(File.ReadAllText(path)),
            $"[SFSKILL001] {relative} · Set policy.allow_implicit_invocation to false for manual audits. See docs/skills.md.");
        Assert.True(!File.ReadAllText(Path.Join(root, "AGENTS.md")).Contains(name, StringComparison.OrdinalIgnoreCase),
            $"[SFSKILL002] AGENTS.md · Keep {name} out of startup. Link it only from the manual section of docs/skills.md.");
    }

    [Theory]
    [InlineData("audit-docs")]
    [InlineData("audit-architecture")]
    public void ManualAudits_ShouldStayOutOfDelivery_WhenLookingForAutomaticInvocations(string name)
    {
        var root = Boundaries.Root();
        var paths = Directory.EnumerateFiles(Path.Join(root, "src/StudioFlow.Application/Delivery"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Join(root, "src/StudioFlow.Infrastructure/Codex"), "*.cs"))
            .Concat(new[] { ".agents/skills/deliver-ticket/SKILL.md", "docs/working/delivery.md", "tools/bootstrap-hook.mjs",
                "src/StudioFlow.Runner/Program.cs" }.Select(file => Path.Join(root, file)));
        foreach (var path in paths)
        {
            Assert.True(!File.ReadAllText(path).Contains(name, StringComparison.OrdinalIgnoreCase),
                $"[SFSKILL003] {Path.GetRelativePath(root, path)} · Keep {name} out of automatic delivery. See docs/skills.md.");
        }
    }

    [Theory]
    [InlineData("policy:\n  allow_implicit_invocation: false", true)]
    [InlineData("policy:\n  allow_implicit_invocation: true", false)]
    [InlineData("policy:\n  # allow_implicit_invocation: false", false)]
    [InlineData("policy:\n  unrelated:\n    allow_implicit_invocation: false", false)]
    [InlineData("policy:\ninterface:\n  allow_implicit_invocation: false", false)]
    [InlineData("policy:\n  allow_implicit_invocation: false\n  allow_implicit_invocation: true", false)]
    [InlineData("", false)]
    public void ManualPolicy_ShouldRejectAmbiguousSettings_WhenCheckingMetadata(string yaml, bool expected) =>
        Assert.Equal(expected, Manual(yaml));
}
