using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DirTrail.Services;

internal static partial class UiText
{
    private static readonly Lazy<(string Key, string Original, Regex? Pattern)[]> ErrorTranslations = new(() =>
    {
        var result = new List<(string, string, Regex?)>();
        var japanese = Resources.GetResourceSet(CultureInfo.GetCultureInfo("ja"), true, false)!;
        foreach (DictionaryEntry entry in japanese)
        {
            if (entry.Key is not string key || !key.StartsWith("Error", StringComparison.Ordinal) || entry.Value is not string original) continue;
            Regex? pattern = null;
            if (Regex.IsMatch(original, @"\{\d+\}"))
            {
                string expression = "";
                int offset = 0;
                foreach (Match placeholder in Regex.Matches(original, @"\{(\d+)\}"))
                {
                    expression += Regex.Escape(original.Substring(offset, placeholder.Index - offset));
                    expression += "(?<v" + placeholder.Groups[1].Value + ">.*?)";
                    offset = placeholder.Index + placeholder.Length;
                }
                expression += Regex.Escape(original.Substring(offset));
                pattern = new Regex("\\A" + expression + "\\z", RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            }
            result.Add((key, original, pattern));
        }
        result.Sort((a, b) => b.Item2.Length.CompareTo(a.Item2.Length));
        return result.ToArray();
    });

    internal static string ErrorMessage(string message)
    {
        if (Language.Name.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(message)) return message;
        foreach (var entry in ErrorTranslations.Value)
        {
            if (entry.Pattern is null)
            {
                // FileNotFoundException can append a file name on a new line.
                if (message == entry.Original) return Get(entry.Key);
                if (message.StartsWith(entry.Original + "\r\n", StringComparison.Ordinal) || message.StartsWith(entry.Original + "\n", StringComparison.Ordinal))
                    return Get(entry.Key) + message.Substring(entry.Original.Length);
            }
            else
            {
                try
                {
                    var match = entry.Pattern.Match(message);
                    if (!match.Success) continue;
                    string translated = Get(entry.Key);
                    return Regex.Replace(translated, @"\{(\d+)\}", m => match.Groups["v" + m.Groups[1].Value].Value);
                }
                catch (RegexMatchTimeoutException) { return message; }
            }
        }
        return message; // Windows and third-party errors retain their supplied language.
    }
}
