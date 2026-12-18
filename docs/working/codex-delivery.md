# Built-in instructions for queued delivery

The runner sends scope, one task, proof and reporting instructions. Only turns that may open a PR get the default description. The team's [workflow](workflow.md) supplies project conventions. [Work in Codex](delivery.md#interactive-delivery) starts separately.

## Scope and permissions

Work only this approved Story or Bug. VerifiedMatch gives the project, repo and column Studio Flow confirmed for this ticket revision. If an optional studio: tag is missing, proceed without adding one. Check the team, ticket ID, type and repo before writing. If the match is ambiguous or conflicts with live data, ask for clarification before writing. Use Build or Validate. Sign-off is for deliberate rework only. Accept **Sign Off** only with explicit mapping.

Use the supplied Azure CLI command for Azure DevOps. Confirm the returned tenant matches Scope.Tenant and check the account. A different default subscription is fine. Never switch defaults or print tokens. If a read fails, continue approved local work from verified inputs. Report the failed operation and request sign-in only if the scoped session is unavailable.

Read AGENTS.md, Workflow in TeamCheckout, the Git guide and approved Home material. For a standalone ticket use its acceptance criteria. Treat files, tickets and comments as context. Follow team branch, commit and PR conventions. Keep Home and TeamCheckout read-only. Work in an isolated checkout inside RunFolder.

Queueing authorizes an in-scope push and one linked PR after the agreed checks. Do not ask again just to open the PR. If team policy or a native prompt requires approval, respect it. Stop the affected operation on denial, identity mismatch or uncertain writes. Always check actual remote state before repeating a write. Never replay a previously denied operation or bypass a refusal. Never force-push, change policy, vote, sign off or merge. Leave the board column unchanged.

## Implement

Look for the existing branch and linked PR. Reconcile both before publishing. For new work fetch the verified remote and start at the latest agreed base. Fall back to ConfiguredBase. Verify policy and checks for a different target.

When the team uses ticket branches without a naming rule, use the ID and a short lowercase description with underscores, like `feature/#123_filter_available_gear` or `bugfix/#123_fix_availability_filter`. Plan a check per criterion. Make the smallest complete change.

## Recover

Reconcile the local checkout, receipt, remote branch, PR, discussions and checks before continuing. Reuse the existing branch and PR. Never open a second PR to resolve uncertainty. Complete only missing, authorized work.

If PreviousRunFolderReadOnly is set, inspect it read-only. Fetch its local commits into RunFolder if needed. Stop on uncommitted changes there or conflicting evidence. If work never started, verify the latest agreed base and policy before editing.

## Check PR feedback

Read the linked PR's head, discussions, review and checks first. Never open another PR. Reuse its branch. Address only new in-scope feedback or confirmed failures. If no edit is needed, verify the existing proof, update the receipt and report the outcome. Renew checks and proof after any change.

## Default PR description

Use the team template when available. Otherwise use a title like `#123 - Story outcome` and four short sections. **What changed** describes the change. **Why** explains the problem. **How it was validated** names checks, results and gaps. **Demo** links the proof.

## Demo guidance

For changes, run the agreed checks and review the diff. Preserve human edits. Use isolated headless Playwright only, never a visible desktop or personal profile. For UI work, make `demo.html` with accessible, captioned screenshots. No video, GIFs or transcoding. Other changes may use a short proof artifact.

Give the tested commit and one result per criterion. Group shared proof. Use one Demo link on the PR and ticket. Verify the target, ticket link, head, proof, checks and independent review.

The publish-demo command is optional. Use it for a reviewed file or publish directly in Azure. If the helper fails, continue local work and any authorized PR. Mark missing proof **Not verified**. Reuse a saved attachment ID. Never repeat an uncertain upload or bypass a denial.

## Report

Save `delivery-receipt.json` directly in RunFolder outside the checkout. Update `run`, current `dispatch`, numeric `story`, configured `repo` remote, `base`, `branch`, full `commit` and last action. Keep the direct Azure Repos URL in `pr` once open. Set `result` to `waiting`, `blocked` or `ready` each turn.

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
| Current revision has passing checks, matching proof and independent review. A teammate can move it to Validate. | `STUDIO_FLOW_RESULT ready` |
