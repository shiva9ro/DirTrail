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
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr pidl, uint attributes, out uint result);
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern uint ILGetSize(IntPtr pidl);
    [STAThread]
    static async Task Main()
    {
        byte[] cida = new byte[18];
        BitConverter.GetBytes(1).CopyTo(cida, 0);
        BitConverter.GetBytes(12).CopyTo(cida, 4);
        BitConverter.GetBytes(14).CopyTo(cida, 8);
        BitConverter.GetBytes((ushort)2).CopyTo(cida, 14);
        if (!FileDropData.ValidateShellOffsets(cida).SequenceEqual(new[] { 12, 14 }))
            throw new Exception("Valid CIDA rejected.");
        foreach (var broken in new[] { new byte[3], new byte[] {255,255,255,255,0,0,0,0}, (byte[])cida.Clone(), (byte[])cida.Clone() }.Select((value, index) => {
            if (index == 2) BitConverter.GetBytes(4).CopyTo(value, 8);
            if (index == 3) BitConverter.GetBytes((ushort)5).CopyTo(value, 14);
            return value;
        }))
        {
            try { FileDropData.ValidateShellOffsets(broken); throw new Exception("Malformed CIDA accepted."); }
            catch (InvalidDataException) { }
        }
        string existing = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(SHParseDisplayName(existing, IntPtr.Zero, out var pidl, 0, out _));
        try
        {
            byte[] shell = new byte[14 + checked((int)ILGetSize(pidl))];
            BitConverter.GetBytes(1).CopyTo(shell, 0);
            BitConverter.GetBytes(12).CopyTo(shell, 4);
            BitConverter.GetBytes(14).CopyTo(shell, 8);
            System.Runtime.InteropServices.Marshal.Copy(pidl, shell, 14, shell.Length - 14);
            using var shellStream = new MemoryStream(shell).AsRandomAccessStream();
            var shellPackage = new DataPackage();
            shellPackage.SetData("Shell IDList Array", shellStream);
            var resolved = await FileDropData.ReadAsync(shellPackage.GetView());
            if (resolved.Count != 1 || !string.Equals(resolved[0], existing, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Shell IDList filesystem path round trip failed.");
        }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl); }
        Console.WriteLine("PASS: malformed CIDA rejected; real Shell IDList resolves to the original filesystem folder.");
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
        Console.WriteLine("PASS: old failure reproduced; in-process DataPackage repeated reads, native stream, Unicode/UNC/multiple paths, position and lifetime on success/error.");
    }
}
namespace DirTrail.Services { internal static class AppLog { public static void Write(string category, string message, Exception? exception = null) => Console.WriteLine(message); } }
'@
Set-Content -LiteralPath (Join-Path $testRoot 'Program.cs') -Value $program -Encoding utf8
dotnet run --project (Join-Path $testRoot 'StreamTest.csproj') --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw "Stream regression test failed: $testRoot" }
Write-Output "Harness retained at $testRoot"
