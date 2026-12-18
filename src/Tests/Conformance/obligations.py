"""Pinned shared assertions. lookup(suite, case) does not consult execution results."""

DIFFERENCES = {
    ('core/message_processor_scaling.yaml', 'test_scaling_process_single_component_messages_composition_v10'): 'capacity',
    ('core/message_processor_v1_0.yaml', 'test_v10_get_renderer_data_model_filters_by_surface_protocol_version'): 'version-isolation',
    ('core/rpc_functions.yaml', 'test_rpc_call_renderer_function_requires_user_activation'): 'deny-direct',
    ('core/rpc_functions.yaml', 'test_rpc_call_renderer_function_nested_template_user_activation_allowed'): 'deny-nested',
}

# Each assertion is scoped to the original input. Identical labels on two
# fixtures do not allow either fixture's receipt to satisfy the other.
ADAPTER = {
    'tree_hierarchy_declared_order': ['ordered-child-slots'],
    'single_message_v10_surface_render': ['inline-text'],
    'progressive_arrival_placeholder_upgrade_in_place': ['late-fill-retains-parent'],
    'dynamic_repeater_list_insert_delete_reorder_and_index': ['repeat-identity', 'relative-index'],
    'two_way_binding_control_write_updates_dependents': ['scoped-write', 'dependent-refresh'],
    'action_execution_event_vs_local_function_call': ['ordered-event', 'local-only'],
    'user_activation_gated_function_gesture_vs_programmatic': ['gesture-policy'],
    'multi_catalog_mixed_surface_rendering': ['component-catalog-override'],
    'validation_results_error_disables_warning_allows': ['error-blocks', 'warning-allows'],
    'accessibility_attributes_and_implicit_label_override': ['explicit-name', 'label-source'],
    'v10_theme_dropped_in_permissive_mode_renders_like_none': ['ignore-legacy-theme'],
    'fallback_states_unknown_type_and_cyclic_diagnostics': ['unknown-diagnostic', 'cycle-rollback'],
    'teardown_unmount_releases_subscriptions': ['detach-subscriptions'],
    'delete_surface_unmounts_view': ['delete-clears-view'],
    'type_change_under_same_id_resets_view_state': ['replace-occurrence'],
    'removed_components_release_subscriptions': ['detach-subscriptions'],
    'two_way_binding_inputs_checkbox_choice_slider_datetime': ['typed-write-no-feedback'],
    'media_components_bind_url_and_name': ['reactive-source', 'media-policy'],
    'tabs_switch_content': ['ordered-child-slots', 'retain-inactive-state'],
    'modal_open_shows_content': ['trigger-content-slots', 'detach-subscriptions'],
    'divider_and_slider_datetime_render': ['ordered-child-slots', 'bound-values'],
    'agent_function_action_failure_reports_expression_error': ['error-payload', 'no-event-on-failure'],
}

FUNCTIONS = {
    'test_function_format_date_tr35_tokens': ['typed-arguments'],
    'test_function_format_currency_locale_and_symbol': ['typed-arguments'],
    'test_function_pluralize_categories': ['ordered-arguments'],
    'test_function_logical_and_or_not': ['nested-arguments'],
    'test_evaluate_function_v10_format_string_template_call_inherits_catalog_without_default': ['template-inheritance'],
    'test_evaluate_function_v10_format_string_template_call_inherits_named_catalog_over_default': ['template-override'],
    'test_evaluate_function_v10_format_string_template_call_inherits_catalog_nested': ['nested-inheritance'],
    'test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping': ['false-grouping'],
    'test_evaluate_function_v10_validation_result_coerced_in_format_number_grouping_valid': ['true-grouping'],
    'test_evaluate_function_v10_validation_result_coerced_in_not_operand_on_surface': ['boolean-operand'],
    'test_evaluate_function_v10_validation_result_coerced_in_and_operands_on_surface': ['boolean-operands'],
}

VALIDATION = {
    'test_validation_result_dynamic_object_return': ['typed-result'],
    'test_validation_result_boolean_fallback': ['message-fallback'],
    'test_validation_result_multiple_rules_preserve_order': ['rule-order', 'severity-blocking'],
    'test_validation_result_reactive_recovery_on_data_update': ['pending-blocks', 'recovery'],
    'test_validation_result_coercion_in_logical_and_or_not': ['boolean-operands'],
}

OTHER = {
    ('core/expressions.yaml', 'test_expression_parser_nested_function_call'): ['nested-arguments'],
    ('core/multi_catalog.yaml', 'test_multi_catalog_function_call_catalog_id_override'): ['function-override'],
    ('core/multi_catalog.yaml', 'test_multi_catalog_format_string_index_and_catalog_call_without_default'):
        ['catalogless-index', 'template-inheritance'],
    ('e2e/login_form_action.yaml', 'login_form_action'): ['decoded-state', 'scoped-edit', 'disclosure', 'event', 'cleanup'],
    ('e2e/newsletter_signup.yaml', 'newsletter_signup_round_trip'):
        ['decoded-state', 'scoped-edit', 'disclosure', 'event', 'cleanup'],
    ('e2e/restaurant_list_booking.yaml', 'restaurant_list_booking'):
        ['decoded-state', 'scoped-edit', 'disclosure', 'event', 'cleanup'],
}


def lookup(suite, case):
    key = suite, case['name']
    if key in DIFFERENCES:
        safety = DIFFERENCES[key]
        return [safety, 'local-activation'] if safety == 'deny-nested' else [safety]
    if suite == 'core/functions.yaml':
        if case.get('protocolVersion') == '1.0' and isinstance(case.get('args', {}).get('value'), dict) and (
                '@path' in case['args']['value']):
            return ['bound-arguments']
        return FUNCTIONS.get(case['name'], [])
    if suite == 'core/adapter_conformance.yaml':
        return ADAPTER[case['name']]
    if suite == 'core/validation_result.yaml':
        return VALIDATION.get(case['name'], [])
    if suite == 'core/accessibility.yaml':
        return ['automation-properties']
    return OTHER.get(key, [])
