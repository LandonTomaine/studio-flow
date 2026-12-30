# Example queued-delivery workflow

[Open the finished Book Desk workflow](examples/bootstrap/book-desk/studioflow/workflow.md). Use it as a starting point at Project Setup **6.1**, not as policy for every repo. Keep the team's approved workflow if it already answers the same questions.

## Example code repo file

The team owns `studioflow/workflow.md` in each code repo. For every step, state **what to do, what proves it's done, and what happens next**. Show how to respond to a failed check, a refusal and an interruption.

- Link the repo's Git and coding guides. See [branch names](delivery.md#branch-names) for the fallback.
- Keep the target and required checks in Project Setup. The [built-in runner instructions](codex-delivery.md#scope-and-permissions) cover queue authorization and native approvals.
- Link the team's test strategy and use the existing harness. Choose the lowest layer that proves the behavior. Use a representative database for database rules.
- Read the ticket's linked QA cases with its acceptance criteria. Use both to plan and verify behavior and map each result in `demo.html`. Mark gaps **Not verified** and leave manual acceptance to QA.
- Describe what reviewers need to see. Use the [demo guidance](codex-delivery.md#demo-guidance), [demo template](../../.agents/skills/deliver-ticket/assets/demo.html) and [PR handoff](delivery.md#pull-request-handoff).

## What we borrow from Symphony

[Symphony](https://github.com/openai/symphony/blob/main/SPEC.md#5-workflow-specification-repository-contract) pairs a versioned ticket prompt with runtime settings and a service that picks up eligible issues automatically. Studio Flow keeps the versioned Markdown steps, but starts from an explicit queue action and keeps setup settings separate. The workflow is not a scheduler.

For new runs, choose **Have Studio Flow check PR feedback** when review or checks have a result. See [runner and recovery](../runner.md).
