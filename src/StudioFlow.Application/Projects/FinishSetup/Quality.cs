using StudioFlow.Application.Features;

namespace StudioFlow.Application.Projects.FinishSetup;

public sealed record Capability(string Name, string Why, string? Signal = null);
public sealed record QualityRow(Capability Check, string Decision, string? Note, bool Suggested);
public sealed record Quality(string Target, string? Source, string? Stamp, bool Pending, QualityRow[] Rows, string? Issue = null)
{
    // Names describe capabilities. Tools and evidence come from this repo, never from a product default.
    private static readonly Capability[] List =
    [
        new("Build and types", "Catch incompatible changes before running the app.", ".csproj|tsconfig.json|.slnx|.sln"),
        new("Format and lint", "Keep changes readable and catch simple mistakes.", "lint|prettier|.editorconfig"),
        new("Unit tests", "Check a rule quickly in isolation.", ".test.|.tests.csproj|pytest"),
        new("Integration tests", "Check that the real parts work together.", "integration"),
        new("Architecture", "Keep dependencies pointing in the agreed direction.", "architecture"),
        new("OpenAPI validation", "Catch invalid endpoint definitions.", "openapi|swagger"),
        new("Breaking changes and client contracts", "Protect existing callers when an API changes.", "openapi|swagger|contract"),
        new("Component and UI behavior", "Check the user’s task in the running app.", ".tsx|.vue|.html|playwright"),
        new("Visual checks", "Spot layout changes against an approved example.", "snapshot|playwright"),
        new("Accessibility", "Check keyboard access and understandable labels.", "axe|playwright"),
        new("Database upgrades", "Check migrations against an older database.", "migration|dbcontext|schema.sql"),
        new("Dependency security", "Find known risks in packages.", "lock|.csproj|package.json"),
        new("Secret scanning", "Catch credentials before they are shared.", "gitleaks|secret-scan"),
        new("Static analysis", "Find unsafe patterns without running the app.", "codeql|analyzer|semgrep"),
        new("Container and infrastructure checks", "Catch unsafe deployment settings.", "dockerfile|.tf|.bicep"),
        new("Reproducible builds and packages", "Make the same inputs produce the same build.", "lock|global.json|dockerfile"),
        new("PR gates", "Verify the exact revision under review.", "pipeline|.azuredevops|.github/workflows"),
        new("Performance budgets", "Catch a slowdown users would notice.", "benchmark|lighthouse"),
        new("Documentation", "Keep examples and links usable.", "docs/|markdownlint")
    ];

    public static Quality Unreviewed(string target) =>
        new(target, null, null, false, List.Select(check => new QualityRow(check, "Needs review", null, false)).ToArray());

    // A small optional Markdown table lives alongside the repo's own guidance. Never execute its text.
    public static Quality Read(RepoSetup repo, string? source, string? body, string? issue = null)
    {
        var lines = (body ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('|') && l.EndsWith('|'))
            .Select(l => l[1..^1].Split('|', StringSplitOptions.TrimEntries))
            .Where(parts => List.Any(c => c.Name == parts[0])).ToArray();
        string? hash = lines.Length > 0 ? Digest.Of([source!, .. lines.Select(p => string.Join('|', p))]) : null;
        bool pending = hash is not null && repo.QualityStamp != hash;
        QualityRow Row(Capability check)
        {
            var found = lines.Where(p => p[0] == check.Name).ToArray();
            string decision = "Needs review";
            string? note = null;
            if (found is [[_, var label, { Length: > 0 } evidence]] &&
                (label is "Deferred" or "Not planned" or "Not applicable" ||
                 label == "Covered" && evidence.Split(" · ", 2) is ["Local" or "CI" or "Both" or "Team", { Length: > 0 }]))
            {
                decision = pending ? "Needs review" : label;
                note = pending ? $"Proposed {label} · {evidence}" : evidence;
            }
            else if (found.Length > 0)
            {
                note = "Check for a duplicate choice, missing reason or missing evidence.";
            }

            var detected = check.Signal?.Split('|').Any(s => repo.Inspection.Found.Any(f =>
                f.Contains(s, StringComparison.OrdinalIgnoreCase))) == true;
            return new(check, decision, note, found.Length > 0 || detected);
        }
        return new(repo.Name, source, hash, pending, List.Select(Row).OrderByDescending(r => r.Suggested).ToArray(), issue);
    }
}
