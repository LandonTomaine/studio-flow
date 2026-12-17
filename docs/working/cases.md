# Acceptance coverage

Search for linked cases and relevant suites before drafting. Put a JSON array in the Feature's `cases.json`. Each item has a stable key, exact Azure title, one functional action sequence, its expected result, an intended story ID and an optional existing case ID.

```json
[{"key":"find","title":"Find a title","steps":"Enter Orbit.","expected":"Only Low Orbit remains.","storyId":42,"existingId":null}]
```

Review creates and updates in the Feature page. `status` shows explicit selections and SHA-256 fingerprints. Obtain approval of the exact selected actions, expected results, story and IDs. At step 5.1 pass each `case:KEY=FINGERPRINT` to the approval command. Reconfirm changed drafts. If the person declines publication, record that decision without a case fingerprint.

Codex creates or updates only approved Test Case work items and links them to the intended story. Use one Azure action/expected-result step per draft. Pass the published IDs to `prepare KEY FEATURE find=CASE_ID`. A different work item, link, title, action or expectation is not proof. If Test Plans access or a suitable suite is missing, distinguish a linked work item from suite membership. Never infer a manual pass from code validation.

If a later checkpoint cannot confirm a previously published case, the pending approval retains its original ID. Restore read access or correct the approved content and link through Codex, then retry the verification. Do not create a duplicate case to clear this warning.
