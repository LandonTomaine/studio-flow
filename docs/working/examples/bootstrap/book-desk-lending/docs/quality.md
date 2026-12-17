# Quality checks

| Check | Decision | Evidence or reason |
| --- | --- | --- |
| Build and types | Covered | Local — dotnet test test/BookDesk.Tests builds with warnings as errors. |
| Unit tests | Covered | Local — dotnet test test/BookDesk.Tests --filter FullyQualifiedName~LoanPolicyTests |
| Integration tests | Covered | Local — dotnet test test/BookDesk.Tests applies the real SQLite migration. |
| Dependency security | Covered | Local — restore audits packages and treats warnings as errors. |
| Architecture | Covered | Local — the full suite checks that the domain assembly does not reference EF Core or the app. |
| Visual checks | Not applicable | Command-line app. |
| OpenAPI validation | Not applicable | No HTTP API. |

There is no live PR pipeline in the example. The agreed full check is the local suite. No hook is installed.
