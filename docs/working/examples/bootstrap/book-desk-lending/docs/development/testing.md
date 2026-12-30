# Testing

For a loan rule, use the [pure policy tests](../../test/BookDesk.Tests/LoanPolicyTests.cs). No database is needed. For a constraint, reopening a returned copy, or how a business rule affects a persisted record, use the [SQLite tests](../../test/BookDesk.Tests/LendingDeskTests.cs). They apply the real migrations and use a fresh in-memory database per test. Don't swap in a nonrelational fake to prove a SQLite constraint.

Follow `X_Should_When` as in the current tests. Developers use the .NET 11 [README commands](../../README.md) to run the fast policy tests and full suite. There are no remote-only checks. The in-memory database cannot prove file persistence across restarts. QA can explore that locally by reopening the same demo database. For demo evidence, show the relevant behavior, not a screen capture of the test count alone.
