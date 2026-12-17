# ADR 004 · Local state and conversation history

Accepted.

Use versioned local JSON, atomic replacement, a writer lock and a separate runner lease. Keep only recovery identifiers, run state and bounded, filtered activity. Codex owns chat history. [Storage and ownership](../storage.md) lists the boundaries.

This works for small records on one machine and keeps data independent of the install. Each update rewrites one file. There are no cross-file transactions. Retry brief contention and surface persistent failures. Revisit SQLite only if measurements justify a migration.
