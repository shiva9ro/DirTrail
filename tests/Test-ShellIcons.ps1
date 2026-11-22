$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $env:USERPROFILE ('Downloads/DirTrail-IconTest-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$root = [System.Security.SecurityElement]::Escape((Resolve-Path (Join-Path $PSScriptRoot '..')).Path)
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0-windows10.0.19041.0</TargetFramework><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit></PropertyGroup>
  <ItemGroup>
    <Compile Include="$root/Services/PreviewCache.cs" Link="PreviewCache.cs" />
    <Compile Include="$root/Services/ShellIconService.cs" Link="ShellIconService.cs" />
    <Compile Include="$root/Models/FileItem.cs" Link="FileItem.cs" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath (Join-Path $testRoot 'Test.csproj') -Value $project -Encoding utf8
$program = @'
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Windows.Graphics.Imaging;
class Program {
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static async Task CheckPixels(byte[]? data, int size, bool requireColor) {
        Check(data is not null && data.Length > 0, "No icon returned");
        using var stream = new MemoryStream(data!).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        Check(decoder.PixelWidth == size && decoder.PixelHeight == size, "Wrong dimensions");
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
        bool color = false, transparent = false, visible = false;
        for (int i = 0; i < pixels.Length; i += 4) {
            transparent |= pixels[i + 3] == 0;
            visible |= pixels[i + 3] > 128;
            if (pixels[i + 3] > 128 && (Math.Abs(pixels[i] - pixels[i + 1]) > 30 || Math.Abs(pixels[i + 1] - pixels[i + 2]) > 30)) color = true;
        }
        Check(transparent && visible, "Icon transparency/content missing");
        Check(!requireColor || color, "Color icon became grayscale");
    }
    static async Task Main(string[] args) {
        Check(ShellIconService.PixelSize(24, 1.5) == 48 && ShellIconService.PixelSize(56, 2) == 128, "DPI buckets");
        var file = new FileItem { Name = "not-present.txt", FullPath = @"Z:\not-present\not-present.txt" };
        Check(!ShellIconService.NeedsIndividualIcon(file), "Ordinary file requested individual icon");
        var watch = Stopwatch.StartNew();
        var data = await ShellIconService.GetTypeAsync(file, 32, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Console.WriteLine($"First type request: {watch.ElapsedMilliseconds} ms");
        await CheckPixels(data, 32, false);
        File.WriteAllBytes(Path.Combine(args[0], "text.png"), data!);
        var other = new FileItem { Name = "SECOND.TXT", FullPath = @"\\offline-server\share\SECOND.TXT" };
        watch.Restart();
        var requests = Enumerable.Range(0, 10000).Select(_ => ShellIconService.GetTypeAsync(other, 32, CancellationToken.None));
        var results = await Task.WhenAll(requests);
        Check(results.All(result => ReferenceEquals(data, result)), "Extension cache not shared across paths/case");
        Console.WriteLine($"10,000 warm type requests: {watch.ElapsedMilliseconds} ms (same byte array)");
        var folder = new FileItem { Name = "folder", FullPath = args[0], IsDirectory = true };
        foreach (int size in new[] { 16, 24, 32, 48, 64, 96, 128, 256 }) {
            var icon = await ShellIconService.GetTypeAsync(folder, size, CancellationToken.None);
            await CheckPixels(icon, size, true);
            File.WriteAllBytes(Path.Combine(args[0], $"folder-{size}.png"), icon!);
        }
        var folderIndividual = await ShellIconService.GetIndividualAsync(folder, 32, CancellationToken.None);
        await CheckPixels(folderIndividual, 32, true);
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var info = new FileInfo(exe);
        var application = new FileItem { Name = info.Name, FullPath = exe, Size = info.Length, Modified = info.LastWriteTime };
        Check(ShellIconService.NeedsIndividualIcon(application), "EXE not classified");
        var individual = await ShellIconService.GetIndividualAsync(application, 48, CancellationToken.None);
        await CheckPixels(individual, 48, true);
        File.WriteAllBytes(Path.Combine(args[0], "explorer.png"), individual!);
        Check(ReferenceEquals(individual, await ShellIconService.GetIndividualAsync(application, 48, CancellationToken.None)), "Individual cache miss");
        // Construct a real ICO with the Shell's PNG payload to exercise file-specific extraction.
        var icoPng = await ShellIconService.GetTypeAsync(folder, 32, CancellationToken.None);
        string icoPath = Path.Combine(args[0], "custom.ico");
        using (var writer = new BinaryWriter(File.Create(icoPath))) {
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
            writer.Write((byte)32); writer.Write((byte)32); writer.Write((ushort)0);
            writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(icoPng!.Length); writer.Write(22); writer.Write(icoPng);
        }
        var custom = new FileItem { Name = "custom.ico", FullPath = icoPath, Size = new FileInfo(icoPath).Length, Modified = File.GetLastWriteTime(icoPath) };
        await CheckPixels(await ShellIconService.GetIndividualAsync(custom, 32, CancellationToken.None), 32, true);
        custom.FullPath = @"\\server\share\custom.ico";
        Check(await ShellIconService.GetIndividualAsync(custom, 32, CancellationToken.None) is null, "UNC individual extraction allowed");
        custom.FullPath = icoPath; custom.Attributes = FileAttributes.Offline;
        Check(await ShellIconService.GetIndividualAsync(custom, 32, CancellationToken.None) is null, "Offline extraction allowed");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { await ShellIconService.GetTypeAsync(file, 32, canceled.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS: Shell type/folder/EXE/ICO, color/alpha, eight sizes, DPI, cache sharing, exclusions, cancellation.");
    }
}
'@
Set-Content -LiteralPath (Join-Path $testRoot 'Program.cs') -Value $program -Encoding utf8
dotnet run --project (Join-Path $testRoot 'Test.csproj') --verbosity quiet -- $testRoot
if ($LASTEXITCODE -ne 0) { throw "Shell icon test failed: $testRoot" }
Write-Output "Harness retained at $testRoot"
