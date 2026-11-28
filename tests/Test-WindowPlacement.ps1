$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../MainWindow.Placement.cs') -Raw
$start = $source.IndexOf('        int width =')
$end = $source.IndexOf('        AppWindow.MoveAndResize', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Placement calculation not found' }
$calculation = $source.Substring($start, $end - $start)
$model = Get-Content (Join-Path $PSScriptRoot '../Services/WindowPlacementSettings.cs') -Raw
$code = @'
using System;
using DirTrail.Services;
public static class PlacementChecks {
    private static void Check(WindowPlacementSettings? saved, (int X,int Y,int Width,int Height) work, double scale, bool centered) {
CALCULATION
        if(width < 1 || height < 1 || x < work.X || y < work.Y ||
           (long)x+width > (long)work.X+work.Width || (long)y+height > (long)work.Y+work.Height)
            throw new Exception("Window outside work area");
        if(centered && (x != work.X+(work.Width-width)/2 || y != work.Y+(work.Height-height)/2))
            throw new Exception("Not centered");
    }
    public static void Run() {
        Check(null,(0,0,1920,1008),1.5,true);
        Check(null,(0,0,1280,672),2,true);
        Check(new(2500,100,1800,1100,1,false,1920,0,2560,1400),(0,0,1920,1008),1.5,true);
        Check(new(-1800,100,1000,700,1,false,-1920,0,1920,1040),(-1920,0,1920,1040),1,false);
        Check(new(1800,900,1100,700,1,false,0,0,1920,1008),(0,0,1920,1008),1.5,false);
        Console.WriteLine("PASS: 150% Full HD, small display, removed monitor, negative coordinates, off-screen bounds.");
    }
}
'@
$model = $model.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "`n}"
Add-Type -TypeDefinition ("#nullable enable`n" + $code.Replace('CALCULATION', $calculation) + "`n" + $model)
[PlacementChecks]::Run()
