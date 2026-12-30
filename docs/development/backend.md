# Backend

## Add or change a use case

- **Application** owns the decision. Extend the handler for the outcome you need. For a new outcome, group the handler and its rules under `src/StudioFlow.Application/<area>/<use case>/`. Use a plain class with explicit dependencies, like [ControlRunner](../../src/StudioFlow.Application/Delivery/ControlRunner/ControlRunner.cs).
- **Web** binds input, calls the handler directly and presents its result. Keep business rules out of the [PageModel](../../src/StudioFlow.Web/Pages/Setup/Settings.cshtml.cs).
- **Infrastructure** implements the interfaces the handler needs for files, processes, Git, Azure and Codex. See [RunFiles](../../src/StudioFlow.Infrastructure/Storage/RunFiles.cs) and wire the adapter in [Studio](../../src/StudioFlow.Infrastructure/Studio.cs).

## Reuse decisions and test the outcome

Reuse a handler for the same operation. Keep simple checks with the handler. Share a policy when several uses need the same answer. For example, [ProjectMembership.Issue](../../src/StudioFlow.Application/Boards/ProjectMembership.cs) returns the reason a ticket doesn't match, or `null` when it does.

Keep previews read-only. Recheck identity and revision before a write. Pass cancellation through and reconcile an interrupted write before retrying it.

Exercise the handler with a realistic fixture. Assert what changed on success and what stayed untouched on refusal. [RunnerControlTests](../../tests/StudioFlow.Tests/Delivery/RunnerControlTests.cs) checks that the runner stays enabled until it stops.
