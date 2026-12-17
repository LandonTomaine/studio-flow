# Product requirements

Studio Flow runs locally on Windows. Start with [guided setup](../working/bootstrap.md) and [supervised work](../working/delivery.md#interactive-delivery). Queueing is optional. Azure DevOps Services owns work items and PRs. GitHub can host Studio Flow source.

## Project setup

- Start or join a project. Review the intended Local folder and unsent Codex draft, with copy fallback. Confirm the Home Repo, local checkouts, authorized identity, team board and area before registering.
- Joining uses the existing shared map. **Save on this computer** updates local paths and settings. Publishing a shared change needs separate approval. See [ownership](../architecture/storage.md).
- Show setup decisions and the next incomplete step. Agree on repo guidance, fast validation, required checks or an explicit local fallback. Review exact edits and opt into hooks separately.

## Feature lifecycle

Use [Feature steps](../working/feature.md) to agree on scope, design, refinement and delivery. A person confirms completion. Require review of the exact proposed [test cases](../working/cases.md). Publish approved progress in the Home Repo and verify the required Azure artifacts. Show partial outcomes and the first unresolved step. Another teammate must be able to resume from shared evidence.

## Ticket selection

- Work items opens on Open. Display filters and another team's view cannot change delivery scope. Stale or unavailable reads cannot authorize work.
- Verify the configured board, area, iteration, work item type, state mapping and project membership. Require an approved parent and repo for linked work or current acceptance criteria for a standalone User Story or Bug. A shared area can require the `studio:<key>` tag through `scope.requireProjectTag`.
- Allow Build and Validate. Reserve Sign-off for deliberate rework. The alternate name **Sign Off** requires explicit column ID mapping. Recheck current identity and scope when acting.
- **Work in Codex** prepares a supervised draft for a ready ticket without an existing run. The person authorizes edits and publication separately. Existing work opens its run.

## Build and handoff

An explicit queue action authorizes normal scoped delivery and one linked PR under team and native controls. The [runner](../runner.md) starts disabled. Use one active slot, fresh [sandbox confirmation](../architecture/decisions/adr-006-queued-run-permissions.md) and a verified reviewer for each turn. Preserve the original conversation and reconcile uncertain writes before retrying.

Use the agreed checks, demo and independent review for the tested revision. Distinguish a prepared PR, a wait for review or checks, and a blocker. Keep a valid PR link available when access fails. The user requests a fresh feedback check.

For current runs people move work to Validate and decide whether to merge. Older runs retain their [guarded board handoff](../runner.md#review-and-board-handoff). Studio Flow never approves or merges a PR.

## Local experience

Bind to loopback. Render untrusted text safely. Preserve focus and selections on live refresh. Keep bounded activity private. A takeover holds the original run. Handback requires confirmation and starts a new conversation for the same ticket. [Acceptance checks](../acceptance.md) cover the main boundaries.
