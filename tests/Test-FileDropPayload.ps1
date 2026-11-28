$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Services/FileDropPayload.cs') -Raw
$checks = @'
public static class FileDropPayloadChecks
{
    public static void Run()
    {
        string[] paths = { @"C:\日本語\a.txt", @"\\server\share\folder", @"C:\emoji-😀.txt" };
        byte[] bytes = FileDropPayload.Create(paths);
        if (BitConverter.ToUInt32(bytes, 0) != 20 || BitConverter.ToInt32(bytes, 16) != 1)
            throw new Exception("Incorrect native DROPFILES header.");
        if (!FileDropPayload.Parse(bytes).SequenceEqual(paths))
            throw new Exception("Unicode/UNC multi-file round trip failed.");
        Reject(Array.Empty<byte>());
        var invalidOffset = (byte[])bytes.Clone();
        invalidOffset[0] = 255;
        Reject(invalidOffset);
        var ansi = (byte[])bytes.Clone();
        ansi[16] = 0;
        Reject(ansi);
        Reject(bytes[..^1]);
        Reject(bytes[..^2]);
        var badUnicode = (byte[])bytes.Clone();
        badUnicode[20] = 0; badUnicode[21] = 0xD8;
        Reject(badUnicode);
        try { FileDropPayload.Create(new[] { "bad\0path" }); }
        catch (ArgumentException) { return; }
        throw new Exception("Embedded NUL was accepted.");
    }
    private static void Reject(byte[] bytes)
    {
        try { FileDropPayload.Parse(bytes); }
        catch (InvalidDataException) { return; }
        catch (DecoderFallbackException) { return; }
        throw new Exception("Malformed payload was accepted.");
    }
}
'@
Add-Type -TypeDefinition ($source + [Environment]::NewLine + $checks)
[DirTrail.Services.FileDropPayloadChecks]::Run()
Write-Output 'PASS: native header, Unicode/UNC/multiple paths, malformed header/offset/ANSI/length/terminator/Unicode, embedded NUL.'
