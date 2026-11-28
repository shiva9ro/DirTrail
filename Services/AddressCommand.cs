using System;
using System.Collections.Generic;
using System.Text;

namespace DirTrail.Services;

internal sealed record AddressCommand(bool Interactive, string[] Words)
{
    public static AddressCommand? Parse(string input)
    {
        input = input.Trim();
        int end = 0;
        while (end < input.Length && !char.IsWhiteSpace(input[end])) end++;
        string verb = input[..end];
        if (!verb.Equals("z", StringComparison.OrdinalIgnoreCase) && !verb.Equals("zi", StringComparison.OrdinalIgnoreCase)) return null;
        var words = new List<string>();
        var word = new StringBuilder();
        char quote = '\0';
        foreach (char c in input[end..])
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; else word.Append(c); }
            else if (c is '\'' or '"') quote = c;
            else if (char.IsWhiteSpace(c)) { if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); } }
            else word.Append(c);
        }
        if (quote != '\0') throw new ArgumentException("引用符を閉じてください。");
        if (word.Length > 0) words.Add(word.ToString());
        return new(verb.Equals("zi", StringComparison.OrdinalIgnoreCase), words.ToArray());
    }
}
