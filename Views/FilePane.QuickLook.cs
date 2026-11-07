using System;
using System.Threading.Tasks;
using DirTrail.Models;
namespace DirTrail.Views;
public sealed partial class FilePane
{
    internal string OfficePreviewToolPath { get; set; } = "";
    internal FileItem[] PreviewSelection => SelectedEntries();
    internal Task OpenPreviewItemAsync(FileItem item) => OpenEntriesAsync(new[] { item });
    internal event EventHandler? PreviewRequested;
    private Task ShowQuickLookAsync() { PreviewRequested?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
}
