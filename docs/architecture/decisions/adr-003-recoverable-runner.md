# ADR 003 · Recoverable local runner

Accepted. [ADR 005](adr-005-codex-session-handoff.md) defines delivery for new runs.

A separate process holds one lease per data folder. Serialize dispatch and lifecycle changes. Record conversation, checkout and dispatch identity before relying on them. Reclaim interrupted work before picking another ticket. An unconfirmed turn keeps the slot until reconciled. For current runs the same ticket retains it through blockers and review. A read-only check confirms all reported PRs have merged before release. The developer can explicitly cancel idle work instead.

This lets the site restart without losing ownership or repeating a write. It also means an uncertain outcome can hold up the queue.

## Compatibility

Older runs can have a separate publication grant, board intents and five-minute PR polling. Keep those in [legacy delivery](../../../src/StudioFlow.Application/Delivery/DriveRun/LegacyDelivery.cs). Verify the tested revision and remote effects before any retry. Current runs use a Codex report and explicit feedback follow-up. Both paths require [fresh permissions](adr-006-queued-run-permissions.md) before starting a turn.
