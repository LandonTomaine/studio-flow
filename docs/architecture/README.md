# Architecture

A Windows user opens a local site. Three .NET 11 hosts call the same ordinary C# handlers. No server deployment or database service is required.

| Layer | Responsibility | May reference |
| --- | --- | --- |
| Application | Use cases, business rules, records and interfaces for outside work | .NET libraries for in-process work |
| Infrastructure | Adapters for Git, Azure DevOps, Codex, processes and files | Application |
| Web, CLI, Runner | Interaction, command parsing and background execution | Application and Infrastructure for [composition](../../src/StudioFlow.Infrastructure/Studio.cs) |

A use case groups the code for one outcome. [QueueStory](../../src/StudioFlow.Application/Delivery/QueueStory/QueueStory.cs) verifies eligibility, captures the approved scope and adds a run. A preview has no write authority. [Backend guidance](../development/backend.md) shows how to extend a slice.

## Technology choices

- Razor Pages render forms on IPv4 loopback. CSS and ES modules keep browser dependencies small. A server-sent event at `/events/{key}` tells a page to reread state. Markdig renders project Markdown with embedded HTML disabled. [ADR 001](decisions/adr-001-local-dotnet.md)
- The CLI exposes repeatable status and setup checks. Git carries approved checkpoints between teammates. [ADR 002](decisions/adr-002-status-and-checkpoints.md)
- Local JSON and file locks let the hosts recover work on one machine. See [storage and ownership](storage.md) and [ADR 004](decisions/adr-004-local-state-and-conversation-history.md).
- Azure CLI supplies identity for Azure DevOps requests. Codex Desktop supports supervised work. The optional Runner uses Codex App Server over standard input and output for recoverable turns. See [execution](decisions/adr-003-recoverable-runner.md), [handback](decisions/adr-005-codex-session-handoff.md) and [permissions](decisions/adr-006-queued-run-permissions.md).

[Decision coverage](../acceptance.md#decision-coverage) links each rule to a check.
