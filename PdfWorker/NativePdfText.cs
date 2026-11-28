using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class NativePdfText
{
    private const string Library = "pdf_oxide";

    internal static string Extract(string path)
    {
        // PdfOxide 0.3.78's file-open binding does not release the native document.
        // Use the same bundled engine and own both allocations here.
        using var document = OpenDocument(path, out int error);
        if (document.IsInvalid || error != 0)
            throw new IOException($"Could not open PDF (PdfOxide error {error}).");

        IntPtr text = ExtractAllText(document, out error);
        try
        {
            if (text == IntPtr.Zero || error != 0)
                throw new IOException($"Could not extract PDF text (PdfOxide error {error}).");

            return Marshal.PtrToStringUTF8(text)!;
        }
        finally
        {
            if (text != IntPtr.Zero)
                FreeString(text);
        }
    }

    [DllImport(Library, EntryPoint = "pdf_document_open", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern DocumentHandle OpenDocument([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out int error);

    [DllImport(Library, EntryPoint = "pdf_document_extract_all_text", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ExtractAllText(DocumentHandle document, out int error);

    [DllImport(Library, EntryPoint = "free_string", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FreeString(IntPtr text);

    [DllImport(Library, EntryPoint = "pdf_document_free", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FreeDocument(IntPtr document);

    private sealed class DocumentHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle()
        {
            FreeDocument(handle);
            return true;
        }
    }
}
