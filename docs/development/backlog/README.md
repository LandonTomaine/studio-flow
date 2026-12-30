# Studio Flow backlog

Keep current behavior in [requirements](../../product/requirements.md). These ideas can wait for use in real projects.

## Planning and delivery

- Offer whole-Feature delivery using predecessor links to order work. Consider parallel work later.
- Offer a linked task for writing agreed QA cases. Its closure could signal readiness. Case counts cannot, and missing cases should never prevent queueing.
- Help teams configure CI/CD during setup. Today Studio Flow reads existing PR policies.
- Coordinate tests across repos, run remote checks and import CI results. Link agreed cases to automated runs. Keep V1 on the team’s documented commands.
- Consider automatic detection and requeueing of PR feedback. Preserve manual control and [native permissions](../../architecture/decisions/adr-006-queued-run-permissions.md).
- Allow other work item types and board mappings. Evaluate other trackers and Git hosts only if needed.
- Allow story-specific evidence where HTML adds little.
- Explore Docker isolation, launching a terminal and later an embedded terminal.

## Run activity storage

Evaluate SQLite for [local run activity and history](../../architecture/storage.md) first. Measure contention and test recovery, rollback and redaction. Move other runtime state only where it helps. Keep shared configuration in Git, work records in Azure DevOps and full chats in Codex.

## Azure DevOps MCP

Prefer MCP over Azure CLI for Codex operations when it supports the same work item and board reads, PRs and attachments. Preserve account and tenant scope, access controls and native approvals.
