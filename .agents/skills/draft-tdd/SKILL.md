---
name: draft-tdd
description: Draft or revise a Studio Flow technical design document from the approved PRD and current repository evidence.
---

# Draft the technical design

Use the approved PRD revision for this Feature. If approval is unclear, return to `$workflow`.

**Inspect, then grill.** Open the registered target repo's relevant guidance, the actual entry point, the code or contract it calls, and the nearest tests. Tell the user which files you checked and what they establish. Do not ask for facts the repo can answer. Say if a source couldn't be checked; don't present an assumption as confirmed.

Use the [bundled Grill Me](../../../docs/working/vendor/grill-me.md) and [Grilling](../../../docs/working/vendor/grilling.md) interview before drafting. Propose the smallest approach that fits the repo. Explain a meaningful alternative and the consequence of the choice when one exists. Ask with your recommendation about open choices that change implementation, reuse, dependencies, permissions, failure behavior, or validation. Batch independent questions, wait, then follow up on dependent ones. Don't invent alternatives or reopen approved product decisions. Even when the repo settles every technical choice, state the approach, evidence and test plan and confirm them before drafting.

Follow [template selection](../../../docs/working/feature.md#drafts-and-templates) for approved Feature and repo templates, the shared Home fallback, and the [bundled technical design](assets/TDD.md). Omit irrelevant sections.

Show the actual draft before asking for approval. For a short design, show the full text in chat. For longer designs, provide an openable full preview and a short review summary. A saved filename plus summary alone is not the review. Invite changes and wait for explicit approval of this revision before drafting implementation tickets. Do not treat PRD approval or an answer to a design question as TDD approval. Return to `$workflow` for separate publication approval.
