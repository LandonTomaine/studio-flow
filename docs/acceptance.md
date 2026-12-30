# Acceptance checks

Use the [validation commands](quality.md) for repeatable fixtures. [Release checks](development/release-checklist.md) identify what needs a real, authorized environment.

## Decision coverage

| [Decision](decisions/README.md) | Behavior to preserve |
| --- | --- |
| BDR 001 | [`QueueStory_ShouldRequireManualQueueing_WhenColumnIsEligible`](../tests/StudioFlow.Tests/Delivery/QueueAndResumeTests.cs) protects explicit selection. |
| BDR 002 | [`Approval_ShouldRejectSkippedSteps_WhenOnlyDocumentsExist`](../tests/StudioFlow.Tests/Features/CheckpointTests.cs) protects human decisions. |
| BDR 003 | [`Checkpoint_ShouldRequireExactArtifacts_WhenVerifyingFetchedTrunk`](../tests/StudioFlow.Tests/Features/GitHandoffTests.cs) verifies the shared handoff. |
| ADR 001 | [`Architecture_ShouldRejectOutwardDependencies_WhenCheckingCompiledAssemblies`](../tests/StudioFlow.Tests/Architecture/Boundaries.cs) and [`Architecture_ShouldNameTheOwner_WhenAPreviewAttemptsAWrite`](../tests/StudioFlow.Tests/Architecture/ApplicationBoundaries.cs) check dependency direction and slice ownership. |
| ADR 002 | [`Checkpoint_ShouldDistinguishLocalAndSharedState_WhenPublicationIsIncomplete`](../tests/StudioFlow.Tests/Features/CheckpointTests.cs) separates local and published decisions. |
| ADR 003 | [`Runner_ShouldKeepOneLeaseAndThread_WhenResuming`](../tests/StudioFlow.Tests/Delivery/QueueAndResumeTests.cs) checks recovery. |
| ADR 004 | [`RunState_ShouldSaveAtomically_WhenWindowsReaderBrieflyHoldsTheFile`](../tests/StudioFlow.Tests/Delivery/LocalStateTests.cs) and [`Activity_ShouldFilterSecrets_WhenMessagesSpanSeveralChunks`](../tests/StudioFlow.Tests/Delivery/ReviewTests.cs) cover local files and privacy. |
| ADR 005 | [`Continuation_ShouldQueueOneNewChat_WhenManualWorkIsFinished`](../tests/StudioFlow.Tests/Delivery/CodexDeliveryTests.cs) checks handback. |
| ADR 006 | [`Runner_ShouldKeepTicketWithoutDispatch_WhenSandboxIsUnsafeOrUnknown`](../tests/StudioFlow.Tests/Delivery/SandboxTests.cs) and [`FollowUp_ShouldPreserveTheBlocker_WhenReconnectingCannotVerifyPermissions`](../tests/StudioFlow.Tests/Delivery/SandboxTests.cs) cover initial refusal and a later reconnect. |

## Build to Validate

- **Before Build.** [`checkManualWorkItems`](../tools/browser.mjs) opens supervised work. [`checkStandaloneQueue`](../tools/browser.mjs) opens QA drafts without changing the ticket.
- **Queue.** [`QueueStory_ShouldVerifyTheBuildMove_WhenSelectedFromAnEarlierColumn`](../tests/StudioFlow.Tests/Delivery/QueueAndResumeTests.cs) checks the move and leaves the Feature alone.
- **Review.** [`checkPrFollowUp`](../tools/browser.mjs) checks the PR link and available actions. [`Queue_ShouldKeepTheSlotAcrossProjects_WhenTheFirstTicketHasNotMerged`](../tests/StudioFlow.Tests/Delivery/CodexDeliveryTests.cs) keeps the next ticket waiting.
- **Merge.** [`Poll_ShouldRequireEveryReportedMerge_WhenOneStorySpansRepositories`](../tests/StudioFlow.Tests/Delivery/AzureDeliveryTests.cs) uses simulated Azure responses. [`Poll_ShouldOnlyRemoveTheMergedCleanWorktree_WhenGitIsReal`](../tests/StudioFlow.Tests/Delivery/AzureDeliveryTests.cs) uses real Git.
- **Validate.** A person moves the ticket after verification. [`checkBuildToValidate`](../tools/browser.mjs) covers the older automatic handoff only.

### Recovery and order

Recover interrupted work before the next ticket. Keep an unconfirmed turn held. Confirm the existing branch, PR and original reviewer before retrying. See [operator guidance](runner.md#recovery).
