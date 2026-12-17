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

    [GeneratedRegex(@"branch:(\S+)")]
    private static partial Regex BranchQuery();

    public const string Help = "Paste a PR link, a workflow link, a run link, owner/repo#123, or 'reviews'.";

    public static async Task<WatchItem> ParseAsync(string text, string? tag)
    {
        text = text.Trim();
        tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        Match m;

        if (text.Equals("reviews", StringComparison.OrdinalIgnoreCase) || text.Equals("review-requests", StringComparison.OrdinalIgnoreCase))
            return new WatchItem { Type = "reviews", Tag = tag };

        if ((m = PrUrl().Match(text)).Success || (m = PrShort().Match(text)).Success)
            return new WatchItem { Type = "pr", Repo = m.Groups[1].Value, Number = int.Parse(m.Groups[2].Value), Tag = tag };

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
            // A run link: watch that run's workflow on that run's branch.
            var repo = m.Groups[1].Value;
            using var doc = await Gh.JsonAsync("api", $"repos/{repo}/actions/runs/{m.Groups[2].Value}");
            var r = doc.RootElement;
            var path = r.GetProperty("path").GetString() ?? "";
            var file = path.Split('@')[0];
            if (!file.StartsWith(".github/workflows/"))
                throw new FormatException("That run isn't from a workflow file, so it can't be followed.");
            return new WatchItem
            {
                Type = "workflow",
                Repo = repo,
                Workflow = System.IO.Path.GetFileName(file),
                Branch = r.TryGetProperty("head_branch", out var hb) && hb.ValueKind == JsonValueKind.String ? hb.GetString() : null,
                Tag = tag,
            };
        }

        throw new FormatException("That isn't a link this can follow. " + Help);
    }
}
