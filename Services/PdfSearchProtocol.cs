namespace DirTrail.Services;

// Newline-delimited JSON. Responses can arrive in a different order than requests.
internal static class PdfSearchProtocol
{
    internal sealed record DocumentQuery(string Query, bool IgnoreCase, bool UseRegex);
    internal sealed record DocumentPath(long Id, string Path);
    internal sealed record Request(long Id, string Path, string Query, bool IgnoreCase, bool UseRegex);
    internal sealed record Response(long Id, bool Matched, string? Error, double ExtractMs, double MatchMs);
}
