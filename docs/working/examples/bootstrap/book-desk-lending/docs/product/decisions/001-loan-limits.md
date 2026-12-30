# BDR 001: Three active loans for 14 calendar days

**Accepted for the example.** Keep lending predictable at a small desk: a member may have three active loans, each due 14 calendar days after checkout. Late loans still occupy a slot until returned. Use the desk computer's date; no grace period or renewals in this release.

We chose this over limits by title or membership type so staff can explain the rule without managing a second policy. Revisit it if the library introduces special collections or different member plans.

Proof: [LoanPolicy](../../../src/BookDesk.Domain/LoanPolicy.cs) and [policy tests](../../../test/BookDesk.Tests/LoanPolicyTests.cs). The [lending tests](../../../test/BookDesk.Tests/LendingDeskTests.cs) check what the limit means for the next copy.
