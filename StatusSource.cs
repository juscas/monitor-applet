using System.Text.Json;

namespace MonitorApplet;

public enum Kind { Loading, Running, Ok, Fail, Review, Idle, Error }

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
    public static ItemStatus Loading(string name) => new(Kind.Loading, name, "...", "loading", null, "wait for the first update");
}

/// <summary>Turns a watched item into a status by asking GitHub through gh.</summary>
public static class StatusSource
{
    public static Task<ItemStatus> FetchAsync(WatchItem it) => it.Type switch
    {
        "workflow" => Workflow(it),
        "pr" => PullRequest(it),
        "reviews" => Reviews(it),
        _ => Task.FromResult(new ItemStatus(Kind.Error, it.Label ?? it.Type, "?", $"unknown type '{it.Type}'", null, "fix it in the config file")),
    };

    public static string DefaultName(WatchItem it) => it.Label ?? it.Type switch
    {
        "workflow" => System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? "workflow") + (it.Branch is null ? "" : ":" + it.Branch),
        "pr" => $"pr#{it.Number}",
        "reviews" => "review requests",
        _ => it.Type,
    };

    public static string DefaultTag(WatchItem it)
    {
        if (!string.IsNullOrWhiteSpace(it.Tag)) return it.Tag.Length > 3 ? it.Tag[..3] : it.Tag;
        switch (it.Type)
        {
            case "pr":
                var n = it.Number?.ToString() ?? "pr";
                return n.Length > 3 ? n[^3..] : n;
            case "reviews":
                return "rv";
            default:
                var stem = System.IO.Path.GetFileNameWithoutExtension(it.Workflow ?? "wf");
                var words = stem.Split(new[] { '-', '_', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var t = words.Length > 1 ? string.Concat(words.Take(3).Select(w => w[0])) : stem;
                return (t.Length > 3 ? t[..3] : t).ToLowerInvariant();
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

        var r = runs[0];
        long id = r.GetProperty("id").GetInt64();
        int num = r.GetProperty("run_number").GetInt32();
        var status = Str(r, "status");
        var concl = Str(r, "conclusion");
        var url = Str(r, "html_url") ?? wfUrl;
        var started = Date(r, "run_started_at");
        var updated = Date(r, "updated_at");

        if (status != "completed")
        {
            using var jd = await Gh.JsonAsync("api", $"repos/{it.Repo}/actions/runs/{id}/jobs?per_page=100");
            var (progress, step) = JobProgress(jd.RootElement.GetProperty("jobs"));
            bool queued = progress <= 0 && status is "queued" or "waiting" or "requested" or "pending";
            var word = queued ? "queued" : $"{(int)(progress * 100),3}%";
            var elapsed = started is null ? "" : " · " + Span(DateTimeOffset.UtcNow - started.Value);
            return new(Kind.Running, name, word, $"#{num} · {Trunc(step ?? (queued ? "queued" : "running"), 40)}{elapsed}", url, $"open run #{num}", progress, id);
        }

        var ago = Ago(updated);
        var took = started is not null && updated is not null ? Span(updated.Value - started.Value) : "";
        switch (concl)
        {
            case "success":
                return new(Kind.Ok, name, "passed", $"#{num} passed in {took} · {ago}", url, $"open run #{num}", 1, id);
            case "failure" or "timed_out" or "startup_failure":
                string? where = null;
                try
                {
                    using var jd = await Gh.JsonAsync("api", $"repos/{it.Repo}/actions/runs/{id}/jobs?per_page=100");
                    where = FailedAt(jd.RootElement.GetProperty("jobs"));
                }
                catch { }
                var at = where is null ? "" : " at " + Trunc(where, 40);
                return new(Kind.Fail, name, concl == "timed_out" ? "timeout" : "FAILED", $"#{num} failed{at} · {ago}", url,
                    $"open run #{num} · right-click to rerun", null, id);
            case "action_required":
                return new(Kind.Review, name, "approve", $"#{num} waiting for approval · {ago}", url, $"open run #{num} to approve", null, id);
            default:
                return new(Kind.Idle, name, concl ?? "done", $"#{num} {concl} · {ago}", url, $"open run #{num}", null, id);
        }
    }

    static (double progress, string? step) JobProgress(JsonElement jobs)
    {
        int n = 0;
        double sum = 0;
        string? current = null;
        foreach (var j in jobs.EnumerateArray())
        {
            n++;
            var js = Str(j, "status");
            if (js == "completed") { sum += 1; continue; }
            if (js != "in_progress") continue;
            if (j.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array && steps.GetArrayLength() > 0)
            {
                int total = 0, done = 0;
                foreach (var s in steps.EnumerateArray())
                {
                    total++;
                    var ss = Str(s, "status");
                    if (ss == "completed") done++;
                    else if (ss == "in_progress") current ??= $"{Str(j, "name")} / {Str(s, "name")}";
                }
                sum += (double)done / total;
            }
            current ??= Str(j, "name");
        }
        return (n == 0 ? 0 : Math.Clamp(sum / n, 0, 1), current);
    }

    static string? FailedAt(JsonElement jobs)
    {
        foreach (var j in jobs.EnumerateArray())
        {
            if (Str(j, "conclusion") is not ("failure" or "timed_out")) continue;
            if (j.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                foreach (var s in steps.EnumerateArray())
                    if (Str(s, "conclusion") is "failure" or "timed_out")
                        return $"{Str(j, "name")} / {Str(s, "name")}";
            return Str(j, "name");
        }
        return null;
    }

    static async Task<ItemStatus> PullRequest(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("pr", "view", it.Number.ToString()!, "-R", it.Repo!,
            "--json", "number,title,state,isDraft,reviewDecision,url,statusCheckRollup");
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

        if (state == "MERGED") return new(Kind.Ok, name, "merged", detail, url, "open PR");
        if (state == "CLOSED") return new(Kind.Idle, name, "closed", detail, url, "open PR");
        if (draft) return new(Kind.Idle, name, "draft", detail, url, "open PR");
        if (failing > 0) return new(Kind.Fail, name, "checks", detail, url, "open PR checks");
        if (decision == "CHANGES_REQUESTED") return new(Kind.Fail, name, "changes", detail, url, "open PR to see requested changes");
        if (decision == "APPROVED")
            return new(Kind.Ok, name, "approved", detail, url, pending == 0 ? "open PR (ready to merge)" : "open PR");
        return new(Kind.Review, name, "review", detail, url, "open PR");
    }

    static async Task<ItemStatus> Reviews(WatchItem it)
    {
        using var doc = await Gh.JsonAsync("search", "prs", "--review-requested=@me", "--state=open",
            "--json", "number,title,url,repository", "--limit", "50");
        var arr = doc.RootElement;
        int n = arr.GetArrayLength();
        var name = it.Label ?? "review requests";
        const string list = "https://github.com/pulls/review-requested";
        if (n == 0) return new(Kind.Ok, name, "clear", "nothing waiting on you", list, "open review list");
        var first = arr[0];
        var repo = first.TryGetProperty("repository", out var rp) ? Str(rp, "nameWithOwner") : null;
        var more = n > 1 ? $" (+{n - 1} more)" : "";
        return new(Kind.Review, name, $"{n} waiting", $"{repo}#{first.GetProperty("number").GetInt32()} {Trunc(Str(first, "title") ?? "", 36)}{more}",
            n == 1 ? Str(first, "url") : list, n == 1 ? "open PR to review" : "open review list");
    }

    static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static DateTimeOffset? Date(JsonElement e, string p) =>
        DateTimeOffset.TryParse(Str(e, p), out var d) ? d : null;

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h{t.Minutes:00}m" : $"{t.Minutes}m{t.Seconds:00}s";
    }

    static string Ago(DateTimeOffset? d)
    {
        if (d is null) return "";
        var t = DateTimeOffset.UtcNow - d.Value;
        return t.TotalMinutes < 1 ? "just now"
            : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}m ago"
            : t.TotalDays < 1 ? $"{(int)t.TotalHours}h ago"
            : $"{(int)t.TotalDays}d ago";
    }
}
