# Book Desk: lending

Desk staff use this console app to check out and return individual library copies. It runs on .NET 11 and stores only fictional demo member IDs in a local SQLite file. The first run applies the EF Core schema and seeds two readers and four copies. No server or account.

From this directory:

```sh
dotnet run --project src/BookDesk -- --db bookdesk.db catalogue
dotnet run --project src/BookDesk -- --db bookdesk.db borrow ATLAS-1 demo-reader
dotnet run --project src/BookDesk -- --db bookdesk.db return ATLAS-1
dotnet test test/BookDesk.Tests --filter FullyQualifiedName~LoanPolicyTests
dotnet test test/BookDesk.Tests
```

Run catalogue again between commands to see `ATLAS-1` go from **On shelf** to **On loan** and back. Choose a new database filename for a fresh demo. If you put this sample in its own repo, review [gitignore.example](gitignore.example) before using it as the ignore file.

Browse the [team docs](docs/README.md) or start from the [ticket workflow](studioflow/workflow.md).
