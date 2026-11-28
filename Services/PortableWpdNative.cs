using System;
using System.Runtime.InteropServices;
namespace DirTrail.Services;
// ABI from Windows SDK PortableDeviceApi.h / PortableDeviceTypes.h.
// Only prefixes through the last used method are declared. Unused slots must not move.
internal static class PortableWpdNative
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct Key
    {
        internal readonly Guid Format;
        internal readonly uint Id;
        internal Key(string format, uint id) { Format = new Guid(format); Id = id; }
    }
    internal static T Create<T>(string clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true)!)!;
    internal static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    [DllImport("ole32.dll")] internal static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] internal static extern void CoUninitialize();
    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PropVariant value);
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal double Date;
    }
    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Device
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, Values client);
        void Unused_SendCommand();
        void Content(out Content content);
        void Unused_Capabilities();
        void Unused_Cancel();
        void Close();
    }
    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Content
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IntPtr filter, out ObjectIds ids);
        void Properties(out Properties properties);
        void Transfer(out Resources resources);
    }
    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Resources
    {
        void Unused_GetSupportedResources();
        void Unused_GetResourceAttributes();
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, uint mode, ref uint optimalBuffer,
            out System.Runtime.InteropServices.ComTypes.IStream stream);
    }
    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ObjectIds
    {
        [PreserveSig] int Next(uint count, out IntPtr id, out uint fetched);
    }
    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Properties
    {
        void Unused_GetSupportedProperties();
        void Unused_GetPropertyAttributes();
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, Keys keys, out Values values);
    }
    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Keys
    {
        void GetCount(out uint count);
        void Unused_GetAt();
        void Add(in Key key);
    }
    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Values
    {
        void Unused_GetCount();
        void Unused_GetAt();
        void Unused_SetValue();
        [PreserveSig] int GetValue(in Key key, ref PropVariant value);
        void SetStringValue(in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetStringValue(in Key key, out IntPtr value);
        void SetUnsignedIntegerValue(in Key key, uint value);
        void GetUnsignedIntegerValue(in Key key, out uint value);
        void Unused_SetSignedIntegerValue();
        void Unused_GetSignedIntegerValue();
        void Unused_SetUnsignedLargeIntegerValue();
        [PreserveSig] int GetUnsignedLargeIntegerValue(in Key key, out ulong value);
        void Unused_SetSignedLargeIntegerValue();
        void Unused_GetSignedLargeIntegerValue();
        void Unused_SetFloatValue();
        void Unused_GetFloatValue();
        void Unused_SetErrorValue();
        void Unused_GetErrorValue();
        void Unused_SetKeyValue();
        void Unused_GetKeyValue();
        void Unused_SetBoolValue();
        void Unused_GetBoolValue();
        void Unused_SetIUnknownValue();
        void Unused_GetIUnknownValue();
        void SetGuidValue(in Key key, in Guid value);
        [PreserveSig] int GetGuidValue(in Key key, out Guid value);
    }
}
