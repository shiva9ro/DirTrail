using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using DirTrail.Models;

namespace DirTrail.Services;

internal static class FileClipboard
{
    internal const string PortableFormat = "DirTrail.PortableItems.v1";
    private const string PreferredEffect = "Preferred DropEffect";

    public static bool HasFiles()
    {
        try
        {
            var content = Clipboard.GetContent();
            return content.Contains(PortableFormat) || content.Contains(StandardDataFormats.StorageItems) || content.Contains(FileDropData.Format);
        }
        catch { return false; }
    }

    public static bool CanPaste(string destination, bool busy, bool hasFiles)
        => !busy && !string.IsNullOrEmpty(destination) &&
           (!PortableLocation.IsPortable(destination) || PortableLocation.CanWriteTo(destination)) && !NetworkShares.IsServer(destination) && hasFiles;

    public static async Task SetAsync(IReadOnlyList<FileItem> entries, bool cut, IntPtr owner)
    {
        if (System.Linq.Enumerable.Any(entries, item => item.IsPortable))
        {
            if (cut || System.Linq.Enumerable.Any(entries, item => !item.IsPortable || PortableLocation.Parts(item.FullPath).Length < 2)) return;
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetData(PortableFormat, System.Text.Json.JsonSerializer.Serialize(System.Linq.Enumerable.Select(entries, item => item.FullPath).ToArray()));
            Clipboard.SetContent(data);
            return;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var paths = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++) paths[i] = entries[i].FullPath;
        AppLog.Write("clipboard", $"native-set begin count={paths.Length} cut={cut}");
        await NativeFileClipboard.SetAsync(paths, cut, owner);
        CutSelection.Set(cut ? paths : Array.Empty<string>(), GetClipboardSequenceNumber());
        AppLog.Write("clipboard", $"native-set complete elapsed={watch.ElapsedMilliseconds}ms count={paths.Length} cut={cut}");
    }
    public static async Task<bool> IsMoveAsync(DataPackageView data)
    {
        if (data.Contains(PreferredEffect) && await data.GetDataAsync(PreferredEffect) is IRandomAccessStream stream)
        {
            ulong position = stream.Position;
            using var reader = new DataReader(stream) { ByteOrder = ByteOrder.LittleEndian };
            try
            {
                stream.Seek(0);
                if (stream.Size >= 4 && await reader.LoadAsync(4) == 4) return reader.ReadUInt32() == 2;
            }
            finally { reader.DetachStream(); stream.Seek(position); }
        }
        return data.RequestedOperation == DataPackageOperation.Move;
    }

    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
}
