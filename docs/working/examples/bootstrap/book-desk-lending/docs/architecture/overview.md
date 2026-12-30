# Architecture

- [Console entry point](../../src/BookDesk/Program.cs) parses commands and prints results. It does not decide loan terms.
- [Lending slice](../../src/BookDesk/Features/LendingDesk.cs) coordinates the lookup, rules and write in one transaction.
- [Domain policy](../../src/BookDesk.Domain/LoanPolicy.cs) has no EF Core dependency. Test it without a database.
- [SQLite model](../../src/BookDesk/Persistence/BookDeskDb.cs) owns persistence and schema constraints. See [why we keep loan history](decisions/001-loan-history.md).

Keep these boundaries without adding a repository interface or a new project for every command.
