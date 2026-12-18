# Backend

Start with the [dependency map](../architecture/README.md). Put an action and the rules it owns together in Application. Use regular classes with explicit constructor dependencies. Share a policy when callers need the same decision. Add a validator only where there is real validation.

## Trace a queue request

1. [WorkItemQueuePreview](../../src/StudioFlow.Application/Delivery/QueueStory/WorkItemQueuePreview.cs) offers a display hint. The board can change before the click.
2. [QueueStory.Handle](../../src/StudioFlow.Application/Delivery/QueueStory/QueueStory.cs) resolves settings and calls `AuthorizeStory.Verify` for target readiness, live position and approved Feature scope or standalone criteria. A stale selection stops here, even between eligible columns.
3. The handler captures ticket and policy identity and calls `IRuns.Add`. [RunFiles](../../src/StudioFlow.Infrastructure/Storage/RunFiles.cs) owns persistence. [Studio](../../src/StudioFlow.Infrastructure/Studio.cs) wires the adapters.
4. [DriveRun](../../src/StudioFlow.Application/Delivery/DriveRun/DriveRun.cs) rechecks authority before dispatch. Current and [legacy](../../src/StudioFlow.Application/Delivery/DriveRun/LegacyDelivery.cs) delivery share the permissions gate. Keep legacy publication and board changes in their owning handlers.

## Extend a slice

- Put the interface needed by the handler in Application. Keep filesystem I/O, Git, Azure requests and Codex protocol details in Infrastructure. A host translates input and renders the result.
- Prefer an existing read handler over another copy of its rule. Send writes through the owning slice. Preserve cancellation, check identity at the write and reconcile uncertain outcomes before retrying.
- Add a success test and the failure that would otherwise permit a wrong write. See [test style and architecture checks](../quality.md#first-party-tests-and-architecture).
