# ADR 001 · Local .NET and vertical slices

Accepted.

Keep [dependencies pointing inward](../README.md). Each action owns its rules and depends on small interfaces. The hosts and adapters use those rules through plain handlers. Compose them explicitly.

One SDK and server-rendered pages keep local startup simple. A single local event stream avoids duplicating decisions in a browser API. For setup, a short-lived CLI request lets the site verify its linked conversation and save the review under its writer lock.

The cost is discipline at the boundaries. [Architecture checks](../../../tests/StudioFlow.Tests/Architecture/Boundaries.cs) check references and host entry points. [Slice checks](../../../tests/StudioFlow.Tests/Architecture/ApplicationBoundaries.cs) reserve writes and conversation control for their owners.
