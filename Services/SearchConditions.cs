namespace DirTrail.Services;

internal sealed record SearchConditions
{
    public SearchTarget Target { get; init; }
    public bool Contents { get; init; }
    public bool Recursive { get; init; } = true;
    public bool IgnoreCase { get; init; } = true;
    public bool Regex { get; init; }
    public string Extensions { get; init; } = "";
    public int MaxResults { get; init; } = 1000;
}
