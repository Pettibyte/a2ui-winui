// Shared by the two test executables only. Fixtures are the pinned test-data
// documents each project copies into its build output under Fixtures/. Read them
// through Fixtures.Text so that any raw text which reaches a test identity
// (JsonElement.GetRawText) carries LF line endings and stays stable across
// checkouts, independent of core.autocrlf. The files are pinned to LF at the
// source as well, by src/Tests/.gitattributes.
using System.IO;
using System.Linq;

internal static class Fixtures
{
    // Resolves the path under the running test assembly's output directory —
    // where each csproj copies Fixtures/ — and reads it with CRLF normalised to LF.
    internal static string Text(params string[] segments) =>
        File.ReadAllText(Path.Combine(
            new[] { System.AppContext.BaseDirectory }.Concat(segments).ToArray())).Replace("\r\n", "\n");
}