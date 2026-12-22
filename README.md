# Monitor applet

A one-line, terminal-style status bar for Windows that stays on top of other windows. It watches up to 10 GitHub things at once:
workflow builds, pull requests, and your review queue.

## Download

1. Install the [GitHub CLI](https://cli.github.com/) and log in once with `gh auth login`. All GitHub access goes through `gh`, so the applet needs no token of its own.
2. Download **[MonitorApplet.exe](https://github.com/juscas/monitor-applet/releases/latest/download/MonitorApplet.exe)** from the [latest release](https://github.com/juscas/monitor-applet/releases/latest) and run it. It's one file with .NET built in, so there's nothing else to install.
3. Click **`+`** on the bar and paste a PR or Actions link (see [Adding statuses](#adding-statuses)).

Windows may warn that the app is from an unknown publisher, because it isn't code-signed. Choose **More info**, then **Run anyway**.

To start it at login, put a shortcut to `MonitorApplet.exe` in `shell:startup`. To start it from the taskbar, pin the exe (or a Start menu shortcut to it). Launching it while it's already running brings the bar back instead of opening a second one.

## Build from source

Needs the .NET 8 SDK and the GitHub CLI (as above).

```powershell
git clone https://github.com/juscas/monitor-applet
cd monitor-applet
dotnet build -c Release
.\bin\Release\net8.0-windows\MonitorApplet.exe
```

To make the single-file exe that releases use: `dotnet publish -c Release -r win-x64 -o publish`.

## What it looks like

<img src="docs/features.gif" width="909" alt="A 42-second tour: the bar with new events hopping, hovering a running build, a failed build, a watched branch, a PR and the review queue, the right-click menu, adding, renaming and removing a status, dragging the bar to the top edge, and the tray icon.">

<sub>The bar, info boxes and menu are drawn by the app watching public repos (rust-lang/rust CI, cli/cli); the desktop, cursor and tray are added around them, and the review queue is filled with cli/cli PRs as an example. The spinners are running builds; the hopping dots and sweeping lines are statuses where something just happened.</sub>

- **Collapsed:** a symbol and a tag per status. PRs are tagged with their number and workflows with their initials, and you can rename any tag. A spinning arc means running, a green dot passed or approved, red failed or changes requested, amber waiting for review, purple merged, and a hollow dot idle (draft, closed or no runs). The review queue, a watched branch and your approved or pending PRs show a count in a small round badge instead of a dot.
- **Just now:** when something happens on a status (a push, a PR update, a build finishing), the tile flashes, then its dot keeps hopping and a line sweeps under it until you hover it.
- **Hover a status:** it is highlighted, and the info box shows it in full. Builds show the run's title and, while running, two lined-up bars: **run** for the whole action (steps across the jobs that run, skipped jobs left out) and **stage** for the job it is on, with the job, step and step count. Then who started it, when, how long it has run or took, and what clicking does. PRs show their author, when they were opened and last updated.
- **Click** a status to open the run or PR in your browser.
- **Order:** statuses group themselves: builds first, then PRs, then your review queue, each in the order you added them.
- **`+`** opens a text box in the bar to add a status. Enter adds it and Esc cancels.
- **Middle-click** a status to remove it.
- **Right-click** for a menu: rerun failed jobs, refresh, rename tag (edited in the bar), mark as seen (branches), remove, add a status, open or reload the config, or exit.
- **Tray icon** by the clock: its dot is the colour of the most urgent status, and its tooltip counts them. Click it to bring the bar back on screen, right-click for the menu.
- **Drag** anywhere on the bar to move it. It snaps to screen edges and expands away from the nearest edge.
- A status flashes when its state changes, for example from running to passed.

### What hovering shows

A running build: the whole run and the current job, each with its own bar.

<img src="docs/running.png" width="657" alt="Info box for a running build: run 80%, stage 76%, job 2/2, step 31/39, started by rust-bors[bot], running 4m52s">

A failed build says where it failed. Right-click it to rerun the failed jobs.

<img src="docs/failed.png" width="623" alt="Info box for a failed build: failed at Calculate job matrix, took 0m50s, finished 7m ago">

A watched branch counts and lists the PRs merged since you last looked.

<img src="docs/branch.png" width="928" alt="Info box for the cli/cli trunk branch: 5 merged, with the PR numbers and titles, pushed by BagToad 20h ago">

PRs show their state in colour: merged in purple, failing checks in red.

<img src="docs/merged.png" width="623" alt="Info box for a merged PR, in purple">
<img src="docs/pr-checks.png" width="623" alt="Info box for a PR with a failing check, in red">

Right-click for the menu:

<img src="docs/menu.png" width="291" alt="Menu: open, rerun failed jobs, refresh, rename tag, remove (middle-click), add status, refresh all, open config, reload config, exit">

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
