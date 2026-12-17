# A finished Bootstrap example

[Book Desk](book-desk/README.md) is a tiny lending-desk catalogue. It runs and its tests pass without Azure DevOps. The example uses one repo for Home and code. The [sample project map](project-map.example.json) shows the shared setup file separately; its Azure values are fictional. A real map would live at `studioflow/projects/book-desk.json` at the root of the Home Repo. Don't register the sample map or use it as evidence.

Need to show a larger repo with business decisions, architecture and data rules? See the [Book Desk Lending example](lending.md). Use this small version when one short guide is enough.

## From the conversation to the files

Inspect first. Explain why each unanswered decision matters. Ask independent questions together and wait before any follow-up that depends on an answer. The examples below assume the check has already found the stated evidence.

| Step | Ask if the repo doesn't answer it | What the agreed answer changes |
| --- | --- | --- |
| 2 Set context | “The docs say people browse the catalogue, but don’t say who uses it. Who looks up titles today?” If an existing doc already answers, don’t ask. | [Product scope and terms](book-desk/docs/product/book-desk.md) describe the current catalogue and its users. The [README](book-desk/README.md) keeps the verified run command. [Working on the code](book-desk/docs/development/working-on-the-code.md) points to one rule and its tests. |
| 3–5 Review and choose checks | “Use `node --test` as your quick check?” After they decide and you verify there is no required PR build: “Use the same suite for the full check?” Ask about hooks afterward. | [Quality checks](book-desk/docs/quality.md) show what's covered locally, deferred or not applicable. The team skipped the optional hook. The map records the two agreed gates, not every quality decision. |
| 6.1 Define delivery | “This repo has no Git guide. Can we keep branching and commit rules in one page? I'd suggest `#ticketnumber - short description`; what do you use?” | [Branching and commits](book-desk/docs/development/branching-and-commits.md) owns those rules. The [ticket workflow](book-desk/studioflow/workflow.md) links to them and shows each step, its completion evidence, and the next action or blocker. |
| 6.2 Review | “The Git rules go in the development guide, the steps for one ticket go in the workflow, and the project map links your board and repo. Here's exactly what would change.” | Show the exact changes and wait for approval. Only approved edits are applied. Keep changing files, saving local settings and publishing to Git separate. |
| 6.3–6.4 Save and verify | “Review which checkout and checks Studio Flow will use on this computer. After you save, I'll run the agreed suite.” | The app records actual verification results for that checkout. The example map doesn't contain a local path or a passing receipt. |

Don't propose files before the conversation. For example, if the team says only desk staff use the catalogue, keep the README's run steps and propose adding that one fact to the existing product page. Suggest a new page only when the current docs don't have a useful home for the agreed guidance. Review the short **keep / add / update** list before saving the inspection. Don't write files until the edit review.
