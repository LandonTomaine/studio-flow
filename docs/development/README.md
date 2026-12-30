# Development

[Build locally](../../README.md#start-from-source) and check [branching and review](../../CONTRIBUTING.md#branches-commits-and-review). Start with the behavior you need to change.

| Task | Example and guide |
| --- | --- |
| Add a use case | [QueueStory.Handle](../../src/StudioFlow.Application/Delivery/QueueStory/QueueStory.cs) verifies scope before moving a ticket and saving a run. See [backend](backend.md). |
| Change a page | [Feature](../../src/StudioFlow.Web/Pages/Work/Feature.cshtml) renders a step and its documents. See [frontend](frontend.md). |
| Test a rule | [Runner_ShouldStartOneTurn_WhenCodexConfirmsAConstrainedSandbox](../../tests/StudioFlow.Tests/Delivery/SandboxTests.cs) arranges a local fixture, drives it once and compares the conversation and turn count. See [quality](../quality.md). |
| Choose a focused check | See the [tools index](../../tools/README.md). |
| Prepare source | Use the [release checklist](release-checklist.md). Keep optional future work in the [backlog](backlog/README.md). |
