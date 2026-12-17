# Example queued-delivery workflow

[Open the finished Book Desk workflow](examples/bootstrap/book-desk/studioflow/workflow.md). Use it as a starting point at Project Setup **6.1**, not as policy for every repo. Keep the team's approved workflow if it already answers the same questions.

## Example code repo file

For each step, say **what to do, what proves it's done, and what happens next**. The sample goes from confirming the ticket to a short plan and how to test it, then implementation, checks, self-review, a PR, and independent review. Keep the smallest complete change; avoid extra abstractions and unrelated cleanup. It also shows when to stop, what to report, and what to reuse after an interruption.

- Keep branching, coding rules, and canonical examples in the repo's own guides; link to them from `studioflow/workflow.md`.
- Project Setup owns the target, fast command, required PR checks or full local fallback. Don't add YAML or duplicate settings.
- For a demo, report evidence for the tested revision and actual acceptance criteria. For user-visible changes, default to [demo.html](../../.agents/skills/deliver-ticket/assets/demo.html) with the visual proof and a short result per criterion. A short note or test result is enough for other work. Share one evidence link in the PR and ticket, not separate copies. Put the tested commit in the demo. Use screenshots only for visuals. No video or GIFs. Use one Demo link, with no separate evidence line in Codex-led runs. Older runner flows still require `Evidence FULL_SOURCE_SHA URL`.
- For a new branch, fetch the verified remote and use the latest agreed base. Reuse the existing branch, PR and recovery receipt before retrying a write. Do not bypass denied operations, approve, merge, or move the ticket to Validate.

## What we borrow from Symphony

[Symphony](https://github.com/openai/symphony/blob/main/SPEC.md#5-workflow-specification-repository-contract) pairs a versioned ticket prompt with runtime settings and a service that picks up eligible issues automatically. Studio Flow keeps the versioned Markdown steps, but starts from an explicit queue action and keeps setup settings separate. The workflow is not a scheduler.

For new runs, choose **Have Studio Flow check PR feedback** when review or checks have a result. See [runner and recovery](../runner.md).
