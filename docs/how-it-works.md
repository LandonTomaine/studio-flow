# How Studio Flow works

Studio Flow shows the next action. Use Codex to do the work and Azure DevOps to review the results.

## 1. Set up a project

Choose **Set up a project**. Review the folder and draft in Codex, then send it. Connect your team's board and repos. Agree on how to run the project and what to test. Review the proposed edits before saving.

The Home Repo shares the project map and approved decisions. Teammates join with their own paths and sign-ins. **Save on this computer** only updates this computer.

## 2. Plan a Feature

Start with an idea or an existing work item. Agree on requirements, design and small stories with clear acceptance criteria. Review the proposed Azure changes. You choose each story to deliver.

Choose **Plan QA cases in Codex** on a story or bug at any time. You can queue work while coverage is incomplete.

## 3. Deliver a ticket

Choose **Work in Codex** to supervise a change in the registered checkout. Or enable the runner and queue one story or bug. Queueing moves it to **Build** and Codex works in a separate Git worktree. Codex runs the agreed checks, reviews the change and links the PR and demo.

**Open PR** takes you to Azure Repos. Choose **Have Studio Flow check PR feedback** to address comments. The next ticket waits until all required PRs merge or you cancel the run.

When you merge, leave work item completion off. Verify the result, then decide when to move the ticket to **Validate**. A failed acceptance check can lead to another fix or a linked bug. Your team closes the Feature.
