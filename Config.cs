using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonitorApplet;

/// <summary>
/// One thing being watched. Type is "workflow" (its latest run), "run" (one specific run),
/// "pr", "reviews" or "branch" (pings when the branch is pushed to). For a run, Number is its run number and RunId its id.
/// For a branch, SeenSha is the last commit you've looked at.
/// </summary>
public sealed class WatchItem
{
    public string Type { get; set; } = "workflow";
    public string? Repo { get; set; }
    public string? Workflow { get; set; }
    public string? Branch { get; set; }
    public int? Number { get; set; }
    public long? RunId { get; set; }
    public string? SeenSha { get; set; }
    public string? Tag { get; set; }
    public string? Label { get; set; }

    [JsonIgnore] public string Key => $"{Type}|{Repo}|{Workflow}|{Branch}|{Number}|{RunId}".ToLowerInvariant();
}

public sealed class StyleConfig
{
    public string Font { get; set; } = "Courier New, Segoe UI Symbol";
    public double FontSize { get; set; } = 13;
    public bool Bold { get; set; } = true;
    public List<string> SpinnerFrames { get; set; } = ["◜", "◠", "◝", "◞", "◡", "◟"];
    public double SpinnerOutline { get; set; } = 1.2;

    /// <summary>Font for the count badge on list statuses (reviews, approved).</summary>
    public string CountFont { get; set; } = "Consolas";
    public int SpinnerIntervalMs { get; set; } = 110;
    public string BarFilled { get; set; } = "█";
    public string BarEmpty { get; set; } = "░";
    public int BarWidth { get; set; } = 8;
    public string SymbolOk { get; set; } = "●";
    public string SymbolFail { get; set; } = "●";
    public string SymbolReview { get; set; } = "●";
    public string SymbolIdle { get; set; } = "○";
    /// <summary>A merged PR: done.</summary>
    public string SymbolMerged { get; set; } = "✔";
    public string SymbolError { get; set; } = "?";
}

public sealed class ThemeConfig
{
    public string Background { get; set; } = "#141414";
    public string Foreground { get; set; } = "#d6d6d6";
    public string Dim { get; set; } = "#6e6e6e";
    public string Border { get; set; } = "#2e2e2e";
    public string Hover { get; set; } = "#262626";
    public string Running { get; set; } = "#5aa9f0";
    public string Ok { get; set; } = "#8cc152";
    public string Fail { get; set; } = "#ed5d5c";
    public string Review { get; set; } = "#e3a43a";

    /// <summary>A merged PR, in GitHub's merged purple.</summary>
    public string Merged { get; set; } = "#a371f7";

    /// <summary>Who started a run or opened a PR, in the info box.</summary>
    public string User { get; set; } = "#c39bd3";

    /// <summary>When it started, in the info box.</summary>
    public string Time { get; set; } = "#6cc4b8";
}

public sealed class AppConfig
{
    public List<WatchItem> Items { get; set; } = [];
    public int MaxItems { get; set; } = 10;
    public int PollSeconds { get; set; } = 30;
    public int ActivePollSeconds { get; set; } = 10;
    public StyleConfig Style { get; set; } = new();
    public ThemeConfig Theme { get; set; } = new();
    public double? Left { get; set; }
    public double? Top { get; set; }

    static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorApplet", "config.json");

    public static AppConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new AppConfig();
            fresh.Save(path);
            return fresh;
        }
        AppConfig cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Opts) ?? new AppConfig();
        if (cfg.Style.SpinnerFrames.Count == 0) cfg.Style.SpinnerFrames = new StyleConfig().SpinnerFrames;
        return cfg;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}
