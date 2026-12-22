"""Windows evidence policy: probe_details(row, check) names the required observation."""
from obligations import DIFFERENCES


# Keep these separate from case receipts: no stub or decoded-wire scenario
# earns credit for an integrated case.
# These safety and extension checks have no whole-case ID. A filtered TRX
# cannot establish the foundation just by passing all the tests it contains.
CONTRACT_CHECKS = {
    'CorpusTests.PinnedInputsMatchCommittedChecksumsAndCaseCounts',
    'ContractTests.SchedulerRejection_DoesNotInvokeOnWrongThread',
    'ContractTests.Parse_RecoversWithoutLoggingInput',
    'ContractTests.Redaction_CoversRegisteredArrayElementsAndDenylistWithoutMutatingModel',
    'ContractTests.Envelope_PreservesLegacyActionFields',
    'ContractTests.TypedArray_UpdatesNotifyOnlyUntilUnsubscribe',
    'SessionTests.CorrelationIsSingleUseAndBoundedAcrossResetAndSurfaceReuse',
    'SessionTests.TimeoutAndShutdownNeverReplayAnAcceptedRequest',
    'SessionTests.PeerCancellationCodeIsAnErrorNotLocalCancellation',
    'SessionTests.TimedOutHandlerKeepsCapacityUntilItActuallyStops',
    'SessionTests.SyncAndDisclosureAreAtomicAndFailClosed',
    'SessionTests.StaticNestedAuthorizationPrecedesEveryArgumentAndHandler',
    'SessionTests.RejectedDispatcherDoesNotFallBackToWrongThreadOrRetry',
    'SessionTests.QueuedCompletionsRespectSurfaceAndSessionGenerations',
    'SurfaceDataTests.SharedBudgetIncludesDataOnlyAndReservedSurfaceIds',
    'SurfaceDataTests.ReplacementsNotifyOnlyChangedInstancesAndNeverRetainCallerObjects',
    'EvaluationTests.TemplateSizeAndNodeLimitsRecoverOnTheNextParse',
    'EvaluationTests.ScopedTemplateReadsInnermostIndexAndOnlyItsOwnDependencies',
    'EvaluationTests.NestedTemplateUsesEnclosingCallCatalogAndNeverReinterpretsModelData',
    'EvaluationTests.RegexLimitsCountScalarsAndBoundWorkPerMatch',
    'EvaluationTests.LimitsApplyPerEvaluationAndDoNotPoisonTheNextRead',
    'EvaluationTests.BooleanDeclarationsAreCatalogScopedAndDoNotRewriteModelOrUntypedArguments',
    'VersionBoundaryTests.PermissiveThemeRemovalIsConfinedToVersionOneCreation',
    'VersionBoundaryTests.VersionedDeleteNeverBecomesLegacyDelete',
    'ProbeFunctionTests.RecordingFunctionReceivesTypedChangesAndInjectedEnvironment',
}

MOUNTED_CHECKS = (
    'legacy-form', 'legacy-layout', 'legacy-image', 'mounted-Ada',
    'mounted-Lin', 'mounted-Hello Inline v1.0', 'mounted-Hello Ada', 'mounted-Lin!',
    'text-adapter', 'session-cancellation', 'missing-surface', 'rpc-stream',
    'nested-event', 'scoped-action', 'depth', 'weighted-slots',
    'guarded-edit', 'template-slots', 'mutation-rollback', 'accessibility',
    'safety',
)

NATIVE_PROBES = {
    ('probe', 'inline-text', 'Text', 'Card'): ('core/adapter_conformance.yaml', 'single_message_v10_surface_render', 'inline-text'),
    ('probe', 'media-policy', 'media', 'none'): ('core/adapter_conformance.yaml', 'media_components_bind_url_and_name', 'media-policy'),
    ('probe', 'local-activation', 'Probe', 'none'): ('core/rpc_functions.yaml',
        'test_rpc_call_renderer_function_nested_template_user_activation_allowed', 'local-activation'),
    **{('boundary', name): (suite, name, check) for (suite, name), check in DIFFERENCES.items()},
}
PROBES = {
    'media-policy': ('TextTests.MediaPolicyAsync', 'Deny remote by default, honor allowlist and address policy, refuse after delete', []),
    'inline-text': ('TextTests.ReferenceAsync', 'Immediate production TextBlock greeting and matching model', ['Card']),
    'local-activation': ('SessionTests.RunAsync', 'Reject programmatic invocation, allow authorized local gesture', ['Probe']),
    'capacity': ('ProcessorTests.Boundaries', 'Reject 4000 without mutation, cap definitions, delete and recover 1000', ['Border']),
    'version-isolation': ('ProcessorTests.Boundaries', 'Reject 0.9, return no legacy model, preserve 1.0', []),
    'deny-direct': ('ProcessorTests.Boundaries', 'Reject declaration and direct RPC without execution', ['counting handler']),
    'deny-nested': ('ProcessorTests.Boundaries', 'Reject declaration and nested RPC without execution', ['counting handler']),
    'automation-properties': ('AccessibilityProbes.Run', 'Explicit native properties or label source per step, stable root and teardown', None),
    'bound-arguments': ('CorpusTests.SharedBinding', 'Resolved value, argument order and exact dependency', []),
}


CALL_EXPECTATIONS = {
    'typed-arguments': 'Exact typed date or currency arguments in declaration order',
    'ordered-arguments': 'Both pluralize calls retain numeric values, keys and branch strings in order',
    'nested-arguments': 'Typed and/or arrays and scalar not argument in fixture order',
    'template-inheritance': 'Defaultless template dispatches pluralize in the enclosing catalog with scoped values',
    'template-override': 'Named catalog wins over the surface default for the nested call',
    'nested-inheritance': 'Both levels use the enclosing catalog and forward the recorded inner results',
    'false-grouping': 'Invalid nested result reaches grouping as false',
    'true-grouping': 'Valid nested result reaches grouping as true',
    'boolean-operand': 'Nested invalid result reaches the scalar operand as false',
    'boolean-operands': 'Bound email and phone resolve in order and deliver [true, false]',
    'function-override': 'Explicit basic call reaches its recorder instead of the app-cat default',
    'catalogless-index': 'Each scoped template displays its zero-based runtime index alongside the recorder output',
}
CHECK_EXPECTATIONS = {
    'nested-arguments': 'Bound numeric price and USD reach the recorder; real Text displays Total: recorded',
    'typed-result': 'Injected failure retains code and message and defaults to blocking error',
    'message-fallback': 'Primitive false uses the rule message and blocks',
    'rule-order': 'Results preserve error, warning, error order and the fixture details',
    'severity-blocking': 'Only the two errors enter the blocking list; the warning remains visible in results',
    'pending-blocks': 'Both pending email checks block before the recording peer replies',
    'recovery': 'Same mounted owner changes from invalid to valid with no stale failures after update',
    'boolean-operands': 'Logical recorders receive [false, true], [false, true] and false, not result objects',
}


VIEW_EXPECTATIONS = {
    'ordered-child-slots': 'Mounted child IDs and values follow fixture order (both tab slots, not selection)',
    'late-fill-retains-parent': 'Empty slot receives real Text in the original parent and placeholder',
    'repeat-identity': 'Distinct occurrences preserve root and first slot through insertion and shrink',
    'relative-index': 'Each Text shows the expected zero-based index and relative name after each update',
    'scoped-write': 'One mounted property write changes the expected model path once',
    'dependent-refresh': 'Same dependent TextBlock displays the edit',
    'ordered-event': 'One matching timestamped action with resolved context before the local call',
    'local-only': 'Counter changes from 10 to 15 without another outbound message',
    'gesture-policy': 'Only activation reaches the navigation recorder; denial emits an error, not an action',
    'component-catalog-override': 'Default Text and custom badge property resolve together under distinct catalogs',
    'error-blocks': 'Injected false blocks with the fallback email message',
    'warning-allows': 'Warning and info details survive without blocking',
    'explicit-name': 'Automation name and help override the X label',
    'label-source': 'Implicit button child supplies Save Changes, not proof of inference',
    'ignore-legacy-theme': 'Explicit permissive mode renders the same Text and native styling as no theme',
    'unknown-diagnostic': 'Unknown type rejected at its component path without mounting',
    'cycle-rollback': 'Isolated cyclic update preserves the previous Text and definitions',
    'detach-subscriptions': 'Previously active binding released on removal or reset',
    'delete-clears-view': 'Wire deletion clears the host child, surface and active subscriptions',
    'replace-occurrence': 'Same ID gets a new Text view and the detached editor cannot write',
    'typed-write-no-feedback': 'One revision per boolean, array, number and date-time edit with matching model and Text',
    'reactive-source': 'Mounted URL and name values match before and after the image source update',
    'retain-inactive-state': 'First occurrence remains live while its view is detached from the panel',
    'trigger-content-slots': 'Ordered trigger and content occurrences with real body Text',
    'bound-values': 'Slider and date property sinks receive typed fixture values',
    'error-payload': 'Nested failure reports a sanitized EXPRESSION_ERROR with the request ID',
    'no-event-on-failure': 'Only request and error sent; no event, counter change or root replacement',
    'decoded-state': 'Decoded Direct JSON mounts expected slots, Text and bound values through confirmation',
    'scoped-edit': 'Scoped edits update once and feed the expected model or booking context',
    'disclosure': 'Deny complete metadata first, then approve the synthetic snapshot for the recording peer',
    'event': 'Each gesture sends exactly the expected timestamped action and ordered context when approved',
    'cleanup': 'Prior sources cannot write; final confirmation and reset leave no subscriptions or pending calls',
}


def probe_details(row, check):
    suite = row['suite']
    if suite in ('core/functions.yaml', 'core/multi_catalog.yaml') and check in CALL_EXPECTATIONS:
        # List scopes and Column children are evaluated directly. No container is mounted.
        return ('SharedCallTests.Arguments', CALL_EXPECTATIONS[check],
                [name for name in row['requires'] if name not in ('Column', 'List')])
    if suite in ('core/expressions.yaml', 'core/validation_result.yaml') and check in CHECK_EXPECTATIONS:
        substitutes = ['TextField', 'email (recording peer)'] if check in ('pending-blocks', 'recovery') else row['requires']
        return 'SharedCheckProbes.ReplayAsync', CHECK_EXPECTATIONS[check], substitutes
    if check in VIEW_EXPECTATIONS:
        conversation = suite.startswith('e2e/')
        substitutes = list(row['requires'])
        if check == 'component-catalog-override':
            substitutes.append('StatusBadge')
        if conversation or check in ('ordered-event', 'local-only', 'gesture-policy', 'error-payload',
                                     'no-event-on-failure', 'unknown-diagnostic', 'cycle-rollback', 'error-blocks', 'warning-allows'):
            substitutes.append('recording peer')
        if check in ('ordered-event', 'local-only', 'error-payload', 'no-event-on-failure'):
            substitutes.append('incrementCounter')
        if check == 'gesture-policy':
            substitutes.append('navigation recorder')
        method = 'ConversationAsync' if conversation else 'AdapterAsync'
        return 'SharedViewProbes.' + method, VIEW_EXPECTATIONS[check], substitutes
    return PROBES.get(check, (None, check, []))
