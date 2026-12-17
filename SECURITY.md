# Reporting a security issue

Keep the report private. If the GitHub repository offers **Security → Report a vulnerability**, use that form. Otherwise use an existing authorized private channel with the maintainer or your organization's security team. If none is available, request a private route without disclosing the issue.

Include the source version or archive hash, Windows and tool versions, affected action, expected and observed behavior, and minimal steps with fictional data. Leave out credentials, tenant and board details, user paths, chat identifiers, run folders and raw logs. Never post sensitive details in a public issue or PR.

## Using Studio Flow at work

- Use only approved software and repositories. Review project instructions, validation commands and optional hooks before trusting them. Stop on any Windows or organization warning.
- Keep local data outside Git and shared drives. Use the intended Azure CLI identity and tenant. If a credential may have leaked, revoke or rotate it through the responsible service and follow your incident process.
- Begin with [supervised work](docs/working/delivery.md#interactive-delivery). The [runner policy](docs/architecture/decisions/adr-006-queued-run-permissions.md) checks the native filesystem report before each turn. It cannot guarantee network isolation, host integrity or the behavior of external tools.
- Stop on denial. Verify the last confirmed action before resuming. Never broaden native controls to get a ticket through.
