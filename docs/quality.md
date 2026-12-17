# Quality checks and fixes

Use Windows x64 with the [pinned SDK](../global.json), PowerShell 7, Git, Node 24, npm and Edge. Start from clean source. The [CI workflow](../.github/workflows/validate.yml) runs these commands without deployment credentials.

```powershell
./tools/scan-source.ps1
npm run validate
npm run smoke -- --extended
```

The [scanner](../tools/scan-source.ps1) downloads and verifies a temporary Gitleaks binary. Scan a clean extraction before restoring. A second pass reads every UTF-8 file, including dependency locks. [Validation](../tools/validate.mjs) performs locked .NET restores, including Book Desk, audited npm installation with scripts disabled, formatting, lint, repository checks, a Release build, tests and standard headless smoke. The extended walkthrough uses synthetic setup, delivery, recovery and PR states. Both browser runs use local fixtures.

## First-party tests and architecture

Name xUnit Facts and Theories `X_Should_When`. Arrange a realistic small fixture, act through the boundary, then compare an explicit result or projection. [Example](../tests/StudioFlow.Tests/Delivery/SandboxTests.cs) checks whether a turn started. Include a failure path. Avoid assertions on implementation detail.

For a focused run after restore, use `dotnet test tests/StudioFlow.Tests -c Release --no-restore --filter FullyQualifiedName~Architecture`. After the Release build, use `node --test "tools/*.test.mjs"` to run the repository checks, including Windows launcher reuse with an isolated data folder.

| Diagnostic | Fix |
| --- | --- |
| SFARCH | Follow [the handler and its ports](development/backend.md). Move I/O to an adapter and route a write through its owning slice. |
| SFTEST001 / SFTEST002 | Rename the flagged test, or check solution membership, adapters and discovery. Every solution test assembly needs a fresh TRX with at least one passing test. |
| SFUI | Use [tokens and external modules](development/frontend.md). |
| SFDOC / SFSKILL | Check [the named assertion](acceptance.md#decision-coverage), heading or skill selection before updating guidance. |
| SFSEC | Remove sensitive data and replace it with a fictional fixture. Follow [security guidance](../SECURITY.md) for any exposure. |

Use `dotnet format StudioFlow.slnx --no-restore --include PATH` for C# and `npm exec --offline -- prettier --write --single-quote --print-width 110 PATH` for CSS and JavaScript. Review the diff. Resolve warnings at source.

## Protected settings

`npm run quality:check` uses [a reviewed snapshot](../tools/guard-quality.mjs) so a ZIP needs no Git history. The baseline pins seven protected files by SHA-256. Six match the preceding protected set byte for byte. The only .gitattributes change removes an obsolete `-text` exception for a deleted reference file. The remaining rule is `* text=auto eol=lf`. ESLint and Stylelint retain their complete scope and zero-warning limits.

SFQ001 scans all source lines for suppressions and skips. SFQ002 checks protected files and lint scope. [Mutation tests](../tools/guard-quality.test.mjs) exercise both. Restore the reported rule. Any intentional change needs independent review of the exact scope and reason before updating a pin. Never derive a passing baseline from the current checkout during validation.
