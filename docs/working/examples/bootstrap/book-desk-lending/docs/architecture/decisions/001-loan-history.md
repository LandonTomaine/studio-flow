# ADR 001: Keep loans as records, not a flag on a copy

**Accepted.** Model a checkout as a dated loan. Close it by recording the return date. A filtered unique index allows only one open loan per copy; returned loans remain in the database.

The alternative was a borrower field on each copy. That would make availability simple but discard who had a copy and when it was returned. We accept a small query cost for traceability and a database-enforced invariant.

See the [EF mapping](../../../src/BookDesk/Persistence/BookDeskDb.cs) and the [return and reloan tests](../../../test/BookDesk.Tests/LendingDeskTests.cs). Revisit the model if the product adds reservations, not when merely changing catalogue output.
