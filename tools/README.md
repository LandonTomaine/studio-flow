# Studio Flow development tools

Run commands from the Studio Flow root. See [quality checks](../docs/quality.md) for prerequisites and diagnostics. These scripts are for developing Studio Flow. The connected project's workflow names its own tools.

| When | Command | Purpose |
| --- | --- | --- |
| Before handing off | `npm run validate` | [Restore and audit dependencies, build, test and run standard browser checks](validate.mjs). |
| Before sharing source | `./tools/scan-source.ps1` | [Scan a clean source tree](scan-source.ps1) before restoring dependencies. |
| Changed C# after restore | `dotnet format StudioFlow.slnx --no-restore --verify-no-changes` | Check [EditorConfig](../.editorconfig) and SDK formatting. |
| Changed JavaScript, CSS or Razor | `npm run format:check` and `npm run lint` | Check formatting, lint and [UI conventions](design-checks.mjs). |
| Changed check settings | `npm run quality:check` | Verify [reviewed settings and limits](guard-quality.mjs). |
| Changed guidance | `node --test tools/repo-proof.test.mjs tools/bootstrap-example.test.mjs` | Verify links, private data checks and [setup examples](bootstrap-example.test.mjs). |

## After a Release build

| When | Command | Purpose |
| --- | --- | --- |
| Changed a page | `npm run smoke` | [Check the main screens](browser.mjs) in a headless browser. |
| Changed a guided browser flow | `npm run smoke -- --extended` | Add setup recovery, runner, queue and review fixtures. |
| Changed a tool or the launcher | `node --test "tools/*.test.mjs"` | Run script and [launcher](launcher.test.mjs) tests. |

## Internal files

Validation and CI call [source discovery](source-files.mjs) and [test receipt checks](test-receipts.mjs). Do not run them directly. [Screenshot hashes](reviewed-screenshots.json) identify approved images for scanning.

[bootstrap-hook.mjs](bootstrap-hook.mjs) supports [optional project hooks](../docs/working/setup-actions.md#optional-hooks). Install only after approval in the selected project. The [Markdig notice](markdig-notice.txt) belongs with [third-party notices](../THIRD_PARTY_NOTICES.md).
