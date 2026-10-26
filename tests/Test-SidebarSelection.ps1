$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Services/SidebarSelection.cs') -Raw
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + '}'
$checks = @'
namespace SidebarTests {
using System;
using System.Collections.Generic;
using DirTrail.Services;
public sealed class Node {
    public string? Path;
    public bool Expanded;
    public List<Node> Children = new();
}
public static class Checks {
    static Node? Find(Node[] roots, string target, Node? preferred = null) =>
        SidebarSelection.Find(roots, target, n => n.Path, n => n.Expanded,
            n => n.Expanded ? n.Children : throw new Exception("Read a collapsed branch"), preferred);
    static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static void Run() {
        var leaf = new Node { Path = @"C:\Users\alice\Desktop" };
        var user = new Node { Path = @"C:\Users\alice", Children = new() { leaf } };
        var drive = new Node { Path = @"C:\", Children = new() { user } };
        var section = new Node { Expanded = true, Children = new() { drive } };
        var roots = new[] { section };
        Expect(Find(roots, leaf.Path!) == drive, "Collapsed drive must remain selected");
        Expect(!drive.Expanded && !user.Expanded, "Follow expanded nodes");
        drive.Expanded = true;
        Expect(Find(roots, leaf.Path!) == user, "Select deepest visible ancestor");
        user.Expanded = true;
        Expect(Find(roots, leaf.Path!) == leaf, "Select visible exact match");
        user.Expanded = false;
        Expect(Find(roots, leaf.Path!) == user, "Manual collapse was ignored");
        section.Expanded = false;
        Expect(Find(roots, leaf.Path!) == null, "Hidden nodes were selected");
        var shortcut = new Node { Path = user.Path };
        section.Expanded = true;
        Expect(Find(new[] { shortcut, section }, leaf.Path!, user) == user, "Preferred alias was lost");
        Expect(SidebarSelection.IsAncestor(@"C:\Users\Alice\", @"c:\users\alice\Desktop"), "Case/trailing separator");
        Expect(!SidebarSelection.IsAncestor(@"C:\Foo", @"C:\Foobar"), "Directory prefix boundary");
        Expect(SidebarSelection.IsAncestor(@"\\host\share\", @"\\host\share\folder"), "UNC ancestor");
        Expect(!SidebarSelection.IsAncestor(@"\\host\share", @"\\host\share2\folder"), "UNC share boundary");
        var otherPane = new Node { Path = @"D:\" };
        Expect(Find(new[] { otherPane }, leaf.Path!) == null && drive.Expanded, "Pane state leaked");
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[SidebarTests.Checks]::Run()
Write-Output 'PASS: visible ancestors, collapsed branches, exact match, alias preference, path boundaries, UNC, independent pane roots.'
