---
name: workflow
description: Begin intake for one Studio Flow Feature or ticket, or resume a numbered Feature from the selected project's Home Repo.
---

# Start a ticket or continue a Feature

Resolve [the selected project](../../../docs/working/feature.md#selected-project) first. Use only its team board.

- `$workflow new-feature project 'KEY'` starts intake without an ID. Ask for the title and context. Check for an existing match before proposing a new Feature.
- `$workflow ticket project 'KEY'` plans one User Story or Bug. Look for a match on this board. Agree on the outcome, acceptance criteria and code repo. A ticket can stand alone. Only use a Feature if the ticket belongs to it. For shared areas check the `studio:KEY` tag and flag conflicts. Don’t assign, tag or edit without approval. Stop after intake. To deliver, choose **Work in Codex** or the optional queue.
- `$workflow feature 123 project 'KEY'` continues that Feature. For `$workflow feature 123`, confirm the project if unclear.

For a Feature, follow [the Feature guide](../../../docs/working/feature.md). Check the live item and recorded status. Ask for the missing decision and confirm before creating or changing anything. During intake (1.1–1.3), never propose a branch or PR. Keep the checkpoint pending if the team has not authorized a policy-compliant direct share. Keep drafts separate from verified receipts. Azure DevOps owns ticket text: leave any `story.md` preview out of Git commits and PRs. Never infer completion from a chat, elapsed time or board state.
