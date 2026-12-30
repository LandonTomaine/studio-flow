# Source release checklist

Keep results and machine-specific evidence outside the source tree. A failed or unverified required check blocks that use. Record the owner and next action alongside the result.

## Source

- [ ] Review an explicit file list and the diff against the intended working state, including new files. Use a fresh snapshot without private history. Exclude credentials, customer or personal data, local paths, run files, chats, worktrees, build output and pilot evidence.
- [ ] Verify upstream provenance, [notices](../../THIRD_PARTY_NOTICES.md), helper scripts, actions and dependency pins. Check authorization for the intended audience and reuse. This snapshot has no Studio Flow license. Runtime distribution needs a separate review.
- [ ] Record the source manifest and ZIP SHA-256. Extract to a new path with spaces. Verify every path and byte, including dot folders. Run the [exact checks](../quality.md) there. Review vulnerability results, privacy findings and any protected-rule change. Verify source bytes again.
- [ ] Confirm repository access, private security reporting and read-only CI permissions before publication. Check the hosted workflow on the same source when authorized. Never publish as a way to test it.

## Windows and work use

- [ ] On an approved clean Windows profile, launch **Start Studio Flow.cmd** from the extracted source. Check the SDK prompt, cancel path, authorized install if needed, browser opening, reopen and port conflict. Stop on security warnings. Use a new private data directory and an unused loopback port.
- [ ] With fictional data, check Projects, registration, recovery after restart and matching CLI status. Confirm no installer, settings or existing data were modified.
- [ ] In a separately authorized signed-in environment, confirm the Local folder, unsent draft, copy fallback, scoped Azure identity and supervised workflow. Obtain workplace approval for tools, data handling, repositories and any external sharing.
- [ ] Before enabling unattended work, verify [runner controls](../runner.md), native policy and refusal, interruption, manual takeover, handback and PR results in an approved isolated fixture. Keep the runner disabled where this cannot be proven.

Record unresolved items here or in the private copy of this checklist. Use the [backlog](backlog/README.md) only for optional improvements.
