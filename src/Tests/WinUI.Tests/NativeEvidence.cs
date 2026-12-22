// The full runner owns one optional JSONL file. Selectors and diagnostics never write to it.
// Example: NativeEvidence.Emit(new Receipt.Passed(suite, name)).
internal static class NativeEvidence
{
    private static StreamWriter? _writer;

    internal static IDisposable? Open()
    {
        if (Environment.GetEnvironmentVariable("A2UI_RECEIPTS") is not { Length: > 0 } path) return null;
        return _writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
    }

    internal static void Emit(Receipt receipt) => _writer?.WriteLine(receipt.Json());
}
