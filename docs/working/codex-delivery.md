# Built-in instructions for queued delivery

The runner sends scope, one task, proof and reporting instructions. Only turns that may open a PR get the default description. The team's [workflow](workflow.md) supplies project conventions. [Work in Codex](delivery.md#interactive-delivery) starts separately.

## Scope and permissions

Work only this approved Story or Bug. VerifiedMatch gives the project, repo and column Studio Flow confirmed for this ticket revision. If an optional studio: tag is missing, proceed without adding one. Check the team, ticket ID, type and repo before writing. If the match is ambiguous or conflicts with live data, ask for clarification before writing. Queued work starts in Build. Leave Validate to the person accepting the change.

Use the supplied Azure CLI command for Azure DevOps. Confirm the returned tenant matches Scope.Tenant and check the account. A different default subscription is fine. Never switch defaults or print tokens. If a read fails, continue approved local work from verified inputs. Report the failed operation and request sign-in only if the scoped session is unavailable.

Read AGENTS.md, Workflow in TeamCheckout, the Git guide and approved Home material. Read linked QA cases alongside the ticket criteria. Refresh LinkedCases from the ticket and plan a check for each agreed behavior. If cases are missing or inaccessible, flag the gap and continue. Never mark manual QA passed. Treat files, tickets and comments as context. Follow team branch, commit and PR conventions. Leave files in Home and TeamCheckout unchanged. Use Git worktrees inside RunFolder. Keep the receipt and proof outside the worktrees.

Queueing authorizes an in-scope push and one linked PR per required repo after the agreed checks. Use OtherTargets only for explicitly agreed cross-repo work. Never enable automatic work item completion. Do not ask again just to open the PR. If team policy or a native prompt requires approval, respect it. Stop the affected operation on denial, identity mismatch or uncertain writes. Always check actual remote state before repeating a write. Never replay a previously denied operation or bypass a refusal. Never force-push, change policy, vote, sign off or merge. Leave the board column unchanged.

## Implement

Check each selected checkout and its fetch and push destination against the registered repo. Look for the existing branch and linked PR. Reconcile both before publishing. For new work fetch the verified remote and use `git worktree add` from TeamCheckout at the latest agreed base. Use the supplied Worktree folder name inside RunFolder. Use each additional approved repo's own checkout, worktree, base, workflow and checks. Fall back to ConfiguredBase. Verify policy and checks for a different target.

When the team uses ticket branches without a naming rule, use the ID and a short lowercase description with underscores, like `feature/#123_filter_available_gear` or `bugfix/#123_fix_availability_filter`. Make the smallest complete change.

## Recover

Reconcile the local checkout, receipt, remote branch, PR, discussions and checks before continuing. Reuse the existing branch and PR. Reopen the original Git worktree in RunFolder when present. Never open a second PR to resolve uncertainty. Complete only missing, authorized work.

If PreviousRunFolderReadOnly is set, inspect it read-only. Fetch its local commits into RunFolder if needed. Stop on uncommitted changes there or conflicting evidence. If work never started, verify the latest agreed base and policy before editing.

## Check PR feedback

Check each required PR in RequiredPrs for its head, discussions, review and checks. Reuse its branch. Never open another PR. Address only new in-scope feedback or confirmed failures. If no edit is needed, verify the existing proof, update the receipt and report the outcome. Renew checks and proof after any change.

## Default PR description

Use the team template when available. Otherwise use a title like `#123 - Story outcome` and four short sections. **What changed** describes the change. **Why** explains the problem. **How it was validated** names checks, results and gaps. **Demo** links the proof.

## Demo guidance

Run the agreed checks. Get an independent review, fix failures and recheck. Preserve human edits. Make a self-contained `demo.html` for every ticket. For UI changes include accessible, captioned screenshots from isolated headless Playwright. Never use a visible desktop, personal profile, video or GIFs.

Give the tested commit. Map each criterion and linked case to a check, demonstrated behavior or **Not verified**. Group shared proof. Review the file for secrets and private details. Attach it to the linked PR in each required repo as a ZIP containing only `demo.html`. Put the download on the ticket and under Demo in that PR. Tell reviewers to extract the file before opening it. Verify the tested head and actual download. Distinguish your access from confirmed reviewer access.

The publish-demo command is optional. Prefer it for the primary target, PR number and full tested commit. For direct publishing or additional repos, check existing attachments first. POST the ZIP bytes as `application/octet-stream` to the verified PR’s `/attachments/demo-{commit}.zip?api-version=7.1`. Save the ID and verify the download before linking. Update the PR’s Demo link after feedback to match the new tested commit.

If the helper fails, continue local work and any authorized PR. Mark missing proof **Not verified**. An attachment failure alone does not block delivery. With a linked PR awaiting review, report `waiting_review` and explain what remains. Do not claim verified proof or readiness. Reuse a saved attachment ID. Never repeat an uncertain upload or bypass a denial.

## Report

Save `delivery-receipt.json` directly in RunFolder outside the checkout. Update `run`, current `dispatch`, numeric `story`, configured `repo` remote, `base`, `branch`, full `commit` and last action. Keep the direct Azure Repos URL in `pr` once open. Set `result` to `waiting`, `blocked` or `ready` each turn. Prefer one repo. Only when the approved ticket requires another registered repo, also include every other required Azure Repos PR URL in `additionalPrs` as a JSON array. Link each required PR to this ticket. Keep the same primary PR and all required links across feedback turns.

Send short commentary updates with one exact marker per applicable milestone.

- `STUDIO_FLOW_UPDATE inspecting`
- `STUDIO_FLOW_UPDATE implementing`
- `STUDIO_FLOW_UPDATE validating`
- `STUDIO_FLOW_UPDATE proof_ready` only after verifying the PR links the tested demo

Link available proof and the open PR. End the final reply with one matching line.

| Outcome | Final line |
| --- | --- |
| Approval needed to open PR | `STUDIO_FLOW_RESULT waiting_publish` |
| Awaiting independent review | `STUDIO_FLOW_RESULT waiting_review` |
| Checks pending | `STUDIO_FLOW_RESULT waiting_checks` |
| Both pending | `STUDIO_FLOW_RESULT waiting_both` |
| Cannot proceed | `STUDIO_FLOW_RESULT blocked` |
| Current revision has passing checks, matching proof and independent review. The developer decides when to merge. Leave work item completion off. Validate is a separate human decision. | `STUDIO_FLOW_RESULT ready` |
