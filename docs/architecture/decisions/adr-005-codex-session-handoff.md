# ADR 005 · Codex session handoff

Accepted for current runs. [ADR 003](adr-003-recoverable-runner.md) covers older runs.

Queueing authorizes the Build transition, scoped delivery and a linked PR in each required repo under team and native controls. Codex owns Git and PR work. Studio Flow manages the slot and shows the reported outcome. See the [human decision points](../../product/requirements.md#build-and-handoff).

An ordinary resume reuses the original conversation. Takeover records a hold before opening Codex. Handback after manual work starts a new conversation for the same ticket. Keep the original chat and worktree.

This avoids depending on Desktop releasing a writer. It costs another conversation and a read-only reconciliation of the existing branch, PR and checkout before writing again.
