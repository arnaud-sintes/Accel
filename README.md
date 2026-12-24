# Accel — Another Claude Code Ecosystem Layer

A native Windows window around your Claude Code sessions: see what every session is doing, work in its terminal, and review what it changed, without switching tools.

![Accel with a session in the terminal, the sessions tree on the left, files and git on the right and the agent graph below](README.assets/overview.png)

*All screenshots show made-up projects and sessions.*

- [Follow your sessions](#follow-your-sessions)
- [Work in the terminal](#work-in-the-terminal)
- [Watch sub-agents](#watch-sub-agents)
- [Browse files and use git](#browse-files-and-use-git)
- [Review and edit changes](#review-and-edit-changes)
- [Preview pages, images and PDFs](#preview-pages-images-and-pdfs)
- [Install](#install)

## Follow your sessions

<img src="README.assets/sessions.png" width="300" align="right" alt="Sessions panel: folders grouped as a tree, sessions with their state, model, version and effort, and MCP and Skills counts">

Add the folders you work in with **Add root**. Accel lists every Claude Code session found under them, past and running, grouped by parent folder.

| Mark | Meaning |
|---|---|
| Turning arc | The session or a sub-agent is working |
| Violet square going round | Only a background command is still running |
| Ring | The session is open and idle |
| Pulsing amber `!`, thick outline | A permission prompt or question is waiting for your answer |
| Amber ring with a dot | The turn finished and you have not looked at it |
| Rose `×` | The turn stopped on an error and you have not looked at it |
| Faded name | The session is closed |

- A **collapsed folder** shows the same mark when a session inside it needs attention, is working, runs a command or is idle. The **agent graph** draws each running command and monitor as its own box.
- Each session shows its **model, version and effort** level.
- **Star** your favorite folders and filter the tree to them.
- The filter box narrows the tree as you type.
- Under the tree, **MCP** and **Skills** count the tools and skills the focused session has used while Accel was running.

**Right-click a folder** to create a session, open a plain terminal there, reveal it in File Explorer, favorite it, or stop monitoring it (nothing is deleted on disk).

**Double-click a session** to bring up its tab, or to resume it.

**Right-click a session** to rename it, resume it, resume it as a fork, edit its launch arguments, or remove it.

<br clear="both">

Both side panels, **SESSIONS** and **FILES** (with git), collapse to a narrow strip with the double-arrow button beside their title, leaving the room to the terminal. Accel remembers this.

## Know which session needs you

When a session waits for you, a chip such as **2 need you** appears in the title bar. Its list shows each one, oldest first, with the command or question, or the first words of the answer. Click a row to open its tab, or press `Ctrl+Shift+A` to go to the next one.

<img src="README.assets/needs-you.png" width="440" alt="List of sessions that need you: a permission request, a question, a finished turn and a failed one">

The session you are looking at is left out. Viewing a finished or failed session clears it; a permission prompt or question stays until you answer it.

While Accel is in the background, a Windows notification tells you once about each one; clicking it brings Accel forward on that session.

## Work in the terminal

Each open session gets a tab with a full terminal. Plain `cmd.exe` terminals, files, diffs and previews open as tabs too.

- Selecting a tab brings the other panels along: its folder, its git status and its sub-agents.
- Drag tabs to reorder them, and use `Ctrl+Tab` to cycle.
- Double-click a session or terminal tab to stop its process, after a confirmation. The output stays visible.
- Open tabs are restored the next time you start Accel.
- Closing a file, diff or preview tab takes you back to its session.

| Shortcut | Action |
|---|---|
| `Ctrl+=` / `Ctrl+-` / `Ctrl+wheel` | Change the font size |
| `Ctrl+0` | Reset the font size |
| `Ctrl+Shift+A` | Go to the next session that needs you |
| `Shift+Enter` | New line without sending |
| `Ctrl+C` | Copy the selection, otherwise interrupt |
| `Ctrl+V` | Paste |

### Start a session

<img src="README.assets/new-session.png" width="350" align="right" alt="Create session dialog with model, effort, permission mode and working directory">

Choose a name, model, effort level, permission mode and working directory. You can add extra CLI arguments, which are passed to `claude` as typed.

The model list and each model's effort levels come from Claude Code itself, so you see the versions your account offers. Reading the list makes no API call. If it cannot be read, Accel keeps the last one, or offers Claude Code's aliases.

<br clear="both">

## Watch sub-agents

The agent graph shows the focused session and the sub-agents it is running, each with its model, effort, duration and context use.

![Agent graph: a session connected to two running sub-agents](README.assets/agent-graph.png)

## Browse files and use git

<img src="README.assets/files.png" width="260" alt="Files panel with a type label on each file"> <img src="README.assets/git.png" width="260" alt="Git panel with branch, staged changes and changes">

Both panels follow the folder you are looking at.

**Files**
- Double-click a file to open it in a tab.
- Right-click to create, rename, move or delete (to the Recycle Bin, or permanently).
- Office documents, archives and other files open with **Open with default app**. Programs, scripts, installers and shortcuts are never offered.

**Git**
- Stage, unstage, discard, commit, push, pull and switch branches.
- Double-click a change to see it side by side.
- Merge conflicts get their own group, with **Accept ours**, **Accept theirs** and **Mark resolved**, and **Continue** or **Abort** for the operation in progress.

## Review and edit changes

![Side-by-side diff of a modified file](README.assets/diff.png)

Text files are editable in place, with syntax highlighting and line numbers. In a diff of an unstaged change, you edit the **After** side.

- Saving keeps the file's encoding, BOM and line endings.
- If a session changes a file you have open, an unmodified tab reloads by itself. A modified one asks what to keep.
- Closing with unsaved changes asks first.
- Markdown files have a rendered preview.

| Shortcut | Action |
|---|---|
| `Ctrl+S` | Save |
| `Ctrl+Z` / `Ctrl+Y` | Undo / redo |
| `Ctrl+F` | Find, with match case and whole word |
| `F3` / `Shift+F3` | Next / previous match |
| `Esc` | Close the find bar |

## Preview pages, images and PDFs

When a session started by Accel makes something for you to look at, such as a mockup, a diagram or an image, it shows it inside Accel without being asked. You can also ask: **"open a tab with the mockup you just generated"**.

![A mockup in the preview panel, beside the session that made it](README.assets/preview-panel.png)

Or in a full-width tab:

![An HTML mockup shown in a preview tab](README.assets/preview.png)

- Supports HTML, SVG, PNG, JPEG, GIF, WebP, BMP, ICO and PDF.
- The file appears in the right panel, which has a switch between the project (folder icon) and the preview (eye icon). Ask for a tab to get a full-width one.
- The panel switches to PREVIEW only for the session you are looking at. Other sessions get a dot on their tab.
- You can also right-click a file and choose **Open preview** (a tab) or **Show in side panel**. Images and PDFs open on double-click.
- A preview reloads when the file changes.
- A previewed page can run scripts, but it only reads files from its own folder and below. It has no network access, pop-ups or downloads, and pages from different folders share no stored data.
- A tab requested by a session comes to the front only if you are looking at that session.

## Install

Download the installer or the portable zip from the [latest release](https://github.com/arnaud-sintes/Accel/releases/latest). No .NET runtime is needed.

You need:
- Windows 10 1809 or later, or Windows 11
- [Claude Code](https://claude.com/claude-code), installed as a native executable
- The WebView2 runtime (usually already present)

Run `accel.exe doctor` to check the last two.

### What Accel changes on your machine

At startup, Accel:
- adds its hooks and status line to `%USERPROFILE%\.claude\settings.json`, so Claude Code can report what sessions are doing. An existing status line keeps working.
- writes a skill to `%USERPROFILE%\.claude\skills\accel-preview\`, so sessions can open previews.
- listens on `127.0.0.1:40010`, on this machine only, and accepts session events only from its own hooks.

Its own settings live in `%USERPROFILE%\.claude\accel-*.json`. `accel.exe --uninstall` removes the hooks and the skill, and restores your status line.

## Command line

| Command | What it does |
|---|---|
| `accel` | Start Accel |
| `accel --port <n>` | Use another port |
| `accel --verbose` | Print diagnostic output |
| `accel open <file> [--tab]` | Show a file in the side panel of the asking session, or in a preview tab |
| `accel doctor` | Check the prerequisites |
| `accel --uninstall` | Remove the hooks and the preview skill |

The `notify`, `statusline` and `subagent-statusline` commands are called by Claude Code itself.

## Build from source

Requires the .NET 10 SDK (version pinned in `global.json`).

```powershell
dotnet build accel.sln     # build
dotnet test accel.sln      # run the tests
.\publish.ps1              # self-contained executable, zip and installer
```

The installer is built only if Inno Setup 6 is installed.

To work on the code, start with [CLAUDE_ARCHITECTURE.md](CLAUDE_ARCHITECTURE.md), [CLAUDE_DESIGN.md](CLAUDE_DESIGN.md) and [CLAUDE_ENV.md](CLAUDE_ENV.md).
