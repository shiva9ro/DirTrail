#Requires -Version 7.0
param(
    [string]$ExePath
)

$ErrorActionPreference = 'Stop'
$reg = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$enableLUA = Get-ItemPropertyValue -Path $reg -Name EnableLUA
Write-Host "EnableLUA=$enableLUA"
if ($enableLUA -ne 0) { throw 'この試験は EnableLUA=0 の環境を想定しています。' }

if (-not $ExePath) {
    $candidates = @(Get-ChildItem -LiteralPath (Get-Location).Path -Filter DirTrail.exe -File -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '[\\/]bin[\\/]' -and $_.FullName -match 'win-arm64' } |
        Sort-Object LastWriteTime -Descending)
    if ($candidates.Count -eq 0) { throw 'DirTrail.exe が見つかりません。プロジェクト直下で実行するか、-ExePath にフルパスを指定してください。' }
    $ExePath = $candidates[0].FullName
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
Write-Host "Target=$ExePath"

if (-not ('RestrictedLauncherV2' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class RestrictedLauncherV2
{
    const int TOKEN_ASSIGN_PRIMARY = 0x0001;
    const int TOKEN_DUPLICATE = 0x0002;
    const int TOKEN_QUERY = 0x0008;
    const int TOKEN_ADJUST_DEFAULT = 0x0080;
    const int LUA_TOKEN = 0x0004;
    const int TokenIntegrityLevel = 25;
    const int SE_GROUP_INTEGRITY = 0x20;
    const int CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    [StructLayout(LayoutKind.Sequential)]
    struct SID_AND_ATTRIBUTES { public IntPtr Sid; public int Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    struct TOKEN_MANDATORY_LABEL { public SID_AND_ATTRIBUTES Label; }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr process, int desiredAccess, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool CreateRestrictedToken(IntPtr existing, int flags, int disableSidCount, IntPtr sidsToDisable, int deletePrivilegeCount, IntPtr privilegesToDelete, int restrictSidCount, IntPtr sidsToRestrict, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool SetTokenInformation(IntPtr token, int infoClass, IntPtr info, int infoLength);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int infoLength, out int returnLength);
    [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool ConvertStringSidToSid(string sidString, out IntPtr sid);
    [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, int subAuthority);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
    [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateProcessAsUserW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateProcessAsUser(IntPtr token, string applicationName,
        StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, int creationFlags,
        IntPtr environment, string currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    static void Check(bool success, string action)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error(), action);
    }

    static int GetIntegrityRid(IntPtr token)
    {
        GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int length);
        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            Check(GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _), "GetTokenInformation");
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static int Start(string exe)
    {
        IntPtr original=IntPtr.Zero, restricted=IntPtr.Zero, mediumSid=IntPtr.Zero, labelPtr=IntPtr.Zero;
        try
        {
            int access = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT;
            Check(OpenProcessToken(GetCurrentProcess(), access, out original), "OpenProcessToken");
            Console.WriteLine("Original integrity RID: " + GetIntegrityRid(original));
            Check(CreateRestrictedToken(original, LUA_TOKEN, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out restricted), "CreateRestrictedToken(LUA_TOKEN)");
            Check(ConvertStringSidToSid("S-1-16-8192", out mediumSid), "ConvertStringSidToSid(Medium)");
            var label = new TOKEN_MANDATORY_LABEL { Label = new SID_AND_ATTRIBUTES { Sid = mediumSid, Attributes = SE_GROUP_INTEGRITY } };
            int labelSize = Marshal.SizeOf<TOKEN_MANDATORY_LABEL>();
            labelPtr = Marshal.AllocHGlobal(labelSize);
            Marshal.StructureToPtr(label, labelPtr, false);
            Check(SetTokenInformation(restricted, TokenIntegrityLevel, labelPtr, labelSize + GetLengthSid(mediumSid)), "SetTokenInformation(Medium)");
            Console.WriteLine("Restricted integrity RID: " + GetIntegrityRid(restricted));
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            string dir = System.IO.Path.GetDirectoryName(exe);
            // CreateProcessAsUser can launch using a restricted primary token derived from our own token.
            // Keep the command line writable as required by CreateProcessAsUserW.
            var commandLine = new StringBuilder("\"" + exe + "\"");
            bool launched = CreateProcessAsUser(restricted, exe, commandLine,
                IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, dir, ref si, out var pi);
            int error = Marshal.GetLastWin32Error();
            if (!launched) throw new Win32Exception(error, "CreateProcessAsUserW failed (Win32=" + error + ")");
            try
            {
                Console.WriteLine("Launched PID: " + pi.dwProcessId);
                IntPtr childToken;
                Check(OpenProcessToken(pi.hProcess, TOKEN_QUERY, out childToken), "OpenProcessToken(child)");
                try { Console.WriteLine("Child integrity RID: " + GetIntegrityRid(childToken)); }
                finally { CloseHandle(childToken); }
                return pi.dwProcessId;
            }
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
        }
        finally
        {
            if (labelPtr != IntPtr.Zero) Marshal.FreeHGlobal(labelPtr);
            if (mediumSid != IntPtr.Zero) LocalFree(mediumSid);
            if (restricted != IntPtr.Zero) CloseHandle(restricted);
            if (original != IntPtr.Zero) CloseHandle(original);
        }
    }
}
'@
}

$pidCreated = [RestrictedLauncherV2]::Start($ExePath)
Write-Host "PID=$pidCreated; Medium IL RID=8192 / High IL RID=12288"
Write-Host 'ExplorerからDirTrailへドラッグし、禁止マークの有無を確認してください。'
