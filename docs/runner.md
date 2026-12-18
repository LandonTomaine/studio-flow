# Runner and recovery

[Work in Codex](working/delivery.md#interactive-delivery) works with the runner on or off. Before queueing, check [which actions it authorizes](working/codex-delivery.md#scope-and-permissions).

## User defaults

Open **More → User defaults** or find **User defaults** in **Project settings**. Enable **Runner and queueing** if it’s off. Choose a model, reasoning level and reviewer. Select **Save user defaults**. This saves future choices across projects in your [local data folder](architecture/storage.md). It leaves existing runs alone and keeps the runner stopped if it was off.

Studio Flow uses the access you’ve configured in Codex and grants no extra access. When Codex offers **Auto-review** and you have no saved reviewer, it’s preselected. Auto-review can deny a request. Manual command approvals require a runner terminal. The reviewer for commands is separate from the person reviewing your PR.

Before each unattended turn Studio Flow checks [the access reported by Codex](architecture/decisions/adr-006-queued-run-permissions.md). Full access runs with a warning: Codex can read or change files outside the checkout. Missing or unsupported settings block the turn. Read-only access can prevent edits. Use **Work in Codex** when you want to supervise.

## Queue a ticket

1. Check pending work before choosing **Start runner**. One runner serves all projects in the same data folder. A paused runner can accept tickets.
2. In **Work items**, check the [ticket and repo](product/requirements.md#ticket-selection). Open **Queue options** for a linked ticket or use the standalone ticket’s row.
3. Check the summary. Choose **Queue story**, **Queue bug** or **Queue for rework** directly. To change only that run, expand **Override for this ticket** before queueing.
4. If a choice is missing or unavailable, **Set user defaults** or select a complete set for this ticket. Check Codex sign-in and **Reload choices** if needed. Studio Flow verifies the choices again before queueing.
5. Follow **Runs** for status. Check the original Codex conversation and PR for evidence and current results.

For overlapping areas use one project tag such as `studio:library`. Set `scope.requireProjectTag` in the shared map if the board is shared across computers. Automatic overlap detection sees only local registrations.

## New runs

The runner selects the [built-in instructions](working/codex-delivery.md) for this turn. Codex reads the [team workflow](working/workflow.md) from the code repo. Studio Flow shows the reported result. **Open PR** can remain available when work is blocked.

| State | Action |
| --- | --- |
| Waiting to open PR | Review the request in Codex before resuming. |
| Waiting for review or checks | Inspect the PR. When there is a result, choose **Have Studio Flow check PR feedback**. |
| Blocked | Resolve the reported permission, environment or delivery issue. Confirm what already happened before **Resume ticket**. |
| Codex reported ready | Check the [PR and handoff evidence](working/delivery.md#pull-request-handoff). A reported result alone does not complete the Feature. |

## Desktop handback

**Take over in Codex** saves a hold, requests interruption and opens the original conversation. Wait for the previous turn to stop. **Pause ticket** and **Stop ticket** leave Codex closed.

After manual work, confirm **I'm done working in Codex** and choose **Return to runner**. This starts a new chat for the same ticket. Keep the old chat and checkout so Codex can reconcile existing work. Ordinary resume uses the original conversation.

## Recovery

- **Pause** finishes current work and waits. **Drain** finishes and exits. **Stop** refuses an active turn. Restart with the same data folder. The runner checks interrupted work first.
- If a turn or reviewer is uncertain, follow the run's stop and verification controls. Leave the original thread idle during verification. Do not delete locks, archive the thread or start a duplicate ticket.
- Check the branch, PR and last confirmed write with the original identity before retrying. A missing receipt alone is no reason to repeat a write.

## Review and board handoff

Only older runs use a separate publish turn, a one-use publication grant and five-minute polling. Never run the grant manually. Match the clean tested commit, account, branch and linked PR. A missing check cannot trigger a local fallback. Update stale proof with `Evidence FULL_SOURCE_SHA URL` in the existing PR description, preserving human edits.

An eligible legacy handoff verifies current independent votes, required checks and resolved discussions before moving Build to the same team's Validate column. Verify pending board writes against Azure before retrying. If access or column mapping is unclear, stop for inspection.

## Operator options for existing runs

An authorized operator can stop the idle background runner and start the Runner executable with `--terminal-run RUN-ID` for interactive review or `--auto-review-run RUN-ID` for one eligible blocked initial attempt. Verify the exact original run and idle thread. Starting the process does not resume the ticket. Resume explicitly. The override expires after one attempt. Original reviewer restoration is required before more work.
