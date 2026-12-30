# Quality checks

| Check | Decision | Evidence or reason |
| --- | --- | --- |
| Unit tests | Covered | Local — node --test |
| Secret scanning | Deferred | Review before the first hosted deployment. |
| Visual checks | Not applicable | Command line only. |
| OpenAPI validation | Not applicable | No HTTP API. |

Run `node --test` with Node.js 24 or later for both fast and full checks. Developers cover filtering in the [catalogue tests](../test/catalogue.test.mjs). Check console output with the [README example](../README.md). QA explores how staff use the results. There are no remote-only checks. These checks cannot prove behavior with a live library inventory.
