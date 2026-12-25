param([string[]]$NetworkImagePath = @())
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $env:USERPROFILE ('Downloads/DirTrail-ThumbnailTest-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$root = [System.Security.SecurityElement]::Escape((Resolve-Path (Join-Path $PSScriptRoot '..')).Path)
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0-windows10.0.19041.0</TargetFramework><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit></PropertyGroup>
  <ItemGroup>
    <Compile Include="$root/Services/PreviewCache.cs" Link="PreviewCache.cs" />
    <Compile Include="$root/Services/ThumbnailService.cs" Link="ThumbnailService.cs" />
    <Compile Include="$root/Models/FileItem.cs" Link="FileItem.cs" />
    <Compile Include="$root/Services/PortableDeviceService.cs" Link="PortableDeviceService.cs" />
    <Compile Include="$root/Services/OperationCenter.cs" Link="OperationCenter.cs" />
    <Compile Include="$root/Services/PortableLocation.cs" Link="PortableLocation.cs" />
    <Compile Include="$root/Services/PortableWpdNative.cs" Link="PortableWpdNative.cs" />
    <Compile Include="$root/Services/PortableWpdReader.cs" Link="PortableWpdReader.cs" />
    <Compile Include="$root/Services/PortableWpdListing.cs" Link="PortableWpdListing.cs" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath (Join-Path $testRoot 'Test.csproj') -Value $project -Encoding utf8
$program = @'
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Windows.Graphics.Imaging;
namespace DirTrail.Services {
    internal static class AppLog {
        internal static bool DetailedLogging => false;
        internal static void Write(string category, string message, Exception? error = null) {}
    }
    internal static class UiText {
        internal static string Get(string key) => key;
        internal static string ErrorMessage(string message) => message;
    }
}
class Program {
    static async Task Main(string[] args) {
        byte[] bmp = new byte[70];
        bmp[0] = 66; bmp[1] = 77;
        BitConverter.GetBytes(70).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(2).CopyTo(bmp, 18);
        BitConverter.GetBytes(2).CopyTo(bmp, 22);
        bmp[26] = 1; bmp[28] = 24;
        bmp[54] = 255; bmp[58] = 255; bmp[64] = 255;
        string path = Path.Combine(args[0], "preview.bmp");
        File.WriteAllBytes(path, bmp);
        var item = new FileItem { Name = "preview.bmp", FullPath = path, Size = bmp.Length, Modified = File.GetLastWriteTime(path) };
        var bytes = await ThumbnailService.GetAsync(item, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        if (bytes is null || bytes.Length == 0) throw new Exception("Windows thumbnail extraction failed");
        using (var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream())
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
            bool hasColor = false;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 0 && (Math.Abs(pixels[i] - pixels[i + 1]) > 20 || Math.Abs(pixels[i + 1] - pixels[i + 2]) > 20))
                    { hasColor = true; break; }
            if (!hasColor) throw new Exception("Color test image became grayscale");
            Console.WriteLine("PASS: decoded thumbnail retains RGB color differences.");
        }
        var again = await ThumbnailService.GetAsync(item, CancellationToken.None);
        if (!ReferenceEquals(bytes, again)) throw new Exception("Thumbnail was not reused");
        var large = await ThumbnailService.GetAsync(item, CancellationToken.None, 256);
        if (large is null || ReferenceEquals(bytes, large)) throw new Exception("Thumbnail size not included in cache key");
        if (!ReferenceEquals(large, await ThumbnailService.GetAsync(item, CancellationToken.None, 256)))
            throw new Exception("Large thumbnail cache miss");
        item.Attributes = FileAttributes.Offline;
        if (ThumbnailService.IsEligible(item)) throw new Exception("Offline item was allowed");
        item.Attributes = FileAttributes.ReparsePoint;
        if (ThumbnailService.IsEligible(item)) throw new Exception("Reparse item was allowed");
        item.Attributes = 0; item.FullPath = @"\\server\share\preview.bmp";
        if (ThumbnailService.IsEligible(item)) throw new Exception("UNC item was allowed by default");
        if (!ThumbnailService.IsEligible(item, allowNetwork: true)) throw new Exception("Explicit UNC permission ignored");
        if (!await ThumbnailService.IsNetworkPathAsync(item.FullPath, CancellationToken.None)) throw new Exception("UNC classification failed");
        if (await ThumbnailService.GetAsync(item, CancellationToken.None) is not null) throw new Exception("Disallowed UNC request was not rejected");
        item.Attributes = FileAttributes.Offline;
        if (ThumbnailService.IsEligible(item, allowNetwork: true)) throw new Exception("Offline UNC item allowed");
        item.Attributes = FileAttributes.ReparsePoint;
        if (ThumbnailService.IsEligible(item, allowNetwork: true)) throw new Exception("Reparse UNC item allowed");
        item.Attributes = (FileAttributes)0x400000;
        if (ThumbnailService.IsEligible(item, allowNetwork: true)) throw new Exception("Recall UNC item allowed");
        item.Attributes = 0;
        item.FullPath = path; item.Size = 200 * 1024 * 1024;
        if (ThumbnailService.IsEligible(item)) throw new Exception("Oversized item was allowed");
        Console.WriteLine($"PASS: real Windows thumbnail ({bytes.Length} bytes), shared cache reuse, offline/reparse/UNC opt-in/size restrictions.");
        foreach (var dimensions in new[] { (120, 480), (480, 120) })
        {
            int w = dimensions.Item1, h = dimensions.Item2;
            int stride = (w * 3 + 3) & ~3;
            byte[] image = new byte[54 + stride * h];
            image[0] = 66; image[1] = 77;
            BitConverter.GetBytes(image.Length).CopyTo(image, 2);
            BitConverter.GetBytes(54).CopyTo(image, 10);
            BitConverter.GetBytes(40).CopyTo(image, 14);
            BitConverter.GetBytes(w).CopyTo(image, 18);
            BitConverter.GetBytes(-h).CopyTo(image, 22);
            image[26] = 1; image[28] = 24;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                // Four distinguishable edge bands around a green center.
                int p = 54 + y * stride + x * 3;
                image[p + 1] = 255;
                if (x < w / 8) { image[p] = 255; image[p + 1] = 0; }
                if (x >= w * 7 / 8) { image[p + 2] = 255; }
                if (y < h / 8) { image[p + 2] = 255; image[p + 1] = 0; }
                if (y >= h * 7 / 8) { image[p] = image[p + 2] = 255; }
            }
            string imagePath = Path.Combine(args[0], $"edges-{w}-{h}.bmp");
            File.WriteAllBytes(imagePath, image);
            var entry = new FileItem { Name = Path.GetFileName(imagePath), FullPath = imagePath, Size = image.Length, Modified = File.GetLastWriteTime(imagePath) };
            foreach (int requested in new[] { 48, 96, 256 })
            {
                var result = await ThumbnailService.GetAsync(entry, CancellationToken.None, requested);
                if (result is null) throw new Exception("Edge thumbnail unavailable");
                using var input = new MemoryStream(result, false).AsRandomAccessStream();
                var decoded = await BitmapDecoder.CreateAsync(input);
                int dw = (int)decoded.PixelWidth, dh = (int)decoded.PixelHeight;
                if (Math.Abs((double)dw / dh - (double)w / h) > 0.06)
                    throw new Exception($"Cropped aspect ratio: {w}x{h} -> {dw}x{dh}, requested {requested}");
                var rgba = (await decoded.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight,
                    new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
                void Edge(int x, int y, int r, int g, int b) {
                    int offset = (y * dw + x) * 4;
                    if (Math.Abs(rgba[offset] - r) > 60 || Math.Abs(rgba[offset + 1] - g) > 60 || Math.Abs(rgba[offset + 2] - b) > 60)
                        throw new Exception($"Lost image edge at {x},{y} ({w}x{h})");
                }
                Edge(dw / 2, dh / 16, 255, 0, 0);
                Edge(dw / 2, dh * 15 / 16, 255, 255, 255);
                Edge(dw / 16, dh / 2, 0, 0, 255);
                Edge(dw * 15 / 16, dh / 2, 255, 255, 0);
            }
        }
        Console.WriteLine("PASS: portrait/landscape original aspect ratio and all four edge bands, 48/96/256px.");
        // Optional real UNC and mapped-drive paths supplied by the operator; no shared files are written.
        foreach (string networkPath in args.Skip(1))
        {
            var info = new FileInfo(networkPath);
            var entry = new FileItem { Name = info.Name, FullPath = info.FullName, Size = info.Length,
                Modified = info.LastWriteTime, Attributes = info.Attributes };
            if (!await ThumbnailService.IsNetworkPathAsync(entry.FullPath, CancellationToken.None))
                throw new Exception("Not a network path: " + networkPath);
            if (await ThumbnailService.GetAsync(entry, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)) is not null)
                throw new Exception("Network thumbnail generated without permission");
            var result = await ThumbnailService.GetAsync(entry, CancellationToken.None, 256, allowNetwork: true)
                .WaitAsync(TimeSpan.FromSeconds(30));
            if (result is null) throw new Exception("Network thumbnail unavailable: " + networkPath);
            using var input = new MemoryStream(result, false).AsRandomAccessStream();
            var decoded = await BitmapDecoder.CreateAsync(input);
            if (decoded.PixelWidth == 0 || decoded.PixelHeight == 0) throw new Exception("Invalid network thumbnail");
            if (!ReferenceEquals(result, await ThumbnailService.GetAsync(entry, CancellationToken.None, 256, allowNetwork: true)))
                throw new Exception("Network cache miss");
            if (await ThumbnailService.GetAsync(entry, CancellationToken.None, 256) is not null)
                throw new Exception("Network cache bypassed permission");
            Console.WriteLine("PASS: real network thumbnail, cache reuse, admission restriction: " + networkPath);
        }
    }
}
'@
Set-Content -LiteralPath (Join-Path $testRoot 'Program.cs') -Value $program -Encoding utf8
dotnet run --project (Join-Path $testRoot 'Test.csproj') --verbosity quiet -- $testRoot @NetworkImagePath
if ($LASTEXITCODE -ne 0) { throw "Thumbnail test failed: $testRoot" }
Write-Output "Harness retained at $testRoot"
