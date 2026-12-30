# Decisions

Use a BDR for consequential product scope, policy or team workflow. Use an ADR for a durable technical tradeoff that constrains later work. Put routine behavior in [requirements](../product/requirements.md), technique in a guide, and minor decisions in the PR, not a new record. A record should state the decision, why, and what it costs. Supersede changed decisions explicitly.

| Business | Architecture |
| --- | --- |
| [BDR 001: Product boundary and V1](../product/decisions/bdr-001-product-boundary.md) | [ADR 001: Local .NET and vertical slices](../architecture/decisions/adr-001-local-dotnet.md) |
| [BDR 002: Human authority](../product/decisions/bdr-002-human-authority.md) | [ADR 002: Status and checkpoints](../architecture/decisions/adr-002-status-and-checkpoints.md) |
| [BDR 003: Shared project truth](../product/decisions/bdr-003-shared-project-truth.md) | [ADR 003: Recoverable local runner](../architecture/decisions/adr-003-recoverable-runner.md) |
| | [ADR 004: Local state and conversation history](../architecture/decisions/adr-004-local-state-and-conversation-history.md) |
| | [ADR 005: Codex session handoff](../architecture/decisions/adr-005-codex-session-handoff.md) |
| | [ADR 006: Queued-run permissions](../architecture/decisions/adr-006-queued-run-permissions.md) |

[Decision coverage](../acceptance.md#decision-coverage) links enforceable rules to named checks and identifies the evidence to inspect manually.
