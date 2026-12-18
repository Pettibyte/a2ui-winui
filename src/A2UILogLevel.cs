namespace A2UI.WinUI;

/// <summary>
/// Severity of a sanitized renderer diagnostic. Hosts can filter by level
/// without inspecting the message, for example (level, message) => Log(level, message).
/// </summary>
public enum A2UILogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}
