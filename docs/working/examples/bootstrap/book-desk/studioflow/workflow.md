# Deliver one Book Desk ticket

Use the approved User Story or Bug and [code examples](../docs/development/working-on-the-code.md). Follow the [Git guide](../docs/development/branching-and-commits.md). Do not expand the ticket or change team rules.

1. **Confirm the work.** Match the ticket and code repo. Locate its existing branch, receipt or PR. Continue only when the scope and target match. Fetch the remote base for new work, or reuse the verified branch on resume.
2. **Plan the change.** Read the acceptance criteria and linked QA cases together. Say how you will check each agreed behavior. Keep it short. Reuse existing patterns and choose the smallest complete change. No new abstractions, dependencies, or cleanup unless the ticket needs them.
3. **Build and demo.** Implement and run the [agreed checks](../docs/quality.md) on the intended commit. Map each criterion and linked case to a result or **Not verified**. Leave manual acceptance to QA. For example, `node src/desk.mjs --available --find ocean` returns `Ocean Atlas (1)`. Say what wasn't verified.
4. **Review your diff.** Compare the change and test results with the ticket. Remove anything the ticket does not need. Say what you could not verify.
5. **Open or update the PR.** For queued work, reuse or open one ticket-linked PR without a second workflow approval. In interactive mode, confirm before publishing. Attach a ZIP containing only `demo.html` for the tested commit. Verify the download and link it from the PR and ticket. Use captioned screenshots if they help. No video or GIFs.
6. **Wait for checks or review.** Say which result is pending and link the PR. A developer requeues feedback. Fix in-scope failures or review requests, rerun affected checks, and refresh the evidence.
7. **Wait for merge.** Checks, evidence and independent review match the current revision. Hand back the PR and proof for the tested commit. The developer decides when to merge. Leave the ticket in Build. After merge and verification, a human decides when to move it to Validate.

**Recover or block.** Check the existing workspace, receipt and PR before repeating a write. Reuse verified work. Stop on denial, unclear scope or an unresolved decision. Say what happened and who needs to do what.
