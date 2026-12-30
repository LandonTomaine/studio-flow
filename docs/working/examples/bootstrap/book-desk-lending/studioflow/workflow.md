# Deliver one Book Desk Lending ticket

Read the approved story, [Git guide](../docs/development/branching-and-commits.md) and any relevant business or architecture decision. Use the ticket checkout and keep team policy unchanged.

1. **Confirm the work.** Match the approved story and repo. Find the existing branch, receipt and PR before creating anything.
2. **Plan the change.** Read the acceptance criteria and linked QA cases. Choose a check for each behavior using the [test strategy](../docs/development/testing.md). Keep it short. Reuse existing patterns and choose the smallest complete change. No new abstractions, dependencies, or cleanup unless the ticket needs them.
3. **Build and demo.** Implement in scope and run the [agreed checks](../docs/quality.md) on the intended commit. Use SQLite tests for relational behavior. For “a returned copy is available,” show the borrow, return and restored catalogue line. Say what wasn't verified.
4. **Review your diff.** Compare the change and test results with the ticket. Remove anything the ticket does not need. Say what you could not verify.
5. **Open or update the PR.** For queued work, reuse or open the linked PR. In interactive mode, confirm before publishing. Attach a ZIP containing only `demo.html` for the tested commit. Verify the download and link it from the PR and story. Map each criterion and case to proof or **Not verified**. Leave manual acceptance to QA.
6. **Wait for checks or review.** Say which result is pending and link the PR. A developer requeues feedback. Fix changes requested in scope, rerun affected checks and update the evidence.
7. **Wait for merge.** Hand back the PR and proof for the tested commit. The developer decides when to merge. Leave the ticket in Build. After merge and verification, a human decides when to move it to Validate.

**Recover or block.** Check what already landed before repeating a write. Fix reversible issues. Stop on denial, ambiguity or an unresolved decision and give the exact next action.
