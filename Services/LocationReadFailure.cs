using System;
using System.ComponentModel;
using System.IO;

namespace DirTrail.Services;

internal static class LocationReadFailure
{
    // Only a restored location or a refresh of the current location can be
    // temporarily unavailable. Explicit navigation failures remain operations.
    public static bool IsUnavailable(Exception error, bool restoring, bool refreshingCurrent)
    {
        if (!restoring && !refreshingCurrent) return false;
        if (restoring && error is UnauthorizedAccessException or FileNotFoundException)
            return true;
        if (error is DirectoryNotFoundException or DriveNotFoundException or TimeoutException) return true;
        int code = error is Win32Exception native ? native.NativeErrorCode :
            (error.HResult & unchecked((int)0xffff0000)) == unchecked((int)0x80070000) ? error.HResult & 0xffff : -1;
        return (restoring && code == 5) || code is 3 or 15 or 21 or 53 or 64 or 67 or 121 or 1167 or 1201 or 1231 or 1232 or 2250;
    }
}
