using System;

namespace DirTrail.Services;

// A successful write accepts the value captured when it started. The current
// controls may already contain the next edit.
internal sealed class SettingsDraft(Func<string> capture)
{
    internal string Saved { get; set; } = capture();
    internal string Capture() => capture();
    internal bool Dirty => !string.Equals(Capture(), Saved, StringComparison.Ordinal);
}
