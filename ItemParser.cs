using System.Text.Json;
using System.Text.RegularExpressions;

namespace MonitorApplet;

/// <summary>Turns what the user pastes into a watched item.</summary>
public static partial class ItemParser
{
    [GeneratedRegex(@"github\.com/([^/\s]+/[^/\s]+)/pull/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PrUrl();

    [GeneratedRegex(@"github\.com/([^/\s]+/[^/\s]+)/actions/workflows/([^/?#\s]+)(?:\?query=([^#\s]*))?", RegexOptions.IgnoreCase)]
    private static partial Regex WorkflowUrl();

    [GeneratedRegex(@"github\.com/([^/\s]+/[^/\s]+)/actions/runs/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RunUrl();

    [GeneratedRegex(@"^([\w.-]+/[\w.-]+)#(\d+)$")]
    private static partial Regex PrShort();

    [GeneratedRegex(@"github\.com/([^/\s]+/[^/\s]+)/(?:tree|commits)/([^?#\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BranchUrl();

    [GeneratedRegex(@"^([\w.-]+/[\w.-]+)@(\S+)$")]
    private static partial Regex BranchShort();

    [GeneratedRegex(@"branch:(\S+)")]
    private static partial Regex BranchQuery();

    public const string Help = "Paste a PR link, a workflow link, a run link, owner/repo#123, owner/repo@branch, 'reviews', 'approved' or 'pending'.";

    public static async Task<WatchItem> ParseAsync(string text, string? tag)
    {
        text = text.Trim();
        tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        Match m;

        if (text.Equals("reviews", StringComparison.OrdinalIgnoreCase) || text.Equals("review-requests", StringComparison.OrdinalIgnoreCase))
            return new WatchItem { Type = "reviews", Tag = tag };

        if (text.Equals("approved", StringComparison.OrdinalIgnoreCase))
            return new WatchItem { Type = "approved", Tag = tag };

        if (text.Equals("pending", StringComparison.OrdinalIgnoreCase) || text.Equals("my-prs", StringComparison.OrdinalIgnoreCase))
            return new WatchItem { Type = "pending", Tag = tag };

        if ((m = PrUrl().Match(text)).Success || (m = PrShort().Match(text)).Success)
            return new WatchItem { Type = "pr", Repo = m.Groups[1].Value, Number = int.Parse(m.Groups[2].Value), Tag = tag };

        if ((m = BranchUrl().Match(text)).Success || (m = BranchShort().Match(text)).Success)
            return new WatchItem { Type = "branch", Repo = m.Groups[1].Value, Branch = Uri.UnescapeDataString(m.Groups[2].Value.TrimEnd('/')), Tag = tag };

        if ((m = WorkflowUrl().Match(text)).Success)
        {
            string? branch = null;
            if (m.Groups[3].Success)
            {
                var b = BranchQuery().Match(Uri.UnescapeDataString(m.Groups[3].Value.Replace('+', ' ')));
                if (b.Success) branch = b.Groups[1].Value;
            }
            return new WatchItem { Type = "workflow", Repo = m.Groups[1].Value, Workflow = m.Groups[2].Value, Branch = branch, Tag = tag };
        }

        if ((m = RunUrl().Match(text)).Success)
        {
            // A run link: watch that one run (a workflow link follows whatever runs latest).
            var repo = m.Groups[1].Value;
            using var doc = await Gh.JsonAsync("api", $"repos/{repo}/actions/runs/{m.Groups[2].Value}");
            var r = doc.RootElement;
            var file = (r.GetProperty("path").GetString() ?? "").Split('@')[0];
            return new WatchItem
            {
                Type = "run",
                Repo = repo,
                RunId = r.GetProperty("id").GetInt64(),
                Number = r.GetProperty("run_number").GetInt32(),
                Workflow = file.StartsWith(".github/workflows/") ? System.IO.Path.GetFileName(file) : null,
                Branch = r.TryGetProperty("head_branch", out var hb) && hb.ValueKind == JsonValueKind.String ? hb.GetString() : null,
                Tag = tag,
            };
        }

        throw new FormatException("That isn't a link this can follow. " + Help);
    }
}
