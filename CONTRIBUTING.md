# Contributing to Studio Flow

Start with [the Windows build](README.md#start-from-source). Choose one behavior, read its [development guide](docs/development/README.md) and add a failing example before fixing it. Keep unrelated changes out of the diff.

## Branches, commits and review

- The source branch was `main`. Check the destination's base and protections. The project documents no mandatory branch prefix or ticket-number format. The Book Desk guide and fallback ticket branch names apply to example or connected projects.
- Write a short action-led subject, such as `Keep the PR link visible when access fails`. Describe any compatibility or recovery impact in the body.
- Before proposing a PR, run `npm run validate` and the [relevant extended checks](docs/quality.md). Explain the behavior, evidence and gaps. Include a sanitized screenshot for a visible change when useful. Keep personal paths and live data out of the diff and review.
- Share only with authorization. Follow the destination's review process. This source snapshot establishes no required reviewer count or merge strategy.

Use [private security reporting](SECURITY.md) for suspected vulnerabilities. Third-party notices apply to their named materials. This snapshot includes no Studio Flow license.
