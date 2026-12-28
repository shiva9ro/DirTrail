$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/LocationReadFailure.cs') -Raw
$checks = @'
public static class LocationReadFailureChecks
{
    public static void Run()
    {
        Exception[] unavailable = {
            new DirectoryNotFoundException(), new DriveNotFoundException(), new TimeoutException(),
            new IOException("Device not ready", unchecked((int)0x80070015)),
            new IOException("Network name deleted", unchecked((int)0x80070040)),
            new Win32Exception(53), new Win32Exception(1167), new Win32Exception(1201)
        };
        foreach (var error in unavailable)
        {
            if (!LocationReadFailure.IsUnavailable(error, true, false) ||
                !LocationReadFailure.IsUnavailable(error, false, true) ||
                LocationReadFailure.IsUnavailable(error, false, false))
                throw new Exception("Location context misclassified: " + error);
        }
        var denied = new UnauthorizedAccessException();
        if (!LocationReadFailure.IsUnavailable(denied, true, false) ||
            LocationReadFailure.IsUnavailable(denied, false, true) ||
            LocationReadFailure.IsUnavailable(denied, false, false))
            throw new Exception("Access denied must only be local during restoration");
        foreach (var error in new Exception[] { new InvalidOperationException(), new ArgumentException(),
            new IOException("Corrupt filesystem", unchecked((int)0x80070570)) })
            if (LocationReadFailure.IsUnavailable(error, true, false) ||
                LocationReadFailure.IsUnavailable(error, false, true))
                throw new Exception("Unexpected failure hidden: " + error);
    }
}
'@
Add-Type -TypeDefinition ($source + "`n" + $checks)
[DirTrail.Services.LocationReadFailureChecks]::Run()
'PASS: restore and current-location availability; explicit navigation and unexpected failures remain errors'
