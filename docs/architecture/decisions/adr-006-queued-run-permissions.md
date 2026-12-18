# ADR 006 · Queued-run permissions

Studio Flow uses the access configured in Codex. If Codex reports Full access, the runner warns and continues. The checkout is where work starts, not a limit on what Codex can reach. Studio Flow never grants Full access itself.

## Before every turn

[NativeSandbox](../../../src/StudioFlow.Infrastructure/Codex/NativeSandbox.cs) checks the structured `thread/start` or `thread/resume` response on the execution connection. Require the expected absolute working directory, a recognized approval policy and `sandbox.type` of `readOnly`, `workspaceWrite` or `dangerFullAccess`. For restricted modes, writable roots must match the checkout and any active profile must be a compatible built-in. Unverified or unsupported settings still block the turn.

[DriveRun](../../../src/StudioFlow.Application/Delivery/DriveRun/DriveRun.cs) checks before dispatch, including recovery, PR follow-up and legacy publication. A reviewer change needs a matching settings notification with unchanged sandbox and approval policy. [The adapter](../../../src/StudioFlow.Infrastructure/Codex/Drive.cs) requires the same verified connection for `turn/start`. A refusal leaves work available for inspection. Confirmation of a stopped turn and restoration of the original reviewer can proceed without starting work.

## Limits

A read-only turn may be unable to implement a change. Native approval still applies. This check relies on the local App Server report. It cannot establish OS enforcement, network isolation or the safety of external tools. Use [supervised work](../../working/delivery.md#interactive-delivery) if the environment cannot qualify. See [fixture tests](../../../tests/StudioFlow.Tests/Delivery/SandboxTests.cs).
