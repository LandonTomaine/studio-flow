# Set up or join

In [Studio Flow](../../README.md#open-on-windows), choose **Set up a project**. Follow any prompt to open or install Codex. If **Install Studio Flow in Codex** appears, confirm the plugin in Codex and choose **Check again** in Studio Flow.

1. Choose **Prepare setup for Codex**, then **Open draft in Codex**. Check that **Codex → Local** shows the Studio Flow folder and setup text before sending. If the draft doesn’t open, choose **Copy setup text** and paste into a new Local chat in that folder.
2. Say whether you’re starting a project or joining one. If unsure, Codex checks for your team’s setup. Keep using that conversation if a reply is slow.
3. Give the local repo folders and confirm the account, team board and area. If a repo isn't on your computer, clone it first. New setups show all iterations in the selected area. Assign work to sprints in Azure DevOps. Return to Studio Flow to review the project. If the preview hasn’t appeared, choose **Check again**. To confirm, choose **Register on this computer**. No shared settings change.

If Azure CLI defaults to another directory, ask Codex to try the existing session with the confirmed directory first. A different default alone needs no sign-in. Respect permission denials.

The **Home Repo** shares the project map, templates and published Feature progress through Git. The map points to the board, code repos, workflow files and checks. Your checkout paths, queue defaults and run history stay on this computer. When joining, use the team's shared map and choose your own local folders. For one team staying in one code repo, we recommend using it as Home too. With several repos or teams, a dedicated Home per team reduces coordination. Teams can share code. Name a new Home yourself and confirm where it belongs. Joining keeps the existing name and settings. The app folder only runs Studio Flow.

## Project Setup

Choose **View full checklist** to see all the steps. After registration, it shows saved decisions, skips and what still needs review. **Checks by repo** shows coverage and deferrals. Keep Setup open as you answer in Codex. Choose **Finish setup in Codex** to resume the first unresolved decision. Codex checks your repos, recommends a choice with a reason and waits for your answer.

1. **Register the project.** Choose Home, give the local repo folders, connect the board and register on this computer.
2. **Context engineering.** Codex checks startup and follows a real example through the code and tests. Agree on the [testing strategy](setup-context.md) and what cannot run locally. Resolve open questions, then review the actual draft docs in Codex. Approving drafts saves them in Studio Flow; at 6.2 you’ll review the final changes before applying them.
3. **Review existing checks.** See what already runs locally or in CI.
4. **Choose what to add.** Add, defer or skip recommendations. Opt into a hook only if it helps.
5. **Agree on fast and full checks.** Pick a quick command for feedback before opening a pull request, then agree on the complete checks required before handing off the change. If the whole suite is quick, one command can cover both.
6. **Review, apply and verify.** Agree how to deliver a ticket, approve exact edits, save on this computer and run the agreed checks. Commit and push only with separate approval.

See a [finished Bootstrap example](examples/bootstrap/README.md) for the questions and the repo files they produce.

## Checks by repo

Start with detected checks. Expand **All checks** when useful. Pick capabilities, then reuse the team's tools. For example, an API might use Redocly for OpenAPI validity and oasdiff for breaking changes. UI teams might inspect Playwright screenshot diffs against approved images and use axe plus a keyboard walkthrough. A .NET repo might check pending EF model changes, rehearse an upgrade and run NuGet audit. Install nothing by default.

Record reviewed choices once in the code repo. Reuse a matching table in `docs/quality.md` or `QUALITY.md`, or add `studioflow/checks.md`. The latter takes precedence. Keep the displayed check names, three columns and a real command, job, config reference or reason.

| Check | Decision | Evidence or reason |
| --- | --- | --- |
| Unit tests | Covered | Local · node --test |
| Dependency security | Covered | CI · ci/security.yml#packages |
| Secret scanning | Deferred | Revisit with the platform team next sprint |
| Performance budgets | Not planned | No timing goal for this sample |
| Visual checks | Not applicable | This service has no UI |

For **Covered**, start with `Local · `, `CI · `, `Both · ` or `Team · `. A CI-only check counts. Confirm its source. Coverage says where the check lives. A pass needs evidence on the current revision. Unanswered or incomplete rows need review. Revisit a deferral or changed choice in Codex. Only separately agreed delivery gates affect readiness.

## Optional

- **Setup story.** Link one existing User Story, ask Codex to draft one for approval, or skip. An unavailable board does not block this choice. Pipeline creation is coming later.
- **Hooks.** For interactive delivery, consider the [Codex completion check](delivery.md#interactive-delivery). Only consider Git pre-push for a separate need such as linting human pushes. Keep existing hooks. Review the code and approve installation and trust separately.
- **Details for Codex.** The [registration checklist](../../plugins/studio-flow/skills/bootstrap-project/references/checklist.md) and [setup actions](setup-actions.md) explain exactly when to wait and how to resume.
