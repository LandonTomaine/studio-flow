# Studio Flow

Studio Flow guides a team from project setup to a reviewed change. Work in Codex, track stories and bugs in Azure DevOps, and share decisions through Git. The optional runner handles one queued ticket at a time. People choose the scope, move work to Validate and decide whether to merge.

## Screenshots

[![Feature workflow showing linked tickets, saved defaults, and Work in Codex](docs/screenshots/feature-delivery.png)](docs/screenshots/feature-delivery.png)

Fictional project: [Setup checklist](docs/screenshots/project-setup.png) · [Pull request and demo review](docs/screenshots/pull-request-review.png).

<details>
<summary>Running ticket with a reasoning summary</summary>

![An active sample ticket in Studio Flow with Codex progress and a reasoning summary in Updates](docs/screenshots/ticket-running.png)

Simulated run with fictional data. The Updates tab shows Codex progress and reasoning summaries separately from Commands.

</details>

## Open on Windows

1. Extract the source ZIP into a writable folder, or use a clean checkout. Keep `.agents` and `plugins`. Check your team's software policy and stop if Windows blocks the launcher.
2. Double-click **Start Studio Flow.cmd** and keep its window open. The first build needs internet. If .NET SDK 11.0.101 is missing, the launcher offers a private, SHA-512-verified Microsoft download on Windows x64 using the built-in `curl.exe` and `tar.exe`. Choose **N** to cancel.
3. In [Projects](http://127.0.0.1:5311/), choose **Set up a project**. Follow [start or join](docs/working/bootstrap.md). Check the Local folder and unsent draft in Codex before you send it.

Opening Projects needs no board account, Git or Node. For guided setup, use Codex Desktop, Git, Azure CLI and an authorized Azure DevOps Services project. Keep the app folder separate from your team checkouts. Reopen the launcher to return to the same site. If the port is busy, stop and check which app owns it.

## Work on a ticket

Choose **Work in Codex** for a supervised [story or bug](docs/working/delivery.md#interactive-delivery). For larger changes, [plan a Feature](docs/working/feature.md) first. [Queueing](docs/runner.md) starts disabled. It requires an eligible ticket and a verified Codex access level. If you enable Full access in Codex, queued work can reach files outside the checkout. To reuse queue settings across projects on this computer, open [**More → User defaults**](docs/runner.md#user-defaults).

GitHub hosts the source when shared there. Azure DevOps owns the work items, PRs and reviews. Your team's **Home Repo** shares the project map and approved checkpoints. **Save on this computer** keeps your registration local. See [storage and ownership](docs/architecture/storage.md).

## Start from source

For a manual Windows build, use the [pinned SDK](global.json) at the project root.

```powershell
dotnet restore StudioFlow.slnx --locked-mode
dotnet build StudioFlow.slnx -c Release --no-restore -warnaserror
dotnet run -c Release --no-build --no-launch-profile --project src/StudioFlow.Web
```

Open [Projects](http://127.0.0.1:5311/). The site binds to IPv4 loopback. To isolate a test, set `STUDIOFLOW_DATA` to a new absolute folder outside Git and choose an unused `STUDIOFLOW_PORT` for those processes only. Use the same values for Web, CLI and Runner. See [local data](docs/architecture/storage.md) before changing installations.

## CLI

Use the same SDK, build and data folder as the app. From the source root, run `dotnet src/StudioFlow.Cli/bin/Release/net11.0/StudioFlow.Cli.dll list`. Replace `list` with `project-setup KEY`, `status KEY FEATURE`, `position KEY FEATURE STORY` or `ready KEY TARGET`. Pass arguments separately.

## Validate

With the pinned SDK, Git, Node 24, npm and Edge on Windows, run `npm run validate`. [Quality checks](docs/quality.md) explain the extended headless walkthrough and how to fix failures.

[Docs](docs/README.md) · [Architecture](docs/architecture/README.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)
