# Deliver one Book Desk Lending ticket

Read the approved story, [Git guide](../docs/development/branching-and-commits.md) and any relevant business or architecture decision. Use the ticket checkout and keep team policy unchanged.

1. **Confirm the work.** Match the approved story and repo. Find the existing branch, receipt and PR before creating anything.
2. **Plan the change.** Before editing, say what you will change and how you will check each acceptance criterion. Keep it short. Reuse existing patterns and choose the smallest complete change. No new abstractions, dependencies, or cleanup unless the ticket needs them.
3. **Build and demo.** Implement in scope and run the [agreed checks](../docs/quality.md) on the intended commit. Use SQLite tests for relational behavior. For “a returned copy is available,” show the borrow, return and restored catalogue line. Say what wasn't verified.
4. **Review your diff.** Compare the change and test results with the ticket. Remove anything the ticket does not need. Say what you could not verify.
5. **Open or update the PR.** For queued work, reuse or open one PR and share one commit-matched demo through the PR and story. In interactive mode, confirm before publishing. Keep the same PR on follow-up.
6. **Wait for checks or review.** Say which result is pending and link the PR. Resume once it arrives. Fix changes requested in scope, rerun affected checks and update the evidence.
7. **Ready for Validate.** Checks, evidence and independent approval match the current revision. Report the links and revision. A teammate moves the story to Validate. Final Sign Off and merge are outside this workflow.

**Recover or block.** Check what already landed before repeating a write. Fix reversible issues. Stop on denial, ambiguity or an unresolved decision and give the exact next action.
