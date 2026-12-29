// Renderer-owned faults only. Example: error["code"] = FaultCode.ValidationFailed.Wire().
// Peer-supplied errors are opaque data and must not be parsed as renderer decisions.
namespace A2UI.WinUI.Protocol;

internal enum FaultCode
{
    CatalogNotFound,
    CatalogError,
    ValidationFailed,
    ExpressionError,
    IntegrityError,
    MissingImplementation,
    FallbackFailed,
    UnknownComponentType,
    UnknownType,
    Cyclic,
    RecursionLimitExceeded,
    MaxNodesExceeded,
    CyclicReference,
    UnallowedParent,
    UnallowedChild,
    InvalidFunctionCall,
    DataError,
    ExecutionError,
    InvalidAction,
    ValidationError,
    UrlBlocked,
}

internal static class FaultNames
{
    // Wire values also identify diagnostics in Tests/Conformance/{policy,receipts}.py.
    // Local fallback and action notifications retain their historical casing.
    internal static string Wire(this FaultCode code) => code switch
    {
        FaultCode.CatalogNotFound => "CATALOG_NOT_FOUND",
        FaultCode.CatalogError => "CATALOG_ERROR",
        FaultCode.ValidationFailed => "VALIDATION_FAILED",
        FaultCode.ExpressionError => "EXPRESSION_ERROR",
        FaultCode.IntegrityError => "INTEGRITY_ERROR",
        FaultCode.MissingImplementation => "MissingImplementation",
        FaultCode.FallbackFailed => "FALLBACK_FAILED",
        FaultCode.UnknownComponentType => "UNKNOWN_COMPONENT_TYPE",
        FaultCode.UnknownType => "UnknownType",
        FaultCode.Cyclic => "Cyclic",
        FaultCode.RecursionLimitExceeded => "RECURSION_LIMIT_EXCEEDED",
        FaultCode.MaxNodesExceeded => "MAX_NODES_EXCEEDED",
        FaultCode.CyclicReference => "CYCLIC_REFERENCE",
        FaultCode.UnallowedParent => "UNALLOWED_PARENT",
        FaultCode.UnallowedChild => "UNALLOWED_CHILD",
        FaultCode.InvalidFunctionCall => "INVALID_FUNCTION_CALL",
        FaultCode.DataError => "DATA_ERROR",
        FaultCode.ExecutionError => "EXECUTION_ERROR",
        FaultCode.InvalidAction => "INVALID_ACTION",
        FaultCode.ValidationError => "ValidationError",
        FaultCode.UrlBlocked => "URL_BLOCKED",
        _ => throw new ArgumentOutOfRangeException(nameof(code)),
    };
}
