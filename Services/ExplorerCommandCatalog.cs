using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace DirTrail.Services;

internal sealed record ExplorerCommandRegistration(Guid ClassId, string ItemType);
internal static class ExplorerCommandCatalog
{
    internal static ExplorerCommandRegistration[] ParseManifest(string xml) => XDocument.Parse(xml).Descendants()
        .Where(e => e.Name.LocalName == "FileExplorerContextMenus")
        .SelectMany(e => e.Elements().Where(t => t.Name.LocalName == "ItemType"))
        .SelectMany(t => t.Elements().Where(v => v.Name.LocalName == "Verb")
            .Select(v => new { Type = (string?)t.Attribute("Type"), Id = (string?)v.Attribute("Clsid") }))
        .Where(v => v.Type is not null && Guid.TryParse(v.Id, out _))
        .Select(v => new ExplorerCommandRegistration(Guid.Parse(v.Id!), v.Type!)).Distinct().ToArray();

    internal static bool Matches(string type, string path, bool directory) => type.Equals("*", StringComparison.OrdinalIgnoreCase)
        ? !directory : type.Equals("Directory", StringComparison.OrdinalIgnoreCase) || type.Equals("Folder", StringComparison.OrdinalIgnoreCase)
        ? directory : !directory && type.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);
}
