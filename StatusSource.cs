using System.Text.RegularExpressions;
using System.Text.Json;

namespace MonitorApplet;

/// <summary>Where a running build is: job and step names, steps done of total, that job's progress, job n of m.</summary>
public sealed record Stage(string JobName, string? StepName, int StepsDone, int Steps, double Progress, int Job, int Jobs);

public enum Kind { Loading, Running, Ok, Fail, Review, Idle, Error, Merged }

public sealed record ItemStatus(
    Kind Kind,
    string Name,
    string Word,
    string Detail,
    string? Url,
    string ClickHint,
    double? Progress = null,
    long? RunId = null)
{
    /// <summary>When the run started, or when the PR was opened.</summary>
    public DateTimeOffset? Started { get; init; }

    /// <summary>When the run finished, or when the PR was last updated.</summary>
    public DateTimeOffset? Finished { get; init; }

    /// <summary>The run's own title (its run-name), e.g. "manual build feat/x (backend dev) #253".</summary>
    public string? Title { get; init; }

    /// <summary>Who started the run, or who opened the PR.</summary>
    public string? By { get; init; }

    /// <summary>For a branch: the commit it now points at.</summary>
    public string? Sha { get; init; }

    /// <summary>For a list status (reviews, approved): how many, shown in place of the dot.</summary>
    public int? Count { get; init; }

    /// <summary>For a list of PRs (approved): which ones, as owner/repo#n, to tell when a new one joins.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>For a running build: the job and step it is on, and that job's own progress.</summary>
    public Stage? Stage { get; init; }

    public static ItemStatus Loading(string name) => new(Kind.Loading, name, "...", "loading", null, "wait for the first update");
}

/// <summary>Turns a watched item into a status by asking GitHub through gh.</summary>
public static class StatusSource
{
    public static Task<ItemStatus> FetchAsync(WatchItem it) => it.Type switch
    {
        "workflow" => Workflow(it),
        "run" => Run(it),
        "pr" => PullRequest(it),
        "reviews" => Reviews(it),
        "branch" => Branch(it),
        "approved" => Approved(it),
        "pending" => Pending(it),
        _ => Task.FromResult(new ItemStatus(Kind.Error, it.Label ?? it.Type, "?", $"unknown type '{it.Type}'", null, "fix it in the config file")),
    };

    public static string DefaultName(WatchItem it) => it.Label ?? it.Type switch
    {
        "workflow" => System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? "workflow") + (it.Branch is null ? "" : ":" + it.Branch),
        "run" => System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? "run") + (it.Branch is null ? "" : ":" + it.Branch) + $" #{it.Number}",
        "pr" => $"pr#{it.Number}",
        "reviews" => "review requests",
        "approved" => "my approved PRs",
        "pending" => "my pending PRs",
        "branch" => $"{it.Repo?.Split('/').Last()}:{it.Branch}",
        _ => it.Type,
    };

    public static string DefaultTag(WatchItem it)
    {
        if (!string.IsNullOrWhiteSpace(it.Tag)) return it.Tag.Trim();
        switch (it.Type)
        {
            case "pr":
                return it.Number is int n ? $"#{n}" : "pr";
            case "reviews":
                return "rv";
            case "approved":
                return "ap";
            case "pending":
                return "pd";
            case "branch":
                // Last part of the branch name; long ones are cut to 3 letters (development -> dev).
                var last = (it.Branch ?? "br").Split('/').Last();
                return last.Length > 8 ? last[..3].ToLowerInvariant() : last;
            default:
                var stem = System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? "wf");
                var words = stem.Split(new[] { '-', '_', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var t = words.Length > 1 ? string.Concat(words.Take(3).Select(w => w[0])) : stem;
                t = (t.Length > 3 ? t[..3] : t).ToLowerInvariant();
                // A specific run also carries its run number, e.g. mb#2634.
                return it.Type == "run" && it.Number is int rn ? $"{t}#{rn}" : t;
        }
    }

    static async Task<ItemStatus> Workflow(WatchItem it)
    {
        var name = DefaultName(it);
        var q = $"repos/{it.Repo}/actions/workflows/{Uri.EscapeDataString(it.Workflow ?? "")}/runs?per_page=1";
        if (!string.IsNullOrEmpty(it.Branch)) q += "&branch=" + Uri.EscapeDataString(it.Branch);
        using var doc = await Gh.JsonAsync("api", q);
        var runs = doc.RootElement.GetProperty("workflow_runs");
        var wfUrl = $"https://github.com/{it.Repo}/actions/workflows/{it.Workflow}";
        if (runs.GetArrayLength() == 0)
            return new(Kind.Idle, name, "no runs", "no runs yet", wfUrl, "open workflow");

        return await FromRun(it, runs[0], name, wfUrl);
    }

    /// <summary>One specific run, followed until it finishes and then kept as it ended.</summary>
    static async Task<ItemStatus> Run(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("api", $"repos/{it.Repo}/actions/runs/{it.RunId}");
        var r = doc.RootElement;
        var name = it.Label ?? $"{System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? Str(r, "name") ?? "run")}" +
            $"{(Str(r, "head_branch") is { } b ? ":" + b : "")} #{r.GetProperty("run_number").GetInt32()}";
        return await FromRun(it, r, name, $"https://github.com/{it.Repo}/actions/runs/{it.RunId}");
    }

    static async Task<ItemStatus> FromRun(WatchItem it, JsonElement r, string name, string fallbackUrl)
    {
        var wfUrl = fallbackUrl;
        long id = r.GetProperty("id").GetInt64();
        int num = r.GetProperty("run_number").GetInt32();
        var status = Str(r, "status");
        var concl = Str(r, "conclusion");
        var url = Str(r, "html_url") ?? wfUrl;
        var started = Date(r, "run_started_at");
        var updated = Date(r, "updated_at");
        var title = Str(r, "display_title") is { Length: > 0 } dt ? $"{dt} #{num}" : null;
        var actor = r.TryGetProperty("actor", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "login") : null;
        var trig = r.TryGetProperty("triggering_actor", out var ta) && ta.ValueKind == JsonValueKind.Object ? Str(ta, "login") : null;
        var by = trig is not null && actor is not null && trig != actor ? $"{actor} (rerun by {trig})" : actor ?? trig;

        // Timing (started, running for, took, finished) is added by the bar so it can tick every second.
        if (status != "completed")
        {
            using var jd = await Gh.JsonAsync("api", $"repos/{it.Repo}/actions/runs/{id}/jobs?per_page=100");
            var (progress, stage) = JobProgress(jd.RootElement.GetProperty("jobs"));
            var step = stage is null ? null : stage.StepName is null ? stage.JobName : $"{stage.JobName} › {stage.StepName}";
            bool queued = progress <= 0 && status is "queued" or "waiting" or "requested" or "pending";
            var word = queued ? "queued" : $"{(int)(progress * 100),3}%";
            return new ItemStatus(Kind.Running, name, word, $"stage: {Trunc(step ?? (queued ? "queued" : "starting"), 70)}", url, $"open run #{num}", progress, id)
            { Started = started, Title = title, By = by, Stage = stage };
        }

        ItemStatus done;
        switch (concl)
        {
            case "success":
                done = new(Kind.Ok, name, "passed", $"#{num} passed", url, $"open run #{num}", 1, id);
                break;
            case "failure" or "timed_out" or "startup_failure":
                string? where = null;
                try
                {
                    using var jd = await Gh.JsonAsync("api", $"repos/{it.Repo}/actions/runs/{id}/jobs?per_page=100");
                    where = FailedAt(jd.RootElement.GetProperty("jobs"));
                }
                catch { }
                var at = where is null ? "" : " at " + Trunc(where, 70);
                done = new(Kind.Fail, name, concl == "timed_out" ? "timeout" : "FAILED", $"#{num} failed{at}", url,
                    $"open run #{num} · right-click to rerun", null, id);
                break;
            case "action_required":
                done = new(Kind.Review, name, "approve", $"#{num} waiting for approval", url, $"open run #{num} to approve", null, id);
                break;
            default:
                done = new(Kind.Idle, name, concl ?? "done", $"#{num} {concl}", url, $"open run #{num}", null, id);
                break;
        }
        return done with { Started = started, Finished = updated, Title = title, By = by };
    }

/// <summary>
    /// Progress of the whole run, weighted by steps across the jobs that actually run (skipped jobs are left out),
    /// and the stage it is at: the running job and step, with that job's own progress.
    /// </summary>
    static (double progress, Stage? stage) JobProgress(JsonElement jobs)
    {
        double done = 0, total = 0;
        int jobCount = 0, jobIndex = 0;
        Stage? stage = null;
        foreach (var j in jobs.EnumerateArray())
        {
            var js = Str(j, "status");
            if (Str(j, "conclusion") == "skipped") continue;
            jobCount++;
            int steps = 0, stepsDone = 0;
            string? stepName = null;
            if (j.TryGetProperty("steps", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var st in arr.EnumerateArray())
                {
                    steps++;
                    var ss = Str(st, "status");
                    if (ss == "completed") stepsDone++;
                    else if (ss == "in_progress") stepName ??= Str(st, "name");
                }
            // A job whose steps aren't known yet counts as one unit.
            int weight = Math.Max(1, steps);
            total += weight;
            if (js == "completed") done += weight;
            else if (steps > 0) done += stepsDone;
            if (js == "in_progress" && stage is null)
            {
                jobIndex = jobCount;
                stage = new Stage(Str(j, "name") ?? "job", stepName, stepsDone, steps, steps == 0 ? 0 : (double)stepsDone / steps, 0, 0);
            }
        }
        if (stage is not null) stage = stage with { Job = jobIndex, Jobs = jobCount };
        return (total == 0 ? 0 : Math.Clamp(done / total, 0, 1), stage);
    }

    static string? FailedAt(JsonElement jobs)
    {
        foreach (var j in jobs.EnumerateArray())
        {
            if (Str(j, "conclusion") is not ("failure" or "timed_out")) continue;
            if (j.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                foreach (var s in steps.EnumerateArray())
                    if (Str(s, "conclusion") is "failure" or "timed_out")
                        return $"{Str(j, "name")} › {Str(s, "name")}";
            return Str(j, "name");
        }
        return null;
    }

    static async Task<ItemStatus> PullRequest(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("pr", "view", it.Number.ToString()!, "-R", it.Repo!,
            "--json", "number,title,state,isDraft,reviewDecision,url,statusCheckRollup,createdAt,updatedAt,author");
        var r = doc.RootElement;
        var title = Str(r, "title") ?? "";
        var url = Str(r, "url");
        var name = it.Label ?? $"pr#{it.Number} {title}";

        int total = 0, pending = 0, failing = 0;
        if (r.TryGetProperty("statusCheckRollup", out var roll) && roll.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in roll.EnumerateArray())
            {
                total++;
                if (Str(c, "__typename") == "StatusContext")
                {
                    var st = Str(c, "state");
                    if (st is "PENDING" or "EXPECTED") pending++;
                    else if (st is "FAILURE" or "ERROR") failing++;
                }
                else
                {
                    var co = Str(c, "conclusion");
                    if (Str(c, "status") != "COMPLETED") pending++;
                    else if (co is "FAILURE" or "TIMED_OUT" or "ACTION_REQUIRED" or "STARTUP_FAILURE") failing++;
                }
            }
        }
        var checks = total == 0 ? "no checks"
            : failing > 0 ? $"{failing} check{(failing == 1 ? "" : "s")} failing"
            : pending > 0 ? $"checks {total - pending}/{total}"
            : "checks passed";
        var detail = $"{Trunc(title, 44)} · {checks}";
        var state = Str(r, "state");
        var decision = Str(r, "reviewDecision");
        bool draft = r.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True;

        ItemStatus Pr(Kind k, string word, string hint) =>
            new ItemStatus(k, name, word, detail, url, hint) { Started = Date(r, "createdAt"), Finished = Date(r, "updatedAt"),
              By = r.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object ? Str(au, "login") : null };

        if (state == "MERGED") return Pr(Kind.Merged, "merged", "open PR");
        if (state == "CLOSED") return Pr(Kind.Idle, "closed", "open PR");
        if (draft) return Pr(Kind.Idle, "draft", "open PR");
        if (failing > 0) return Pr(Kind.Fail, "checks", "open PR checks");
        if (decision == "CHANGES_REQUESTED") return Pr(Kind.Fail, "changes", "open PR to see requested changes");
        if (decision == "APPROVED") return Pr(Kind.Ok, "approved", pending == 0 ? "open PR (ready to merge)" : "open PR");
        return Pr(Kind.Review, "review", "open PR");
    }

    /// <summary>
    /// When the thing the timing line's "… ago" counts from happened: the push, the last update, the finished run.
    /// Null for a running build, which shows how long it has run instead.
    /// </summary>
    public static DateTimeOffset? EventTime(WatchItem it, ItemStatus st) =>
        it.Type is "branch" or "approved" or "pending" ? st.Started
        : it.Type == "pr" ? st.Finished
        : st.Kind is Kind.Running or Kind.Loading or Kind.Error ? null
        : st.Finished;

    /// <summary>The event happened under a minute ago: the timing line says "just now".</summary>
    public static bool IsJustNow(WatchItem it, ItemStatus st) =>
        EventTime(it, st) is { } t && DateTimeOffset.UtcNow - t < TimeSpan.FromMinutes(1);

    /// <summary>The timing part of a status's details, worked out fresh each time so it ticks.</summary>
    public static string? Timing(WatchItem it, ItemStatus st)
    {
        if (st.Started is not { } s) return null;
        var now = DateTimeOffset.UtcNow;
        var by = st.By is null ? "" : " by " + st.By;
        if (it.Type == "branch")
            return $"pushed {Clock(s)}{by} · {Ago(s)}";
        if (it.Type is "approved" or "pending")
            return $"last updated {Clock(s)} · {Ago(s)}";
        if (it.Type == "pr")
            return $"opened {Clock(s)}{by}" + (st.Finished is { } u ? $" · updated {Ago(u)}" : "");
        if (st.Kind == Kind.Running)
            return $"started {Clock(s)}{by} · running {Span(now - s)}";
        if (st.Finished is { } f)
            return $"started {Clock(s)}{by} · took {Span(f - s)} · finished {Ago(f)}";
        return $"started {Clock(s)}{by}";
    }

    /// <summary>Local time, with the date when it isn't today.</summary>
    public static string Clock(DateTimeOffset d)
    {
        var local = d.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("MMM d HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    static async Task<ItemStatus> Reviews(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("search", "prs", "--review-requested=@me", "--state=open",
            "--json", "number,title,url,repository,author", "--limit", "50");
        var arr = doc.RootElement;
        int n = arr.GetArrayLength();
        var name = it.Label ?? "review requests";
        const string list = "https://github.com/pulls/review-requested";
        if (n == 0) return new(Kind.Ok, name, "clear", "nothing waiting on you", list, "open review list");
        var first = arr[0];
        // Who opened each PR leads its line, marked **bold** for the info box and padded so the rest lines up.
        static string Author(JsonElement pr) => pr.TryGetProperty("author", out var a) ? Str(a, "login") ?? "?" : "?";
        int width = arr.EnumerateArray().Select(pr => Author(pr).Length).DefaultIfEmpty(1).Max();
        var lines = arr.EnumerateArray().Select(pr =>
            $"**{Author(pr)}**{new string(' ', width - Author(pr).Length)}  " +
            $"{(pr.TryGetProperty("repository", out var rp) ? Str(rp, "name") ?? Str(rp, "nameWithOwner") : null)}#{pr.GetProperty("number").GetInt32()} {Trunc(Str(pr, "title") ?? "", 60)}");
        return new ItemStatus(Kind.Review, name, $"{n} waiting", Lines(lines, n),
            n == 1 ? Str(first, "url") : list, n == 1 ? "open PR to review" : "open review list") { Count = n };
    }

    /// <summary>How many PRs a list status shows in the info box, one per line, before "+N more".</summary>
    public const int ListLines = 6;

    static string Lines(IEnumerable<string> items, int total) =>
        string.Join("\n", items.Take(ListLines)) + (total > ListLines ? $"\n+{total - ListLines} more" : "");

    /// <summary>Your open PRs, drafts left out, that aren't approved yet; ones with changes requested are marked.</summary>
static async Task<ItemStatus> Pending(WatchItem it)
    {
        // One GraphQL search gives each PR's review state and who it is waiting on.
        const string q = """
            query { search(query: "is:open is:pr author:@me draft:false sort:updated-desc", type: ISSUE, first: 50) { nodes {
              ... on PullRequest { number title url updatedAt reviewDecision repository { nameWithOwner }
                reviewRequests(first: 10) { nodes { requestedReviewer { ... on User { login } ... on Team { name } } } }
                latestReviews(first: 10) { nodes { author { login } state } } } } } }
            """;
        using var doc = await Gh.JsonAsync("api", "graphql", "-f", "query=" + q);
        var prs = doc.RootElement.GetProperty("data").GetProperty("search").GetProperty("nodes").EnumerateArray()
            .Where(pr => pr.TryGetProperty("number", out _) && Str(pr, "reviewDecision") != "APPROVED")
            .ToList();

        var name = DefaultName(it);
        const string list = "https://github.com/pulls?q=is%3Aopen+is%3Apr+author%3A%40me+draft%3Afalse+-review%3Aapproved";
        if (prs.Count == 0)
            return new(Kind.Idle, name, "none", "nothing of yours is waiting on review", list, "open your PRs");

        static IEnumerable<string> Names(JsonElement pr, string conn, Func<JsonElement, string?> pick) =>
            pr.TryGetProperty(conn, out var c) && c.TryGetProperty("nodes", out var n)
                ? n.EnumerateArray().Select(pick).OfType<string>() : [];
        static string Bold(IEnumerable<string> names) => string.Join(", ", names.Select(x => $"**{x}**"));

        int nAsked = 0;
        // "#123 title", padded so the reviewer columns line up.
        string Head(JsonElement pr) => $"#{pr.GetProperty("number").GetInt32()} {Trunc(Str(pr, "title") ?? "", 40)}";
        int headW = prs.Max(pr => Head(pr).Length);
        var lines = prs.Select(pr =>
        {
            // Who it waits on, in bold; or who asked for changes.
            var waiting = Names(pr, "reviewRequests", r => r.TryGetProperty("requestedReviewer", out var rr) && rr.ValueKind == JsonValueKind.Object
                ? Str(rr, "login") ?? Str(rr, "name") : null).ToList();
            var changes = Names(pr, "latestReviews", r => Str(r, "state") == "CHANGES_REQUESTED" && r.TryGetProperty("author", out var au)
                && au.ValueKind == JsonValueKind.Object ? Str(au, "login") : null).ToList();
            if (changes.Count > 0) nAsked++;
            var who = changes.Count > 0 ? $"changes requested by {Bold(changes)}"
                : waiting.Count > 0 ? $"waiting on {Bold(waiting)}"
                : "no reviewer requested";
            return $"{Head(pr).PadRight(headW)}  · {who}";
        }).ToList();

        static string Key(JsonElement pr) =>
            $"{(pr.TryGetProperty("repository", out var rp) ? Str(rp, "nameWithOwner") : null)}#{pr.GetProperty("number").GetInt32()}";
        var first = prs[0];
        return new(Kind.Review, name, nAsked > 0 ? $"{prs.Count} pending, {nAsked} need changes" : $"{prs.Count} pending",
            Lines(lines, prs.Count),
            prs.Count == 1 ? Str(first, "url") : list, prs.Count == 1 ? $"open #{first.GetProperty("number").GetInt32()}" : "open your pending PRs")
            { Count = prs.Count, Keys = prs.Select(Key).ToList(), Started = Date(first, "updatedAt") };
    }

    /// <summary>Your open PRs that have been approved, ready to merge.</summary>
    static async Task<ItemStatus> Approved(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("search", "prs", "--author=@me", "--state=open", "--review=approved",
            "--json", "number,title,url,repository,updatedAt", "--limit", "50", "--sort", "updated");
        var arr = doc.RootElement;
        int n = arr.GetArrayLength();
        var name = DefaultName(it);
        const string list = "https://github.com/pulls?q=is%3Aopen+is%3Apr+author%3A%40me+review%3Aapproved";
        if (n == 0)
            return new(Kind.Idle, name, "none", "none of your open PRs is approved yet", list, "open your PRs") { Keys = [] };

        var keys = new List<string>();
        var lines = new List<string>();
        foreach (var pr in arr.EnumerateArray())
        {
            var repo = pr.TryGetProperty("repository", out var rp) ? Str(rp, "nameWithOwner") : null;
            int num = pr.GetProperty("number").GetInt32();
            keys.Add($"{repo}#{num}");
            lines.Add($"#{num} {Trunc(Str(pr, "title") ?? "", 60)}");
        }
        var first = arr[0];
        return new(Kind.Ok, name, $"{n} approved", Lines(lines, n),
            n == 1 ? Str(first, "url") : list, n == 1 ? $"open #{first.GetProperty("number").GetInt32()} to merge" : "open your approved PRs")
            { Keys = keys, Started = Date(first, "updatedAt"), Count = n };
    }

    /// <summary>
    /// The branch's latest commit. Anything pushed since the last commit you looked at (SeenSha) shows as new,
    /// amber, until you click it; the first look just takes the current commit as seen.
    /// </summary>
    static async Task<ItemStatus> Branch(WatchItem it)
    {
        var name = DefaultName(it);
        using var doc = await Gh.JsonAsync("api", $"repos/{it.Repo}/commits/{Uri.EscapeDataString(it.Branch ?? "")}");
        var c = doc.RootElement;
        var sha = Str(c, "sha") ?? "";
        var commit = c.GetProperty("commit");
        var msg = (Str(commit, "message") ?? "").Split('\n')[0];
        var when = commit.TryGetProperty("committer", out var cm) ? Date(cm, "date") : null;
        var who = c.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object ? Str(au, "login")
            : commit.TryGetProperty("author", out var ca) ? Str(ca, "name") : null;
        var commitsUrl = $"https://github.com/{it.Repo}/commits/{it.Branch}";

        if (it.SeenSha is null || it.SeenSha == sha)
            return new ItemStatus(Kind.Idle, name, "quiet", $"latest: {Trunc(msg, 70)}", commitsUrl, "open commits")
                { Started = when, By = who, Sha = sha, Title = $"{it.Repo}  {it.Branch}" };

        // New since you last looked: how many commits, and which PRs were merged in (merge commits, or squashes
        // ending in "(#123)"). The count lives on until you look, since it is worked out from SeenSha, which is saved.
        int count = 0;
        var merged = new List<string>();
        try
        {
            using var cmp = await Gh.JsonAsync("api", $"repos/{it.Repo}/compare/{it.SeenSha}...{sha}");
            var root = cmp.RootElement;
            count = root.TryGetProperty("ahead_by", out var ab) ? ab.GetInt32() : 0;
            if (root.TryGetProperty("commits", out var commits))
                foreach (var cmt in commits.EnumerateArray().Reverse())
                {
                    var first = (Str(cmt.GetProperty("commit"), "message") ?? "").Split('\n')[0];
                    int parents = cmt.TryGetProperty("parents", out var ps) ? ps.GetArrayLength() : 1;
                    var mm = Regex.Match(first, @"^Merge pull request #(\d+) from [^/\s]+/(\S+)");
                    var sq = Regex.Match(first, @"^(.*) \(#(\d+)\)$");
                    if (parents >= 2 && mm.Success) merged.Add($"#{mm.Groups[1].Value} {mm.Groups[2].Value}");
                    else if (parents == 1 && sq.Success) merged.Add($"#{sq.Groups[2].Value} {sq.Groups[1].Value}");
                }
        }
        catch { } // the old commit may be gone after a force-push
        string what;
        if (merged.Count > 0)
        {
            var listed = string.Join(", ", merged.Take(3).Select(m => Trunc(m, 34)));
            what = $"{merged.Count} merged: {listed}{(merged.Count > 3 ? $", +{merged.Count - 3} more" : "")}";
        }
        else what = (count > 1 ? $"{count} new commits, latest: " : count == 1 ? "new commit: " : "pushed: ") + Trunc(msg, 60);
        return new ItemStatus(Kind.Review, name, merged.Count > 0 ? $"{merged.Count} merged" : "pushed", what,
            count > 0 ? $"https://github.com/{it.Repo}/compare/{it.SeenSha[..12]}...{sha[..12]}" : commitsUrl,
            "open what changed and mark it seen")
            { Started = when, By = who, Sha = sha, Title = $"{it.Repo}  {it.Branch}", Count = merged.Count > 0 ? merged.Count : null };
    }

    static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static DateTimeOffset? Date(JsonElement e, string p) =>
        DateTimeOffset.TryParse(Str(e, p), out var d) ? d : null;

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    public static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d{t.Hours:00}h"
            : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h{t.Minutes:00}m"
            : $"{t.Minutes}m{t.Seconds:00}s";
    }

    public static string Ago(DateTimeOffset? d)
    {
        if (d is null) return "";
        var t = DateTimeOffset.UtcNow - d.Value;
        return t.TotalMinutes < 1 ? "just now"
            : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}m ago"
            : t.TotalDays < 1 ? $"{(int)t.TotalHours}h ago"
            : $"{(int)t.TotalDays}d ago";
    }
}
