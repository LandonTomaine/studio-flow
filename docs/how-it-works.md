# How Studio Flow works

Studio Flow shows your team what to do next. You keep using Azure DevOps for work items and Codex to plan and build.

## 1. Set up a project

Choose **Set up a project** to start or join. Open the setup prompt in Codex and send it. Codex helps you connect your team's board and repos, then agree on how to work in each repo and which checks to run. You can come back to the checklist later.

The **Home Repo** shares project settings, templates and published decisions with your team. If you work in one code repo, it can be Home too. **Save on this computer** saves your local setup. It doesn't publish changes to your team.

## 2. Plan a Feature

Start or open a Feature. Codex helps you agree on what users need, how to build it, and how to split it into tickets. You review the requirements and design. Once the team shares the checkpoint in Git, someone else can pick up without needing your chat.

## 3. Deliver a ticket

Choose **Work in Codex** to work on a story or bug yourself. It works with the runner off. If you enable the runner, you can queue a ready ticket and keep using Studio Flow while it runs one ticket at a time.

Codex builds the change, runs the agreed checks and opens a pull request. For UI changes, the demo uses screenshots. From the run page, **Open PR** takes you to Azure DevOps. After review, **Have Studio Flow check PR feedback** queues another look at the same PR.

Your team reviews the PR, moves the ticket to **Validate** when it's ready, and decides whether to merge. Studio Flow doesn't do that for you.
