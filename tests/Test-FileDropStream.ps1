$ErrorActionPreference = 'Stop'
# A temporary Windows-targeted console harness is required to exercise real WinRT
# DataPackage/stream adapters; the pure payload tests cannot reproduce this failure.
$testRoot = Join-Path $env:USERPROFILE ('Downloads/DirTrail-StreamTest-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$services = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot '../Services'))
$models = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot '../Models'))
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0-windows10.0.19041.0</TargetFramework>
    <Nullable>enable</Nullable>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$services/FileDropData.cs" Link="FileDropData.cs" />
    <Compile Include="$services/FileDropPayload.cs" Link="FileDropPayload.cs" />
    <Compile Include="$services/FileClipboard.cs" Link="FileClipboard.cs" />
    <Compile Include="$models/FileItem.cs" Link="FileItem.cs" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath (Join-Path $testRoot 'StreamTest.csproj') -Value $project -Encoding utf8
$program = @'
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DirTrail.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

class Program
{
    [STAThread]
    static async Task Main()
    {
        string[] paths = { @"C:\日本語\a.txt", @"\\server\share\folder", @"C:\emoji-😀.txt" };
        using var stream = FileDropData.CreateStream(paths);
        bool reproduced = false;
        try { using var oldInput = stream.GetInputStreamAt(0); }
        catch (NotSupportedException) { reproduced = true; }
        if (!reproduced) throw new Exception("Expected old adapter failure was not reproduced.");
        stream.Seek(7);
        var package = new DataPackage();
        package.SetData(FileDropData.Format, stream);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var result = await FileDropData.ReadAsync(package.GetView());
            if (!result.SequenceEqual(paths) || stream.Position != 7 || !stream.CanRead)
                throw new Exception("In-process round trip, position, or lifetime failed.");
        }
        using var native = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(native))
        {
            writer.WriteBytes(FileDropPayload.Create(paths));
            await writer.StoreAsync();
            writer.DetachStream();
        }
        native.Seek(9);
        package = new DataPackage();
        package.SetData(FileDropData.Format, native);
        var nativeResult = await FileDropData.ReadAsync(package.GetView());
        if (!nativeResult.SequenceEqual(paths) || native.Position != 9)
            throw new Exception($"Native stream path failed: position={native.Position}, paths={string.Join(",", nativeResult)}");
        using var malformed = new MemoryStream(new byte[24]).AsRandomAccessStream();
        malformed.Seek(3);
        bool rejected = false;
        try { await FileDropData.ReadStreamAsync(malformed); }
        catch (InvalidDataException) { rejected = true; }
        if (!rejected || malformed.Position != 3 || !malformed.CanRead)
            throw new Exception("Failure path did not preserve source stream.");
        foreach (uint effect in new uint[] { 1, 2, 4, 3 })
        {
            using var preferred = new MemoryStream(BitConverter.GetBytes(effect)).AsRandomAccessStream();
            preferred.Seek(1);
            var clipboard = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            clipboard.SetData("Preferred DropEffect", preferred);
            // SetData itself consumes this recognized Shell format. Establish the
            // borrowed stream's position after registration, before testing the reader.
            preferred.Seek(1);
            bool isMove = await FileClipboard.IsMoveAsync(clipboard.GetView());
            if (isMove != (effect == 2) || preferred.Position != 1 || !preferred.CanRead)
                throw new Exception($"Preferred DropEffect failed: effect={effect}, move={isMove}, position={preferred.Position}, canRead={preferred.CanRead}, formats={string.Join(",", clipboard.GetView().AvailableFormats)}, requested={clipboard.GetView().RequestedOperation}");
        }
        var cut = new DataPackage { RequestedOperation = DataPackageOperation.Move };
        if (!await FileClipboard.IsMoveAsync(cut.GetView())) throw new Exception("RequestedOperation move fallback failed.");
        var copy = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        if (await FileClipboard.IsMoveAsync(copy.GetView())) throw new Exception("Copy treated as move.");
        Console.WriteLine("PASS: clipboard copy/move effect, conservative handling of ambiguous effects, borrowed stream lifetime. System clipboard was not changed.");
        Console.WriteLine("PASS: old failure reproduced; in-process DataPackage repeated reads, native stream, Unicode/UNC/multiple paths, position and lifetime on success/error.");
    }
}
'@
Set-Content -LiteralPath (Join-Path $testRoot 'Program.cs') -Value $program -Encoding utf8
dotnet run --project (Join-Path $testRoot 'StreamTest.csproj') --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw "Stream regression test failed: $testRoot" }
Write-Output "Harness retained at $testRoot"
