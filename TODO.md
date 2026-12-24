# Accel — roadmap and execution plan

The single place for what is planned next and in which order. Update it as work lands: tick the boxes, record decisions, move finished items to **Done**.

Priority: **the preview side panel (item 7) is the number one feature**, ahead of turn review; the AGENT GRAPH bug under **Small known issues** comes right after it.

Status: **item 6 (0.7.20) and step A (0.7.21) are built; items 1 to 5 and step B (B1–B3) is built in 0.7.22.** Items 1 to 5 were designed independently by three agents (Fable 5.2, Opus 5.6, Sonnet 5.6) against 0.7.17 and Claude Code 2.1.357, then merged here; item 6 was designed afterwards without that review. Tags: **[T]** tested in isolation by at least one agent (throwaway repositories, Claude Code against a fake API), **[D]** official documentation, **[?]** not verified. Accel itself was never run for these tests.

## Execution order

| Step | What | Size | Needs |
|---|---|---|---|
| A | ~~[Fix bugs the features would stand on](#a-fix-first)~~ done in 0.7.21 | S | — |
| B | ~~[Trustworthy events and session status](#b-shared-foundations) (B1–B3)~~ done in 0.7.22 | M | A |
| C | ~~[Shells count as activity](#6-running-shells-and-background-tasks)~~ done in 0.7.20, ahead of B3 | S | — |
| D | [Needs-you inbox](#2-needs-you-inbox) (D1–D4 done, published in 0.7.24) | M | B |
| 1 | [Preview side panel](#7-preview-side-panel), with the segmented switch (B6) | M | — |
| 2 | AGENT GRAPH concurrency and flicker ([Small known issues](#small-known-issues)) | ? | — |
| E | [Turn record](#b-shared-foundations) (B4) | M | B |
| F | [Turn review](#1-turn-review) | L | E |
| G | [Proof of done](#5-proof-of-done) (shell boxes done in 0.7.20) | M | F for automatic runs |
| H | [Parallel lanes](#4-parallel-lanes) | L | F |
| I | [Search across sessions](#3-search-across-sessions) | M | nothing; can fill any gap |

## Rules for every feature

- **Design consistency.** Follow `CLAUDE_DESIGN.md`: same panel buttons, hover and hand cursor, no side bars, activity marks reused.
- **One switcher.** GIT ↔ TURNS and AGENTS ↔ LANES use the same two-segment header control.
- **Accel writes nothing into a user's repository** except what the user asks for (commit, stage, lane). No snapshot refs, no objects.
- **Repository content cannot configure Accel.** Commands and settings come from Accel's own files only. A check still *runs* the repository's code: see item 5.
- **Sessions outside Accel** are shown, but anything that types into a terminal is disabled for them.
- Every step ships with tests and updates `CLAUDE_ARCHITECTURE.md`; visible changes update `README.md`.

---

## A. Fix first

Present in 0.7.17, fixed in 0.7.21 (`tests/accel.Tests/FixFirstTests.cs`, each test seen failing first).

| # | Bug | Fix | Evidence |
|---|---|---|---|
| A1 | The status line (every 5 s) rebuilds the session and erases the "waiting" mark and `Ended` | Merge into the existing snapshot under the lock | [T] two agents |
| A2 | Accented characters are garbled in hook payloads (`notify` reads the console code page) | Read standard input as bytes and post them unchanged | [T] one agent |
| A3 | Accented characters are garbled in the committed side of a diff | Read git's output as bytes, decode with `FileTextCodec` | [T] one agent |
| A4 | A conflicted pull reads as a plain failure: git prints `CONFLICT` on stdout, Accel looks in stderr | Check both | [?] git tested, Accel side read only |
| A5 | Background `git status` can collide with the session's git, and runs a repository's `fsmonitor` and hooks | `--no-optional-locks`, disable hooks and `fsmonitor` for unattended reads, use `-z` output | [T] one agent |

**Done when:** the five tests pass (they do) and a release is out (0.7.24).

---

## B. Shared foundations

**B1. Don't stall Claude Code when Accel is closed.** *(done)* A closed local port takes about 2 s to refuse on Windows [T]. Accel holds a named mutex per port; `notify` and the status-line commands send nothing when it is absent. The status line is still printed. Side effect: a newer hook command next to an older running Accel drops its events.
*Done when:* with Accel closed, `notify` returns in under 100 ms and opens no connection. *Measured on 0.7.22: no connection, about 150 ms (mostly the program starting) against 2.16 s before.*

**B2. Authenticate events.** *(done)* The hook commands send the per-start token, filed by port; the server refuses a bad token, any `Origin` and a `session_id` that is not a plain name (Kestrel already caps the body at 30 MB). **Still to do, with the first feature that runs git or a command from an event:** `cwd` must lie in a configured root or one of its lanes.
*Done when:* a forged POST gets 403 and changes nothing; live sessions still report.

**B3. Session status monitor.** *(done; nothing shows `waiting` until step D. Not done: `claude agents --json` as a live fallback, it is only the `doctor` check)* `~/.claude/sessions/<pid>.json` reports `busy`, `idle`, `shell`, and `waiting` with a `waitingFor` reason, and changes at once [T]. New `Orchestration/SessionStatusMonitor.cs`: file watcher plus a 2 s poll, dead processes ignored, unknown values never read as idle. The file is not a documented interface; `claude agents --json` is [D], so use it in `accel doctor` to detect drift, and as the fallback.
*Done when:* torn, stale and unknown files are covered by tests, and a live permission prompt is seen within 1 s.

**B4. Hooks and turn record.**
- Add to `AccelHookSpec`, each version-gated: `UserPromptSubmit`, `PermissionRequest` (observe only), `StopFailure`, `Interrupt` (2.1.335+). Async where Claude Code allows it.
- Kestrel threads only enqueue into one channel; a single consumer updates the stores.
- `TurnTracker` (pure state machine, keyed by session and `prompt_id`): `Stop` alone does **not** end every turn. Esc and denial give `Interrupt`, API errors `StopFailure`, a killed terminal gives nothing [T]. A message queued mid-turn repeats the `prompt_id` [T]. `Stop` can repeat; the last one wins. `Stop` with `background_tasks` means paused.
- Stored as JSON lines under `%LOCALAPPDATA%\Accel\turns\`, deleted with the session.

*Done when:* tests replay normal, queued, Esc, denial, API error, killed terminal and out-of-order events.

**B5. Send text to a session** (`SessionMessageSender`, needed from F4 on).
- Only for a terminal Accel owns, status exactly `idle`, and only on a click.
- Type a fixed first line, then paste: a message must never start with `/`, `!` or `#` [T].
- Strip control characters, including the paste terminator.
- A half-typed draft would be sent with the message: stash it first with Ctrl+S, which Claude Code restores [T] (rebound keys [?]).
- Confirm by the matching `UserPromptSubmit`; otherwise say "not confirmed" and never retry.

One agent preferred writing the message to a scratchpad file and typing one line naming it, because long pastes reach the model marked as pasted. Keep it as the fallback.
*Done when:* three comments arrive as one prompt and an existing draft survives.

**B6. Segmented header switch.** One control in `Theme.xaml`, keyboard accessible, last choice saved per panel.

---

## 1. Turn review

**Purpose:** check exactly what one prompt changed, and send corrections back without retyping file names and lines.

### In the interface

The bottom-right panel gets a switch. **GIT** stays as it is; **TURNS** lists the focused session's turns, newest first.

```
[ GIT | TURNS ]  Retry queue for webhooks
▾ 3  "cap the delay at 5 minutes"        +6  −1    ✓
     src/webhooks/backoff.ts                  M
▸ 2  "add a dead-letter queue"          +48  −3    ✗
▸ 1  "retry failed webhooks"            +92  −10
```

- Double-click a file: a side-by-side diff, **before the turn** against **after the turn**, both read-only.
- Click a line margin to comment. **Send 3 comments** sends one prompt with path, line, the quoted line and each comment.
- A running turn shows the turning arc; a turn that overlapped another session in the same folder says so.

### Design

- **Not** a temporary index with refs in the repository, as first proposed: `git push --mirror` then publishes the snapshots, untracked `.env` included, and repository filters and hooks run [T].
- `SnapshotStore`: one bare repository per work tree under `%LOCALAPPDATA%\Accel\snapshots\`, borrowing the project's objects through `alternates`, with its own persistent index seeded by copying the user's. The user's `.git` stays byte-identical [T]. About 0.5–1.3 s on 20,000–40,000 synthetic files, against 9–55 s from an empty index [T].
- The repository's configuration is never read; only line-ending and case settings are mirrored. Hooks and `fsmonitor` off.
- Skip untracked files over 10 MB and `.claude/worktrees/`. Report locked files as "incomplete".
- Snapshots are taken in the background. If a file was written before the "before" snapshot finished, the turn is marked **approximate**.
- New tab kind `TurnDiff` with its own identity: today diff tabs are keyed by file path and would collide.
- `GitCommandRunner` needs an environment parameter and must drop inherited `GIT_*` variables.
- Keep 50 turns per work tree; delete refs, then prune.

### Execution plan

| # | Step | Done when |
|---|---|---|
| F1 | `SnapshotStore` and a smoke command with timings | Staged, untracked, ignored, rename, accents, locked file, no-commit and linked-worktree cases pass; `.git` unchanged by hash; hooks and filters never fire |
| F2 | Connect to the turn record; retention | A day of real use: no prompt delayed, store size acceptable |
| F3 | TURNS list and read-only turn diff (**first release**) | Totals match `git diff --stat` on the same trees |
| F4 | Line comments and Send (needs B5) | Comments arrive as one prompt; refused while busy or waiting |
| F5 | Revert one file | Refuses if unsafe; later edits survive (`git merge-file`); CRLF and BOM preserved; a snapshot is taken first |

**Spikes:** timing on your largest repository; Git LFS; antivirus cost.
**Limits to show:** this is *everything that changed in the folder during the turn*, including your own edits; nested repositories and submodules are not tracked; non-git folders have no turns.

---

## 2. Needs-you inbox

**Purpose:** know at once which session is waiting for you, and why.

### In the interface

```
Accel  v0.8                                     ( ◉ 2 need you ▾ )   ─ □ ✕
                  ┌──────────────────────────────────────────────────────┐
                  │ ◉ Release notes draft   Permission: npm test   4 min │
                  │ ◉ Invoice PDF export    Finished: "Done, 3 …"  1 min │
                  └──────────────────────────────────────────────────────┘
```

Click a row to focus its tab; `Ctrl+Shift+A` cycles, oldest first. The chip is hidden when nothing waits. Tree, tabs and collapsed folders keep the amber mark.

### Built (D1–D3, 0.7.23)

Decided: finished sessions count in the chip; the mockup was approved first. `Stop` and the new `StopFailure` and `PermissionRequest` hooks carry the text; the hooks are not version-gated. The user's own notification hook was removed, so there was no desktop notification until D4 (0.7.24): a `NotifyIcon` balloon, on by default, turned off from Windows notification settings. Confirmed in real use: it appears and the click opens the session.

Confirmed in real use: a question and a finished turn. Still to check: a permission prompt, a plan approval, a failed turn. The literal `waitingFor` values are unknown. Preview and markdown views do not pass `Ctrl+Shift+A` on.

### Design

- **State** from the status monitor (B3), **detail** from `PermissionRequest` (command, question). Not `Notification`: it is about 6 s late and does not say when a prompt was answered [T]; keep it only as a fallback.
- `AttentionTracker` (pure, its own store, not on `SessionSnapshot`): permission, question, finished, failed.
- Viewing a session clears *finished* and *failed*, never a pending permission or question.
- Leave out the session you are looking at, and wait 1.5 s before showing an item so quick answers don't flash.
- Command text is untrusted: one plain line, control characters stripped.
- `Ctrl+Shift+A` also needs a handler in `terminal.js`: WebView2 keys never reach WPF. The preview tab has no such bridge yet.

### Execution plan

| # | Step | Done when |
|---|---|---|
| D1 | Amber "needs you" state in tree, tabs and folders | A permission prompt turns amber within 2 s and clears within 2 s of the answer |
| D2 | Title-bar chip, list, shortcut | Right count with three sessions blocked; shortcut works from a terminal |
| D3 | Command and question text, finished and failed rows | A row shows the pending command |
| D4 | Desktop notification when Accel is in the background | One per item, click focuses the session; off by default if you already have a notification hook. Try `NotifyIcon` before real toasts, which need an app identity [?] |
| D5 | *Optional:* Allow / Deny from the list | A blocking `PermissionRequest` command. The terminal prompt stays usable while it waits [T]. Show the full command, offer no "always allow" |

---

## 3. Search across sessions

**Purpose:** find where something was decided or changed, then pick that session up again.

### In the interface

`Ctrl+Shift+F`, or **Search inside sessions** under the SESSIONS filter box, opens a **Search** tab. A result opens the conversation read-only at that point, with **Resume** and **Resume as fork**. In FILES and GIT, **Sessions that changed this** filters it to one file.

```
[ socket timeout                              ]  Folder: all ▾   Since: any ▾
harvest-api · Retry queue for webhooks · 12 Dec
   "…raised the socket timeout to 30 s because the proxy …"
```

### Design

- **No database.** Conversation text is about 1% of transcript size: loading it all took under 1 s on a warm cache, and a linear scan is instant [T]. Load into memory when the tab first opens, keep up to date from the last byte read, free after 10 minutes. No new dependency and no second copy on disk. If a cold start proves slow, add a per-session text extract; SQLite only beyond about 500 MB of text.
- Keep prompts, answers, commands and edited paths; not tool output; sub-agent transcripts off by default.
- The reader treats transcripts as hostile: no raw HTML, no remote images, no navigation.
- The transcript format is internal [D]: skip what cannot be parsed.
- Claude Code deletes transcripts after 30 days by default [D]: say so in the tab.

### Execution plan

| # | Step | Done when |
|---|---|---|
| I1 | Text store and a smoke command with timings | Partial lines, truncation and bad lines handled; memory and cold-start time recorded |
| I2 | Search tab | First results within 1 s warm; typing never blocks |
| I3 | Conversation view, Resume, Fork | Opens at the match; HTML shows as text |
| I4 | Sessions that changed this | Finds tool edits; shell changes too once turns exist |

---

## 4. Parallel lanes

**Purpose:** run several tasks on one repository without them overwriting each other.

### In the interface

Create session gets **Work in a separate lane** with a **lane name**; the branch is `worktree-<name>`.

```
[ AGENTS | LANES ]  harvest-api
 main ●───────────●──────────────────●
        \
         ├─ retry-queue   2 commits · 3 changes   ◌ working   [Review] [Merge] [Discard]
         └─ pdf-export    0 commits · 5 changes   ○ idle      [Review] [Merge] [Discard]
```

FILES, GIT and TURNS follow the lane. In SESSIONS the session stays under its project with a branch chip.

### Design

- `claude --worktree <name>`. By default it starts from **`origin/main`**, not your local commits [T]: pass `worktree.baseRef: "head"` through `--settings`.
- Refuse an existing lane or branch name: reusing one can overwrite its commits [D].
- Add `/.claude/worktrees/` to `.git/info/exclude`, with consent: otherwise **Stage all** in the main folder stages lanes as embedded repositories [T].
- Ignored files such as `.env` are copied only if listed in `.worktreeinclude` [T]; packages still need restoring.
- Panels follow the session's live folder from the status line; today the first folder seen is cached for good.
- Git is the source of truth (`worktree list --porcelain -z`).
- **Merge:** idle lane, clean main folder, preview with `git merge-tree`, say that uncommitted lane work is not merged, conflicts go to the existing view.
- **Discard** can half-delete a lane on Windows if a file is held open [T]. Order: close the session; list what will be lost; snapshot; rename the folder (fails cleanly if anything holds it); unlock; remove; delete links before recursing; delete the branch only if merged or ticked.

### Execution plan

| # | Step | Done when |
|---|---|---|
| H1 | Follow the session's live folder; show existing worktrees | A hand-made worktree groups correctly and the panels follow it |
| H2 | LANES list, read-only | Matches `git worktree list`, locked and missing lanes included |
| H3 | Create a lane from the dialog | It contains your local commit; **Stage all** in main ignores it |
| H4 | Discard | Held file, process inside, junction and lock are tested; never half-deleted |
| H5 | Merge with preview | Clean, conflict, dirty main and uncommitted lane are tested |
| H6 | Warning when two sessions in one folder edit the same file | Says "may": shell edits are missed |

**Spikes:** `baseRef` when your settings already define `worktree`; resuming a lane session; what remains after Accel closes a lane's terminal (the lock stays [T]).

---

## 5. Proof of done

**Purpose:** see whether a change really builds and passes, without testing each session by hand.

> A check such as `dotnet test` **runs code the agent has just written, outside Claude's permission prompts**. That is why **Run check now** is the default and automatic runs are opt-in per folder, with a dialog that says so.

### In the interface

Right-click a folder → **Set check command…**. The session row, tab and turn show running, ✓ or ✗, grey once files change. A red mark opens the output, with **Send failure to session**.

### Design

- Command stored in `%LOCALAPPDATA%\Accel\checks.json`. **Not** in `RootFoldersConfig`: it can read a `folder.json` from the current folder, which a repository could supply.
- New `CheckRunner`, not `ShellCommandRunner`, which has no working directory and lost all output when a child process outlived the command [T]: its own job object, output streamed to a capped log, time limit, `CLAUDE*` and `ANTHROPIC*` variables removed.
- Automatic run only after a turn that ended normally, changed files, left no background task and stayed idle 3 s. One per work tree; a new prompt cancels.
- **Green only if nothing moved:** exit code 0 and the same snapshot before and after. Otherwise "passed on changing files", in grey.
- Failure output is sent only on a click: it can carry instructions.

### Execution plan

| # | Step | Done when |
|---|---|---|
| G1 | `CheckRunner` and a smoke command | Full output with a surviving grandchild; nothing left after a timeout; large output stays capped |
| G2 | Setting, **Run check now**, output tab | Works without turn records |
| G3 | Marks and stale state (needs F1) | Editing a file greys the mark |
| G4 | Automatic run, opt-in | Never after an interrupted turn or with background tasks |
| G5 | **Send failure to session** (needs B5) | Nothing is sent without a click |

---

## 6. Running shells and background tasks

**Purpose:** a session with a command still running must not look idle. **Built in 0.7.20** (2026-12-23).

- A turn or sub-agent shows the spinner; a command alone shows its own mark (a violet square going round since 0.7.23; a pulsing `>_` before), in SESSIONS, tabs and collapsed folders. Rename stays refused.
- State comes from the status file's `shell` [T, seen on 2.1.357]; boxes come from the transcript (`BackgroundTaskReader`): `backgroundTaskId` starts a task, `<task-notification>` or TaskStop ends it, and an `idle` status clears all. No hook needed.

| # | Step | State |
|---|---|---|
| 6.1 | Mark for a running command | Done |
| 6.2 | Follow background tasks in the transcript | Done |
| 6.3 | Command and monitor boxes in AGENT GRAPH | Done |

Still open:
- [ ] Commands started by a sub-agent get the mark but no box.
- [ ] Check what status Claude Code reports while only a monitor runs.
- [ ] B3 should take over the small status watcher added for this.

---

## 7. Preview side panel

The right panel switches between **PROJECT** (files and Git, as today) and **PREVIEW** (what the focused session last showed: mockup, image, PDF). Number one priority. Design audited independently by two agents (Opus, Fable).

### Agreed design

- One mode for the whole panel, not one per session, so the terminal does not resize on every session switch.
- The terminal keeps at least 80 columns.
- The panel switches by itself only if the sending session's tab is selected and focus is not in the right panel; otherwise the tab gets a mark, not in the "needs you" amber. A collapsed panel stays collapsed and its rail is marked.
- Items are files, not versions (one entry per path). The list is kept in memory only.
- A session without a tab in Accel keeps opening a preview tab. `accel open --tab` asks for a full tab (full-page mockups), and a preview tab offers **Show in side panel**.
- Sessions Accel starts get an `ACCEL_TAB_ID` variable, so a preview still reaches the right tab after `/clear`.
- No click in a preview answers the session.

### Execution plan

- [x] P1: the panel and the PROJECT / PREVIEW switch, filled on request only (0.7.30, not tried in real use yet).
- [x] P2: what a session shows appears in it, with the marks. Built with P1, since a file sent to a
      session you are not looking at needs a mark.
- [ ] P3: the skill lets sessions Accel starts send previews without being asked, once the panel has been used for a few days.

## Decisions for you

| Question | Suggestion |
|---|---|
| Snapshots copy untracked, non-ignored files (possibly secrets) to `%LOCALAPPDATA%`. On by default? | On, removed with the session or after 30 days |
| Automatic checks at all? | Opt-in per folder |
| Send comments at once, or paste and let you press Enter? | At once, with confirmation |
| Lane base: your local commit or `origin/main`? | Local, stated in the dialog |
| May Accel add one line to `.git/info/exclude` for lanes? | Yes, asked once |
| Should *finished* sessions count in the "need you" chip? | Yes, cleared on view |
| Allow / Deny from Accel? | Not for now |

## Ideas kept for later

- **Usage limits gauge** (S): 5-hour and weekly use in the title bar, from the status line's `rate_limits` (subscription plans only).
- **Backlog per project** (M): prompts queued while sessions are busy.

## Small known issues

- [ ] To dig later: in the AGENT GRAPH, sub-agents running at the same time do not all appear, side by side, as children of the main session (it did before, the user believes). Concurrent shells are suspected to behave the same. Also seen: with two separate sessions, in different projects, both running sub-agents, both graphs flicker, sub-agents appearing and disappearing. Possible root cause to check first: the two sessions' sub-agent reports interfering. Not yet looked into.

- [ ] The diff tab icon can render as an empty box (glyph missing from the icon font).
- [ ] A build sometimes fails with "could not copy file" from a nested `tests\…\bin` folder and succeeds on retry.
- [ ] The grey border fix (0.7.8) is still unconfirmed.
- [ ] The preview's graphics process crashes in the NVIDIA driver (outside Accel); watch `~/.claude/accel-perf.log`.
- [ ] Terminal re-attaching to a live session after a browser or render crash is untested.

## Done

- **Preview network isolation** (0.7.29): a previewed page could reach the network (speculative prefetch,
  preconnect, WebRTC) and share storage with pages of other folders. Both are closed.
- **Step B, events and status** (0.7.22): no 2 s stall with Accel closed, event routes only take Accel's own
  hook commands, and a session status monitor that knows `waiting`.
- **Step A, five bugs** (0.7.21): the status line keeps the waiting and ended marks, accented characters
  survive hooks, diffs and commit messages, a conflicted pull reads as a conflict, and background git reads
  take no lock and run nothing from the repository.
- **Running shells and background tasks** (item 6), 0.7.20.
- **Markdown preview stuck on the previous document** (0.7.19): a graphics process crash no longer restarts the control; a dead page gets a new one, in the terminal and preview tabs too.
