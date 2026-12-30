using System.Text.RegularExpressions;

namespace StudioFlow.Infrastructure.Codex;

// Keep counts, never commands, links or advice from tool output. Match complete
// Node/TAP, VSTest, pytest and repo-wrapper summaries rather than loose numbers.
public sealed partial class TestSummary
{
    [GeneratedRegex(@"^(?:(?:[#ℹ]\s+pass\s+|(?<wrapper>Studio Flow tests:)\s*)(?<n>[0-9]+)|Passed!\s*-\s*Failed:\s*0,\s*Passed:\s*(?<n>[0-9]+),\s*Skipped:.*|(?:=+\s*)?(?<n>[0-9]+)\s+passed(?:\s+in\s+.+)?(?:\s*=+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Summary();

    [GeneratedRegex(@"^(?:[#ℹ]\s+(?:tests|pass)\s+0\b|[#ℹ]\s+fail\s+[1-9]|Failed!|Passed!\s*-\s*Failed:\s*[1-9]|No test (?:is|matches)|(?:No|0) tests? (?:found|ran|collected|discovered)|.*\b[1-9]\d* failed\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmptyOrFailed();

    private int? passed;
    private int? wrapper;
    // The validation wrapper reports the verified TRX total after native summaries.
    private int? Total => passed == 0 ? 0 : wrapper ?? passed;

    public void Observe(ReadOnlySpan<char> output)
    {
        foreach (var line in output.EnumerateLines())
        {
            if (passed == 0)
            {
                return;
            }

            var value = line.Trim();
            if (value.Length is 0 or > 1024)
            {
                continue;
            }

            var text = value.ToString();
            if (EmptyOrFailed().IsMatch(text))
            {
                passed = 0;
                return;
            }
            var match = Summary().Match(text);
            if (!match.Success)
            {
                continue;
            }

            bool wrapped = match.Groups["wrapper"].Success;
            int total = passed ?? 0;
            if (!int.TryParse(match.Groups["n"].Value, out int n) || n <= 0 ||
                (wrapped ? wrapper.HasValue && wrapper != n : n > int.MaxValue - total))
            {
                passed = 0;
                return;
            }
            if (wrapped)
            {
                wrapper = n;
            }
            else
            {
                passed = total + n;
            }
        }
    }

    public int? Result(string? aggregate)
    {
        if (string.IsNullOrWhiteSpace(aggregate))
        {
            return Total;
        }

        int? count = Count(aggregate);
        return Total is null || count == Total ? count : null;
    }

    public static int? Count(string? output)
    {
        if (string.IsNullOrWhiteSpace(output) || output.Length > 1_000_000)
        {
            return null;
        }

        var summary = new TestSummary();
        summary.Observe(output);
        return summary.Total;
    }
}
