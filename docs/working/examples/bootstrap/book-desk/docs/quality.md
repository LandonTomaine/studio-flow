# Quality checks

| Check | Decision | Evidence or reason |
| --- | --- | --- |
| Unit tests | Covered | Local — node --test |
| Secret scanning | Deferred | Review before the first hosted deployment. |
| Visual checks | Not applicable | Command line only. |
| OpenAPI validation | Not applicable | No HTTP API. |

The same small test suite is the quick and full check for this example. No PR CI or optional local hook is configured. Change those choices when the repo needs more coverage.
