using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class NewItemService
{
    public static async Task<string> CreateUniqueAsync(string parent, bool folder, string? suggestedStem = null)
    {
        string stem = suggestedStem ?? (folder ? "新しいフォルダー" : "新しいテキスト文書");
        string extension = folder ? "" : ".txt";
        for (int number = 1; number <= 10000; number++)
        {
            string name = stem + (number == 1 ? "" : $" ({number})") + extension;
            try { return await CreateAsync(parent, name, folder); }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 80 or 183) { }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183) { }
            catch (UnauthorizedAccessException) when (!folder && Directory.Exists(Path.Combine(parent, name))) { }
        }
        throw new IOException("新規作成用の名前を確保できませんでした。");
    }

    public static Task<string> CreateAsync(string parent, string name, bool folder)
    {
        ShellCopyService.ValidateName(name);
        string path = Path.Combine(Path.GetFullPath(parent), name);
        // No timeout: a timed-out mutation could still create an item afterwards.
        return Task.Run(() =>
        {
            if (folder)
            {
                // Atomic failure on collision, including an existing directory.
                if (!CreateDirectory(path, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            else
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            return path;
        });
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
}
