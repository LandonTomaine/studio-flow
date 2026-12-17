---
name: audit-architecture
description: Review Studio Flow architecture and behavior coverage only when explicitly requested. Report findings without edits.
---

# Audit architecture and coverage

Use the requested scope, [coding guidance](../../../docs/quality.md) and [decisions](../../../docs/decisions/README.md). Compare the actual call path and dependencies with a canonical example such as [RegisterProject](../../../src/StudioFlow.Application/Projects/RegisterProject/RegisterProject.cs).

For each enforceable ADR or BDR rule, cite the test or deterministic check that would fail on a violation. Start with [Boundaries](../../../tests/StudioFlow.Tests/Architecture/Boundaries.cs). For a tradeoff, give a short manual verification note. Trace significant [requirements](../../../docs/product/requirements.md) through [acceptance](../../../docs/acceptance.md) to named tests or manual evidence. Check what the assertions actually prove.

Report file, violated rule, impact and fix. Separate existing checks from proposed ones. For a gap, describe a concrete failing scenario and where to check it. This audit authorizes no changes.
