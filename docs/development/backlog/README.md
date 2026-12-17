# Studio Flow backlog

These are optional investigations. Keep release blockers in the [release checklist](../release-checklist.md).

## Run activity storage

Measure write cost and reader contention as the bounded activity feed grows. Consider a local SQLite prototype only if rewriting one record is costly. Compare crash recovery and rollback, preserve redaction and prove single ownership before proposing a change to [local JSON](../../architecture/storage.md).

## PR follow-up

Evaluate a user-controlled notification when a review or required check finishes. Distinguish stale results, missing access and current feedback. Keep new turns subject to the [same policy](../../architecture/decisions/adr-006-queued-run-permissions.md). Today the user requests another check.
