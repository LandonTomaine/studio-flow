using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    private async Task<ReviewPage> CurrentReview(Scope scope, ReviewTarget target, string url, JsonElement pr,
        JsonElement[] threads, string revision, CancellationToken ct)
    {
        var linked = VerifiedRows(await api.Get(scope, url + "/workitems?api-version=7.1", ct))
            .Any(i => i.Number("id") == target.Story || i.Text("id") == target.Story.ToString());
        var iterations = VerifiedRows(await api.Get(scope, url + "/iterations?api-version=7.1", ct));
        var latest = iterations.OrderByDescending(i => i.Number("id")).FirstOrDefault();
        if (latest.Number("id") is not int iteration || iteration < 1 || iterations.Any(i => i.Number("id") is not > 0) ||
            iterations.Count(i => i.Number("id") == iteration) != 1 ||
            latest.Part("sourceRefCommit").Text("commitId") != revision ||
            !DateTimeOffset.TryParse(latest.Text("createdDate"), out var since))
        {
            throw new FlowException("The latest Azure Repos iteration cannot be matched to this PR head. Waiting for current evidence.");
        }

        var (comments, unresolved) = Feedback(pr, threads, iteration, since);
        bool approved = !unresolved && Approved(pr, threads, since);
        var builds = new List<BuildCheck>();
        foreach (var definition in target.Plan!.Definitions())
        {
            builds.Add(await new PipelineChecks(api).Read(scope, pr, revision, since, definition, ct));
        }

        var description = pr.Text("description");
        var demo = target.CurrentDemo ? DemoLink(description) : Demo(description, revision);
        return new(true, comments, revision, new(revision, linked, approved, demo, [.. builds]));
    }

    // Current delivery pins the tested head separately. Only the designated Demo link is evidence.
    private static string? DemoLink(string? description)
    {
        string? link = null;
        bool section = false;
        foreach (var line in (description ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#'))
            {
                section = line.TrimStart('#').Trim().Equals("Demo", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            string value;
            if (line.StartsWith("Demo:", StringComparison.OrdinalIgnoreCase))
            {
                value = line[5..].Trim();
            }
            else if (section || line.StartsWith("[Demo](", StringComparison.OrdinalIgnoreCase))
            {
                value = line;
            }
            else
            {
                continue;
            }

            if (value.StartsWith('[') && value.EndsWith(')') && value.IndexOf("](", StringComparison.Ordinal) is > 1 and var start)
            {
                value = value[(start + 2)..^1];
            }

            if (link is not null || !PrChecks.ValidLink(value) || VisibleActivity.Private(value) || value.Contains("](", StringComparison.Ordinal))
            {
                return null;
            }

            link = value;
        }
        return link;
    }

    private static string? Demo(string? description, string revision)
    {
        string prefix = $"Evidence {revision} ";
        var links = (description ?? "").Split('\n', StringSplitOptions.TrimEntries)
            .Where(s => s.StartsWith(prefix, StringComparison.Ordinal)).Select(s => s[prefix.Length..]).ToArray();
        return links is [var link] && PrChecks.ValidLink(link) && !VisibleActivity.Private(link) ? link : null;
    }

    private static bool Individual(JsonElement identity, Guid creator, out Guid id) =>
        Guid.TryParse(identity.Text("id"), out id) && id != Guid.Empty && id != creator &&
        identity.Part("isContainer").ValueKind != JsonValueKind.True &&
        identity.Part("isService").ValueKind != JsonValueKind.True &&
        identity.Text("descriptor")?.Split('.')[0] is not ("svc" or "aadsp" or "vssgp" or "aadgp");

    // A retained vote alone cannot prove review of this iteration. Bind the
    // live reviewer ID and vote to Azure's system event after the latest push.
    private static bool Approved(JsonElement pr, JsonElement[] threads, DateTimeOffset since)
    {
        if (pr.Part("isDraft").ValueKind != JsonValueKind.False || pr.Text("mergeStatus") != "succeeded" ||
            !Guid.TryParse(pr.Part("createdBy").Text("id"), out var creator) || creator == Guid.Empty ||
            pr.Part("reviewers").ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        bool independent = false;
        foreach (var reviewer in pr.Rows("reviewers"))
        {
            if (reviewer.Number("vote") is not (0 or 5 or 10))
            {
                return false;
            }

            bool current = reviewer.Number("vote") == 10 && Individual(reviewer, creator, out var id) &&
                threads.Any(t => Vote(t, id, since));
            if (reviewer.Part("isRequired").ValueKind == JsonValueKind.True && !current)
            {
                return false;
            }

            independent |= current;
        }
        return independent;
    }

    private static bool Vote(JsonElement thread, Guid id, DateTimeOffset since)
    {
        var properties = thread.Part("properties");
        var result = properties.Part("CodeReviewVoteResult");
        return thread.Part("isDeleted").ValueKind != JsonValueKind.True &&
            properties.Part("CodeReviewThreadType").Text("$value") == "VoteUpdate" &&
            Guid.TryParse(properties.Part("CodeReviewVotedByTfId").Text("$value"), out var voter) && voter == id &&
            (result.Text("$value") == "10" || result.Number("$value") == 10) &&
            DateTimeOffset.TryParse(thread.Text("publishedDate"), out var at) && at >= since &&
            thread.Part("comments").ValueKind == JsonValueKind.Array &&
            thread.Rows("comments").Any(c => c.Text("commentType") == "system" && c.Part("isDeleted").ValueKind != JsonValueKind.True);
    }

    private static (ReviewComment[] Items, bool Unresolved) Feedback(
        JsonElement pr, JsonElement[] threads, int iteration, DateTimeOffset since)
    {
        if (!Guid.TryParse(pr.Part("createdBy").Text("id"), out var creator) || creator == Guid.Empty)
        {
            throw new FlowException("Cannot verify PR authorship. Review feedback is held.");
        }

        var result = new List<ReviewComment>();
        bool unresolved = false;
        foreach (var thread in threads)
        {
            if (thread.Part("isDeleted").ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var status = thread.Text("status");
            if (status is "fixed" or "wontFix" or "closed" or "byDesign")
            {
                continue;
            }

            if (thread.Part("comments").ValueKind != JsonValueKind.Array || thread.Part("comments").GetArrayLength() == 0)
            {
                throw new FlowException("Review threads are incomplete. Check PR access.");
            }

            var anchor = thread.Part("pullRequestThreadContext").Part("iterationContext").Number("secondComparingIteration");
            foreach (var comment in thread.Rows("comments"))
            {
                // Azure system events (including votes) can have no thread status.
                if (comment.Part("isDeleted").ValueKind == JsonValueKind.True || comment.Text("commentType") == "system")
                {
                    continue;
                }

                if (status is not ("active" or "pending") || thread.Number("id") is not int tid || tid <= 0)
                {
                    throw new FlowException("Cannot verify the review thread status. Check the live discussion.");
                }

                var body = comment.Text("content")?.Trim();
                if (comment.Text("commentType") != "text" || string.IsNullOrWhiteSpace(body))
                {
                    throw new FlowException("Review comment data is incomplete. Check the live discussion.");
                }

                var author = comment.Part("author");
                if (!Guid.TryParse(author.Text("id"), out var user) || user == Guid.Empty)
                {
                    throw new FlowException("Cannot verify a review comment's author. Check the live discussion.");
                }

                if (!Individual(author, creator, out _))
                {
                    continue;
                }

                var version = comment.Text("lastContentUpdatedDate") ?? comment.Text("lastUpdatedDate") ?? comment.Text("publishedDate");
                if (comment.Number("id") is not int cid || cid <= 0 || !DateTimeOffset.TryParse(version, out var edited))
                {
                    throw new FlowException("Review comment version is missing. Check the live PR.");
                }

                if (body.TrimEnd('.', '!').ToLowerInvariant() is "lgtm" or "approved" or "thanks" or "thank you" or "+1")
                {
                    continue;
                }
                // A prior open discussion can still block human approval. Only
                // feedback on this iteration is actionable by the runner.
                unresolved = true;
                if (anchor is not null && anchor != iteration || edited < since)
                {
                    continue;
                }

                result.Add(new($"{tid}/{cid}/{Digest.Of(body, version!)}", VisibleActivity.Clean(body)));
            }
        }
        return ([.. result], unresolved);
    }
}
