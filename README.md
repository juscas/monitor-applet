# Monitor applet

A one-line, terminal-style status bar for Windows that stays on top of other windows. It watches up to 10 GitHub things at once:
workflow builds, pull requests, and your review queue.

```
> ◝mb ●pr ●go ●#2814 ●#15349 ●rv +
```

- **Collapsed:** a symbol and a tag per status. PRs are tagged with their number and workflows with their initials, and you can rename any tag. A spinning arc means running, a green dot passed or approved, red failed or changes requested, amber waiting for review, and a hollow dot idle (draft, closed or no runs). The review queue and approved PRs show their count as a small round badge, the size of the spinner circle (dark number on the status colour) instead of a dot.
- **Hover a status:** it is highlighted, and the info box shows it in full. Builds show the run's title (e.g. `manual build feat/x (backend dev, profiler) +CHEATS #253`) and, while running, two lined-up bars: **run** for the whole action (steps across the jobs that run, skipped jobs left out) and **stage** for the job it is on, with the job, step and step count. Then who started it, when, how long it has run or took, and what clicking does. PRs show their author, when they were opened and last updated.
- **Click** a status to open the run or PR in your browser.
- **Order:** statuses group themselves: builds first, then PRs, then your review queue, each in the order you added them.
- **`+`** opens a text box in the bar to add a status. Enter adds it and Esc cancels.
- **Middle-click** a status to remove it.
- **Right-click** for a menu: rerun failed jobs, refresh, rename tag (edited in the bar), mark as seen (branches), remove, add a status, open or reload the config, or exit.
- **Drag** anywhere on the bar to move it. It snaps to screen edges and expands away from the nearest edge.
- A status flashes when its state changes, for example from running to passed.

## Requirements

- Windows, with the .NET 8 desktop runtime
- [GitHub CLI](https://cli.github.com/), logged in (`gh auth login`). All GitHub access goes through `gh`, so the applet needs no token of its own.

## Run

```powershell
dotnet build -c Release
.\bin\Release\net8.0-windows\MonitorApplet.exe
```

To start it at login, put a shortcut to `MonitorApplet.exe` in `shell:startup`.

## Adding statuses

Click **`+`** at the end of the bar (or right-click it and choose **add status**), paste any of these, and press Enter.
Add a word after the link to set its tag, for example `owner/repo#418 lobby`.

| Paste | Watches |
| --- | --- |
| `https://github.com/owner/repo/pull/123` or `owner/repo#123` | A PR: review requested, approved, changes requested, checks failing, merged |
| `https://github.com/owner/repo/actions/workflows/build.yml` | The latest run of that workflow, on any branch |
| `…/actions/workflows/build.yml?query=branch%3Amain` | The latest run on `main` |
| `https://github.com/owner/repo/actions/runs/123456` | That one run, tagged with its run number (`mb#248`). Add several to watch builds of the same workflow side by side |
| `owner/repo@development` or `https://github.com/owner/repo/tree/development` | Pushes to that branch. It pings (flash and a sound) on every new push and stays amber until you look; a round badge (white on red) counts the PRs merged since you last looked (kept across restarts), and hovering lists them; clicking opens what changed and marks it seen |
| `reviews` | PRs waiting on your review |
| `approved` | Your open PRs that have been approved. A white count on a green badge, and it pings when another one gets approved; clicking opens the PR (or the list when there are several) |
| `pending` | Your open PRs (drafts left out) that aren't approved yet, with a count badge; each line says who it's waiting on (or who requested changes), names in bold |

## Config

`%APPDATA%\MonitorApplet\config.json`. Edit it, then right-click the bar and choose **Reload config**. You can pass `--config <path>` to use a different file.

```jsonc
{
  "items": [
    { "type": "workflow", "repo": "owner/repo", "workflow": "unity-build.yml", "branch": "main", "tag": "ub" },
    { "type": "pr", "repo": "owner/repo", "number": 418 },
    { "type": "reviews" }
  ],
  "maxItems": 10,
  "pollSeconds": 30,        // idle statuses
  "activePollSeconds": 10,  // running builds
  "style": {
    "font": "Courier New, Segoe UI Symbol",
    "fontSize": 13,
    "spinnerFrames": ["◜", "◠", "◝", "◞", "◡", "◟"],
    "spinnerOutline": 1.2,
    "spinnerIntervalMs": 110,
    "barFilled": "█", "barEmpty": "░", "barWidth": 8,
    "symbolOk": "●", "symbolFail": "●", "symbolReview": "●", "symbolIdle": "○"
  },
  "theme": { "background": "#141414", "running": "#5aa9f0", "ok": "#8cc152", "fail": "#ed5d5c", "review": "#e3a43a", "merged": "#a371f7", "user": "#c39bd3", "time": "#6cc4b8" }
}
```

Other spinners to try in `spinnerFrames`:

- braille wide square with a trail: `["⡇⠀","⠏⠀","⠋⠁","⠉⠉","⠈⠙","⠀⠹","⠀⢸","⠀⣰","⢀⣠","⣀⣀","⣄⡀","⣆⠀"]`. Set `spinnerOutline` to 0 for braille.
- classic: `["|","/","-","\\"]`

Errors that would otherwise crash the app are written to `errors.log` next to the config.
