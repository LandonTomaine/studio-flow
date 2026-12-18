using StudioFlow.Infrastructure;

namespace StudioFlow.Web;

public static class LocalChanges
{
    // Only invalidation signals travel down this connection. Each update rereads
    // the current Razor page, including after file replacement or a disconnect.
    public static async Task Stream(string key, int? id, string? view, HttpResponse response, Studio studio, CancellationToken ct)
    {
        var project = studio.Projects.Get(key);
        var root = project.Home;
        var folder = $"studioflow/features/{id ?? 0}";
        var paths = new Dictionary<string, string[]>
        {
            ["documents"] = new[] { "PRD.md", "TDD.md", "story.md", "cases.json", "checkpoint.json" }
                .Select(name => Path.Join(root, folder, name)).ToArray(),
            ["activity"] = new[] { "activity.json", "selection.json", "approval.json" }
                .Select(name => studio.Files.PathFor($"projects-state/{key}/{folder}/{name}")).ToArray(),
            ["git"] = [Path.Join(root, ".git", "HEAD"), Path.Join(root, ".git", "index"),
                Path.Join(root, ".git", "refs", "heads", project.Map.Trunk),
                Path.Join(root, ".git", "refs", "remotes", "origin", project.Map.Trunk), Path.Join(root, ".git", "packed-refs")],
            ["defaults"] = [studio.Files.PathFor("queue-defaults.json")],
            ["runs"] = [studio.Files.PathFor("runs/version")]
        };
        if (view is "runner" or "setup")
        {
            paths = new() { ["runs"] = paths["runs"] };
        }

        if (view == "setup")
        {
            paths["setup"] = [studio.Files.PathFor($"projects/{key}.json")];
        }

        paths["runner"] = [studio.Files.PathFor("runner/status.json")];
        paths["visibility"] = [studio.Files.PathFor("runner-visibility.json")];
        var stamps = paths.ToDictionary(x => x.Key, x => Stamp(x.Value));
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-store";
        await response.WriteAsync("retry: 2500\ndata: connected\n\n", ct);
        await response.Body.FlushAsync(ct);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(850));
        int count = 0;
        while (await timer.WaitForNextTickAsync(ct))
        {
            var changed = new List<string>();
            foreach (var (kind, files) in paths)
            {
                var stamp = Stamp(files);
                if (stamps[kind] == stamp)
                {
                    continue;
                }

                stamps[kind] = stamp;
                changed.Add(kind);
            }
            count++;
            if (count % 30 == 0)
            {
                if (view is not ("runner" or "setup"))
                {
                    changed.Add("board");
                }
                // A stalled or closed process can leave its last heartbeat unchanged.
                if (!changed.Contains("runner"))
                {
                    changed.Add("runner");
                }
            }
            if (changed.Count == 0 && count % 15 != 0)
            {
                continue;
            }

            await response.WriteAsync(changed.Count == 0 ? ": ok\n\n" : $"data: {string.Join(',', changed)}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }
    }

    private static long Stamp(string[] paths)
    {
        long stamp = 17;
        foreach (var path in paths)
        {
            try
            {
                stamp = unchecked(stamp * 31 + File.GetLastWriteTimeUtc(path).Ticks);
            }
            catch (IOException)
            {
                return -1;
            }
        }
        return stamp;
    }
}
