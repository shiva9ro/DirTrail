$ErrorActionPreference = 'Stop'
$plan = (Get-Content "$PSScriptRoot/../Services/MultiRenamePlan.cs" -Raw).Replace('namespace DirTrail.Services;', '')
$shell = Get-Content "$PSScriptRoot/../Services/ShellCopyService.cs" -Raw
$begin = $shell.IndexOf('    internal static void ValidateName(')
$end = $shell.IndexOf('    private static Task<bool> RunAsync', $begin)
$validator = $shell.Substring($begin, $end - $begin)
$checks = @'
public static class MultiRenameChecks {
 public static void Run() {
  var files = new[] { new RenameSource(@"C:\data\A.txt", false), new RenameSource(@"C:\data\B.txt", false) };
  var date = new DateTime(2026,10,25);
  var p = MultiRenamePlan.Create(files, "^.+$", "[DATE]_[N][EXT]", true, true, date);
  if(p[0].Name != "2026-10-25_1.txt" || p[1].Name != "2026-10-25_2.txt") throw new Exception("Tokens");
  if(MultiRenamePlan.Create(files,"a","$x",false,false,date)[0].Name != "$x.txt") throw new Exception("Literal replacement");
  if(MultiRenamePlan.Create(files,"a","X",false,true,date)[0].Changed) throw new Exception("Case sensitivity");
  if(MultiRenamePlan.Create(files,"","X",false,false,date).Any(x=>x.Changed)) throw new Exception("Empty search");
  var dot = new[] { new RenameSource(@"C:\data\.gitignore",false) };
  if(MultiRenamePlan.Create(dot,"^.+$","[FILENAME][EXT]",true,true,date)[0].Changed) throw new Exception("Dotfile");
  foreach(var replacement in new[]{"same.txt","CON","bad/name","bad."}) {
   bool rejected=false;
   try { MultiRenamePlan.Create(files,"^.+$",replacement,true,true,date); } catch(ArgumentException) { rejected=true; }
   if(!rejected) throw new Exception("Accepted invalid/duplicate: " + replacement);
  }
  bool conflict=false;
  try { MultiRenamePlan.Create(files,"A","B",false,true,date); } catch(ArgumentException) { conflict=true; }
  if(!conflict) throw new Exception("Collision");
  var nested = new[]{new RenameSource(@"C:\data\folder",true),new RenameSource(@"C:\data\folder\a.txt",false)};
  try { MultiRenamePlan.Create(nested,"a","b",false,true,date); throw new Exception("Ancestor allowed"); } catch(ArgumentException) {}
  Console.WriteLine("PASS: tokens, literal replacement, case, empty search, dotfiles, invalid names, duplicate/collision and ancestor rejection");
 }
}
'@
Add-Type -TypeDefinition ($plan + "`ninternal static class ShellCopyService {`n" + $validator + "`n}`n" + $checks)
[MultiRenameChecks]::Run()
