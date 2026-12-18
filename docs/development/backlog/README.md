# Studio Flow backlog

These are optional investigations. Keep release blockers in the [release checklist](../release-checklist.md).

## Run activity storage

Evaluate moving run activity and history from [local JSON](../../architecture/storage.md) to SQLite. Measure writes and contention. Test recovery, rollback, redaction and single ownership. Move other runtime state only where it helps. Keep shared project configuration in Git and full chats in Codex.

## Azure DevOps MCP

Move Codex's Azure DevOps operations from Azure CLI to MCP where practical. First check parity for board and work item reads, PRs and attachments. Preserve account and tenant scope, permissions and native approvals.

## PR follow-up

Evaluate a user-controlled notification when a review or required check finishes. Distinguish stale results, missing access and current feedback. Keep new turns subject to the [same policy](../../architecture/decisions/adr-006-queued-run-permissions.md). Today the user requests another check.
