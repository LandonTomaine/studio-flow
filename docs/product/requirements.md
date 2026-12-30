# Product requirements

Studio Flow is a local Windows workbench for developers using Codex and Azure DevOps Services. Codex plans, edits, runs tests, reviews and prepares evidence. Azure Boards, Repos and Test Plans hold the team's records. Studio Flow coordinates the work and shows the next human action.

## Project setup

[Set up or join](../working/bootstrap.md) one team board and its Home and code repos. Confirm the account, directory, repo origins, team area and **Build** and **Validate** mappings. Review actual changes with the developer before applying them.

Agree where tests live, which behaviors each layer proves, who explores gaps, what needs local configuration and which checks run only remotely. Link this strategy from the team workflow. A teammate uses the shared map and sets [local paths and preferences](../architecture/storage.md).

## Feature lifecycle

Use [Feature planning](../working/feature.md) to start from an idea or existing Azure item. Inspect the repo in Codex. Review scope, design, acceptance criteria and proposed order before creating or updating items. A teammate can resume a shared checkpoint. Features show progress. People own their state and closure.

Offer [QA case planning](../working/cases.md#from-a-story-or-bug) for any scoped story or bug, even before Build. Agree on user-facing cases before publishing them. Warn about missing cases or access. Case count never establishes readiness.

## Ticket selection

- Restore the last valid Work items view for this project. Always verify the registered team, area, iteration, ticket, revision, repo and identity at the action. Filters cannot grant access.
- Use the shared scope when a ticket has a Feature checkpoint. Existing work with clear criteria and an unambiguous repo can start without a new planning document. In a shared area, require a standalone project tag with `scope.requireProjectTag`.
- **Work in Codex** opens a supervised draft. Check scope and agree on edits and publication. Existing runs have their own conversation.
- Queue one selected User Story or Bug. Move it to Build and verify the move before adding the run. Rework from Validate or Sign-off is deliberate. The spelling **Sign Off** requires its configured column ID.

## Build and handoff

The optional [runner](../runner.md) serves all projects in the local data folder, one ticket at a time. Recheck the [native permissions](../architecture/decisions/adr-006-queued-run-permissions.md) and reviewer on each turn. Resolve uncertain writes before retrying. Reuse the conversation on resume. After manual takeover, confirm handback and reconcile the work in a fresh chat.

Use an isolated Git worktree per required repo. Plan from criteria and linked QA cases. Check the smallest complete change, independently review it and fix failures. Link each PR to the ticket. Map behavior to proof or **Not verified** in [demo.html](../working/codex-delivery.md#demo-guidance). Keep manual QA results separate.

Waiting for review holds the slot. A developer requeues feedback. A genuine blocker also holds the slot. Release it after all required PRs merge or on explicit cancellation. Keep dirty or unmerged work. Cancellation never completes the ticket.

The developer decides when to merge and keeps Azure work item completion off. After merge and verification, a person chooses when to move to Validate. If acceptance fails, return the story for another fix or open a linked bug. See [legacy handoff](../runner.md#review-and-board-handoff) for older runs that can still move a ticket automatically.

## Local experience

Bind to loopback. Render untrusted text safely. Preserve focus and selections during live refresh. Separate progress, reasoning summaries supplied by Codex and command results. See [acceptance checks](../acceptance.md) and the [backlog](../development/backlog/README.md).
