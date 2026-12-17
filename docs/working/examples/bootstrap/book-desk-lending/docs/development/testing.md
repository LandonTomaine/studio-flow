# Testing

For a loan rule, use the [pure policy tests](../../test/BookDesk.Tests/LoanPolicyTests.cs). No database is needed. For a constraint, reopening a returned copy, or how a business rule affects a persisted record, use the [SQLite tests](../../test/BookDesk.Tests/LendingDeskTests.cs). They apply the real migrations and use a fresh in-memory database per test. Don't swap in a nonrelational fake to prove a SQLite constraint.

Follow `X_Should_When` as in the current tests. The [README](../../README.md) lists runnable commands. For demo evidence, show the relevant behavior, not a screen capture of the test count alone.
