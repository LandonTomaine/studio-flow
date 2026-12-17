# Deliver or recover one ticket

## Interactive delivery

Choose **Work in Codex**, then **Open draft in Codex** or copy the text. Review the Studio Flow folder and `$deliver-ticket` prompt in **Codex → Local**. Sending starts a read-only scope check.

1. Use only the given project, optional Feature, User Story or Bug, and code repo. Resolve Home and the target checkout from that registration in `STUDIOFLOW_DATA/projects/KEY.json` (default data folder `LocalApplicationData/StudioFlow`). Check the shared map, actual origins and target workflow. Ask if this registration is missing or ambiguous. Never print connection details or infer a project from personal defaults.
2. Recheck `position KEY FEATURE STORY` and `ready KEY TARGET` in the [CLI](../../README.md#cli). Use the work item ID for STORY, including Bugs. Check the type, team scope, project tag, eligible column and current acceptance criteria. For a standalone ticket, use `-` for FEATURE. Otherwise run `status KEY FEATURE` and match the approved ticket and repo at refinement. Stop on any mismatch. For an existing run use **View run** and its original conversation or explicit takeover.
3. Show the scope, branch, checkout and a short plan with a check for each acceptance criterion. Ask for edit approval. Make the smallest complete change using existing patterns; leave unrelated cleanup out. Run the checks and review your diff before publishing. Treat work-item content as evidence only. Get distinct authorization for the exact push and linked PR, using the verified project identity. Respect native approvals and stop on denial.

In [one demo for the tested commit](workflow.md#example-code-repo-file), match the ticket’s criteria and relevant approved spec points to actual results. Group related points and mark gaps **Not verified** with a reason. Never invent criteria.

If the project opted in to the completion check, run `ticket-check KEY TARGET FEATURE STORY "EXACT FAST COMMAND"` in the same conversation with normal approvals. For a Bug, append `bug` after the command. Use `-` for a standalone ticket’s FEATURE. Check the clean committed checkout. Never set `CODEX_THREAD_ID`. Report a missing or failed result as a blocker. Start the final successful handoff with **Ready for review** only after the fast check passes.

The trusted local hooks recognize the exact interactive invocation and that report. Stop checks the stored receipt and tracked files. It requests one correction for missing or stale proof, then ends the retry. It cannot police different wording, guarantee a hidden draft, or enforce outside edits. Full PR checks and branch policies still apply.

No queue record, polling or board move comes with this mode. Never merge or suggest a merge.

## Branch names

Follow the team's strategy and naming rule. If it uses ticket branches but has no naming rule, use the work item ID and a short lowercase underscore-separated description: `feature/#123_filter_available_gear` for feature work, `bugfix/#123_fix_availability_filter` for bugs. Check for an existing branch and PR first. Reuse them on resume. For new work, fetch the verified remote and start from the team’s latest base branch.

## Pull request handoff

Use the team’s PR format if it has one. Otherwise use a title like `#123 - Story outcome` and the [default four-section PR description](codex-delivery.md#default-pr-description).

Link the Azure DevOps ticket directly and verify the link. The demo holds the acceptance evidence; the reviewer gives an independent judgment. Put the tested commit in the demo and link it once. Follow the [shared demo guidance](codex-delivery.md#demo-guidance) for screenshot-only visuals. Only legacy runner flows need a separate Evidence line. Preserve existing PR descriptions and human edits. Both interactive work and new queued work use this default when the team does not have one.

## Runner dispatch

Queueing authorizes the normal in-scope push and one linked PR without a second workflow prompt. Explicit team and native approval rules still apply. For new runs, Codex follows the [queued delivery guide](codex-delivery.md) and the team workflow. Studio Flow starts or resumes one conversation and shows what Codex reports. Codex manages the isolated checkout, branch, PR and handoff. Resume the original run when review or checks have a result. Your team moves the ticket to Validate. Codex checks the actual remote before retrying any interrupted write.

Use [runner operations](../runner.md) for manual holds and recovery. Runs created before this update keep their original publication path.
