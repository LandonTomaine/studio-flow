# Working on the code

Put catalogue decisions in [catalogue.mjs](../../src/catalogue.mjs); keep argument parsing and output in [desk.mjs](../../src/desk.mjs). A search returns the same result for the same input; it doesn't mutate stock or write to a file.

Use [the catalogue tests](../../test/catalogue.test.mjs) as the example: test behavior with a few records and name each case `X_Should_When`. Run the checks in the [README](../../README.md). There is no formatter or linter to work around.
