---
name: draft-prd
description: Draft or revise the Markdown product requirements for a Studio Flow Feature during Product decisions.
---

# Draft product requirements

Use the Feature ID from `$workflow`. Read the intake, confirmed decisions, and evidence of the current behavior. The Feature description is a proposal, not an approved PRD.

**Grill before drafting.** Follow the [bundled Grill Me](../../../docs/working/vendor/grill-me.md) and [Grilling](../../../docs/working/vendor/grilling.md) interview in the current chat. Walk one real user journey: who is trying to do what, when the action appears, what it resets or preserves, and what happens in meaningful exceptions. Establish what stays out of scope. Verify facts from the product and repo; ask the user only for decisions that would change what someone sees or what QA verifies.

Ask independent questions together with one recommendation and a concrete example each. Wait and follow up on dependent decisions. Don't reopen settled choices or invent questions to meet a quota. A yes to one edge case approves only that answer. Before drafting, summarize the agreed behavior and ask the user to confirm that shared understanding, not to approve a PRD they haven't seen. On resume, reuse decisions already answered, reopen only gaps, and don't rewrite an already approved PRD unless asked.

Follow [template selection](../../../docs/working/feature.md#drafts-and-templates) for approved Feature and repo templates, the shared Home fallback, and the [bundled PRD](assets/PRD.md). Link evidence and decisions. Omit irrelevant sections.

Preview `studioflow/features/ID/PRD.md` for human review. Return to `$workflow` for approval and publication.
