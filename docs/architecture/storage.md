# Storage and ownership

Web, CLI and Runner share one data folder. Use `STUDIOFLOW_DATA` or the Windows default `%LOCALAPPDATA%\StudioFlow`. Keep it private, outside Git and off shared drives.

| Owner | Records |
| --- | --- |
| Local JSON | `projects/<key>.json` holds checkout paths and the last applied map. Setup drafts, queue preferences, runner state, `runs/<id>.json` and worktrees stay on this computer. |
| Browser | Work items remembers the last valid view for each project in this browser. Filters never change the registered scope. |
| Home Repo | `studioflow/projects/<key>.json` shares board scope, remotes, branches, workflow paths and validation commands. Git carries team templates and published Feature checkpoints. Each code repo owns its conventions. |
| Azure DevOps | Ticket text and state, approved Feature attachments, Test Plans cases, pull requests, reviews and checks. |
| Codex | Conversation history. A setup check can read selected turns to verify the linked invocation. |

**Save on this computer** updates the local registration. Review and publish team changes in Git. A teammate fetches the Home Repo and registers their own paths.

## What a run records

[RunFiles](../../src/StudioFlow.Infrastructure/Storage/RunFiles.cs) saves the ticket, repo, status, settings, thread identifier and a bounded activity feed. The feed can include progress updates, reasoning summaries supplied by Codex, command labels and limited output. Keep it private. Full chat history stays in Codex.

The optional `publish-demo` command keeps upload receipts under `demos/` in local data. Keep them during recovery so the same file can reuse its Azure attachment ID.

[ReportedPullRequest](../../src/StudioFlow.Infrastructure/Storage/ReportedPullRequest.cs) reads a local receipt and builds an Azure link scoped to the run and repo. Check actual review and build results on the PR.

## What survives a restart

[LocalFiles](../../src/StudioFlow.Infrastructure/Storage/LocalFiles.cs) replaces one JSON record atomically. File locks serialize writers. A lifetime lease allows one active runner per folder. The heartbeat reports liveness only. See [ADR 004](decisions/adr-004-local-state-and-conversation-history.md).

Stop the runner before backing up or moving its data. Deleting the folder can lose unfinished work. On another machine, fetch shared checkpoints and register local paths. Private chats and local runs do not travel through Git.
