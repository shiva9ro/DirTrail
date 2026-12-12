using System;
using System.Security.Cryptography;
using System.Text;

namespace DirTrail.Views;

internal static class AutomationPathId
{
    internal static string Create(string prefix, string? path) =>
        string.IsNullOrEmpty(path) ? "" : $"{prefix}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))}";
}
