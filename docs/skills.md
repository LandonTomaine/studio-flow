# Codex skills

Choose a project action, then **Open draft in Codex**. Check the Studio Flow folder in **Codex → Local** before sending. If the draft doesn’t open, choose **Copy** and paste into a new Local chat in that folder.

| Skill | Job |
| --- | --- |
| [Bootstrap project](../plugins/studio-flow/skills/bootstrap-project/SKILL.md) | Choose **Set up a project** on Projects. Follow the [setup guide](working/bootstrap.md) for sending and local review. |
| [Finish setup](../.agents/skills/finish-setup/SKILL.md) | Resume [Project Setup](working/setup-actions.md) at the saved decision after registration. |
| [Feature lifecycle](../.agents/skills/workflow/SKILL.md) | Scope one ticket or start or resume a Feature in Codex using `$workflow feature 123` or a supported client equivalent. Gather intake, clarify Product decisions, write PRD/TDD, slice work, and record human-approved checkpoints and agreed Azure DevOps artifacts. |
| [Acceptance test cases](../.agents/skills/acceptance-cases/SKILL.md) | Draft functional cases, reuse existing cases, show local creates/updates, and publish only human-approved selections through Azure DevOps. Keep this separate from unit tests. |
| [Deliver ticket](../.agents/skills/deliver-ticket/SKILL.md) | Choose **Work in Codex** for a User Story or Bug. Send the `$deliver-ticket` draft to start [interactive delivery](working/delivery.md#interactive-delivery) with a read-only scope check. |

### Queued delivery

**Queue story** and **Queue bug** send work to the [runner](runner.md#queue-a-ticket). It supplies [built-in instructions](working/codex-delivery.md) for implementation, recovery or PR feedback. Codex reads the team's workflow in the code repo. You don't need to send a skill draft.

### Bootstrap interview

Context engineering uses the bundled [Grill Me](working/vendor/grill-me.md) and [Grilling](working/vendor/grilling.md) files from [Matt Pocock’s skills](https://github.com/mattpocock/skills/tree/dc4eb4d7e5e8c7a6720fb10d7823984ad11b49bf) under their [MIT license](working/vendor/matt-pocock-skills-LICENSE.txt). The setup guide scopes the interview; no additional installation is needed.

### Feature drafting

[`$workflow`](../.agents/skills/workflow/SKILL.md) coordinates the [Feature stages](working/feature.md). Use [`$draft-prd`](../.agents/skills/draft-prd/SKILL.md) for product requirements and [`$draft-tdd`](../.agents/skills/draft-tdd/SKILL.md) for technical design after PRD approval.

### Skill or instruction?

Use a [skill](https://learn.chatgpt.com/docs/build-skills) for work worth running on its own or sharing, such as project setup or a manual audit. Codex can discover it before loading its instructions. Keep a small step like confirming a test command in the workflow.

## Manual audits

Open the Studio Flow source checkout for these two audits. Invoke them explicitly. Each reports findings and proposed fixes without editing files.

- [`$audit-docs`](../.agents/skills/audit-docs/SKILL.md) reviews skills, prompts, links, examples and clarity.
- [`$audit-architecture`](../.agents/skills/audit-architecture/SKILL.md) compares code with decisions and traces important behavior to checks or manual evidence.
