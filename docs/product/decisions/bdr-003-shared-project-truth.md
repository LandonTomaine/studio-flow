# BDR 003: Shared project truth

**Status:** Accepted · 2026-12-12

Azure DevOps is authoritative for ticket state, accepted artifacts and PR links. The Home Repo holds shared guidance, drafts and approved workflow checkpoints. Live status is local; teammates resume from Git. Approved docs and checks are linked instead of copied into a second system of record.

**Why:** Teammates can switch machines or Codex sessions without depending on one person's machine or private chat.

**Tradeoff:** We assume one person works a Feature step at a time. Normal Git conflicts are the team's responsibility. Optional comments aren't a workflow store.
