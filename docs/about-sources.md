# Inspiration

## Design principles

### Context engineering for Codex

Start with the current task. Load more context as decisions come up.

- **Progressive disclosure** - start with a short `AGENTS.md` that points Codex to the relevant guide. Open the rest only when the work needs it.
- **Brevity** - prefer a direct instruction like "Run tests before pushing."
- **Just enough context** - give Codex the agreed scope, the relevant decision, and an example it can follow. Leave unrelated docs out.

### Guardrails and checks

- **Make it hard to do the wrong thing** - stop when approval or evidence is missing, and say what to do next.
- **Prefer deterministic checks.** If a test can answer the question, run it instead of asking Codex to guess.

## A guide through each decision

The Codex Cookbook and Harness Engineering spell out what to do and how to tell when it's done. That's why Setup and Feature planning have numbered steps.

- [OpenAI · Iterating development workflows with Codex](https://developers.openai.com/cookbook/examples/codex/iterating-development-workflows-with-codex)
- [OpenAI · Harness engineering](https://openai.com/index/harness-engineering/)

## A short workflow for each ticket

Symphony keeps job instructions in the repo. Studio Flow uses a Markdown workflow for each code repo. You choose the Azure DevOps ticket to start.

- [OpenAI · Symphony](https://github.com/openai/symphony)
- [Symphony §5 · Repository workflow contract](https://github.com/openai/symphony/blob/main/SPEC.md#5-workflow-specification-repository-contract)

## Progress you can come back to

OpenSpec and OpenAI's Performance Factory save enough context to pick work back up. Here, teammates can get the agreed checkpoint from Git without reading someone else's Codex chat.

- [OpenAI · Performance Factory](https://openai.com/index/how-openai-performance-factory-keeps-chatgpt-fast/)
- [OpenSpec · Workflows](https://github.com/Fission-AI/OpenSpec/blob/main/docs/workflows.md)
- [OpenSpec](https://github.com/Fission-AI/OpenSpec)

## Guided work and an optional queue

Uber's playbooks showed how a repeatable task can come with its own instructions and checks. Work in Codex yourself or queue a ticket when you're ready.

- [Uber Engineering · PortCon playbooks and Minion](https://eng.uber.com/slides/portcon/deck.html)
- [Uber · An efficient software factory](https://www.uber.com/us/en/blog/efficient-software-factory/)

## Guidance and real checks

Lydia Hallie's talk and the Codex and Claude guides recommend writing down what the agent can't learn from code. If a test can enforce it, use that instead of another paragraph.

- [Lydia Hallie · AI Engineer Code talk](https://ai.engineer/code/2026/talks/lydia-hallie)
- [Anthropic · Claude Code best practices](https://code.claude.com/docs/en/best-practices)
- [OpenAI · Customizing Codex](https://learn.chatgpt.com/docs/customization/overview)
- [Anthropic · Context engineering](https://www.anthropic.com/research/effective-context-engineering-for-ai-agents)
- [Anthropic · Review against your spec](https://code.claude.com/docs/en/best-practices#review-against-your-spec)
- [Anthropic · Harness design for long-running apps](https://www.anthropic.com/research/harness-design-long-running-apps)
- [Anthropic · AI-native SDLC](https://claude.com/resources/articles/the-ai-native-sdlc-playbook)
- [Google Research · Harness²](https://github.com/google-research/harness2)

## Ask before building

Matt Pocock's skills ask about the decisions the repo can't answer before writing a spec. His Home Repo idea also gave us a place for guidance a team wants to share.

- [Matt Pocock · Skills](https://github.com/mattpocock/skills)
- [Matt Pocock · From questions to a shipped feature](https://www.aihero.dev/watch-me-ship-a-21-000-line-feature-with-mattpocock-skills~ez95n)
- [Matt Pocock · Home Repo](https://www.aihero.dev/the-home-repo-pattern)

## Small, testable stories

Ron Jeffries and Superpowers point toward work you can check in small pieces. For each ticket, agree on an example of what should happen before anyone builds it.

- [Ron Jeffries · Getting Small Stories](https://ronjeffries.com/xprog/articles/getting-small-stories/)
- [Ron Jeffries · Slicing, Estimation, Trimming](https://ronjeffries.com/articles/015-jul/slicing/)
- [Ron Jeffries · Story Points Revisited](https://ronjeffries.com/articles/019-01ff/story-points/Index.html)
- [Superpowers](https://github.com/obra/superpowers)

## A useful failure message

A failed check should tell you what to fix. If a file changed after approval, tell the user which file to review again.

- [Anthropic · Writing tools for agents](https://www.anthropic.com/research/writing-tools-for-agents)
- [W3C · Error Suggestion](https://www.w3.org/WAI/WCAG22/Understanding/error-suggestion.html)

## Evidence for the next reviewer

A reviewer needs to know what changed and what was checked on the current commit. We link one short demo from the PR. People decide whether to approve and merge.

- [Microsoft · Azure Repos branch policies](https://learn.microsoft.com/azure/devops/repos/git/branch-policies?view=azure-devops)
- [OpenAI · Evaluating agent-to-engineer handoffs](https://openai.com/index/how-openai-performance-factory-keeps-chatgpt-fast/#evaluating-agent-to-engineer-handoffs)
- [OpenAI · Codex workflow retrospective](https://developers.openai.com/cookbook/examples/codex/iterating-development-workflows-with-codex#retrospective)
