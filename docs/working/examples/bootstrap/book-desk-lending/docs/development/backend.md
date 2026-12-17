# Backend conventions

Validate command shape at the console boundary. Keep member eligibility and loan dates in [LoanPolicy](../../src/BookDesk.Domain/LoanPolicy.cs). The [lending slice](../../src/BookDesk/Features/LendingDesk.cs) is the example for turning a rejected operation into a message staff can act on.

For a routine display change, follow the nearby code and tests. Read the [data-access guide](data-access.md) when a change alters a write, schema or transaction boundary.
