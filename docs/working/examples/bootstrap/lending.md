# When the project needs richer docs

Start at the [Book Desk Lending README](book-desk-lending/README.md). Unlike the tiny catalogue, this version has policy decisions and actual EF Core writes. The [team docs index](book-desk-lending/docs/README.md) is for people to browse. [AGENTS.md](book-desk-lending/AGENTS.md) points only to material an agent might need for a particular change.

| If the repo can't answer… | Ask during setup | Expected output |
| --- | --- | --- |
| Is the term “book” a title or a physical copy? | “Would returning ATLAS-1 make every Ocean Atlas available, or just that copy?” | Capture project-specific meanings in [shared terms](book-desk-lending/docs/product/ubiquitous-language.md) if they're consequential. Keep terms in the overview if the list is short. |
| Do the docs and code disagree about the current loan limit? | “The tests count overdue loans as active, but this handbook says they don’t. Which describes the policy in use today?” Read the existing BDR before asking. | Link the [BDR](book-desk-lending/docs/product/decisions/001-loan-limits.md) if it settles the current policy. New policy decisions belong in refinement. |
| Does the repo already explain how returns are stored? | Don’t ask if the migration and tests prove returns close the record without erasing it. | The [ADR](book-desk-lending/docs/architecture/decisions/001-loan-history.md) explains why; [EF guidance](book-desk-lending/docs/development/data-access.md) links to the model and write transaction. |
| What does fast versus full testing prove? | “Run the policy tests for quick feedback? If there is no PR build, run the whole suite to verify the schema and borrowing behavior?” | Confirm each separately. [Quality checks](book-desk-lending/docs/quality.md) records what runs where; architecture and business decisions link to tests. |

Pick the right amount of context for the change:

- **Catalogue wording:** Start with console output and nearby tests. Don't read the loan policy or ADR.
- **Change eligibility or due dates:** Confirm the product decision first; go to the policy and its tests.
- **Change the schema or how returns are stored:** Read the relevant ADR and data-access conventions, then prove the invariant in SQLite.

The [example map](project-map-lending.example.json) is fictional and keeps local folders and proof out of shared configuration. No template, policy or check is adopted until the team agrees.
