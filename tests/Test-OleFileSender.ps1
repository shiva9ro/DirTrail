$ErrorActionPreference = 'Stop'
$sources = 'Services/FileDropPayload.cs','Services/OleDragInputBridge.cs','Services/OleFileSender.cs' | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    'namespace DirTrail.Services {' + $text.Replace('namespace DirTrail.Services;', '') + "`n}"
}
$checks = @'
namespace DirTrail.Services {
internal static class OleFileReceiver { internal static void Log(string value) {} }
public static class SenderChecks {
    public static void Run() {
        var hidden = CreateWindowEx(0,"STATIC",null,0,0,0,0,0,new System.IntPtr(-3),System.IntPtr.Zero,System.IntPtr.Zero,System.IntPtr.Zero);
        if (hidden == System.IntPtr.Zero) throw new System.Exception("Could not create message-only test window");
        try {
            if (OleDragInputBridge.FindThreadWindow(GetCurrentThreadId(),(uint)System.Environment.ProcessId,"STATIC") != hidden)
                throw new System.Exception("Message-only window discovery failed");
            if (OleDragInputBridge.FindThreadWindow(GetCurrentThreadId(),0,"STATIC") != System.IntPtr.Zero)
                throw new System.Exception("Foreign process window accepted");
        } finally { DestroyWindow(hidden); }
        System.Console.WriteLine("PASS: native message-only HWND discovery and process isolation.");
        var flags = System.Reflection.BindingFlags.NonPublic;
        var sourceType = typeof(OleFileSender).GetNestedType("Source", flags)!;
        var source = (INativeDropSource)System.Activator.CreateInstance(sourceType, true)!;
        if (!OleDragInputBridge.IsOleCapture(10,20,"CLIPBRDWNDCLASS",10,20) ||
            OleDragInputBridge.IsOleCapture(11,20,"CLIPBRDWNDCLASS",10,20) ||
            OleDragInputBridge.IsOleCapture(10,21,"CLIPBRDWNDCLASS",10,20) ||
            OleDragInputBridge.IsOleCapture(10,20,"InputSiteWindowClass",10,20))
            throw new System.Exception("Input bridge capture isolation failed");
        uint held = OleDragInputBridge.MouseKeys(true,false,false,false,true);
        uint released = OleDragInputBridge.MouseKeys(false,false,false,false,true);
        if (held != 9 || released != 8 || source.QueryContinueDrag(false,held) != 0 ||
            source.QueryContinueDrag(false,released) != 0x40100 || source.QueryContinueDrag(true,held) != 0x40101)
            throw new System.Exception("Input bridge release/modifier/cancel failed");
        long packed = OleDragInputBridge.PackPoint(-120, -240).ToInt64();
        if ((short)(packed & 0xffff) != -120 || (short)((packed >> 16) & 0xffff) != -240)
            throw new System.Exception("Input bridge signed coordinates failed");
        System.Console.WriteLine("PASS: OLE capture isolation; polled release/modifiers/cancel; signed coordinates.");
        if(source.QueryContinueDrag(false,1)!=0 || source.QueryContinueDrag(false,0)!=0x40100 ||
           source.QueryContinueDrag(true,1)!=0x40101 || source.GiveFeedback(1)!=0x40102)
            throw new System.Exception("Source continuation/cancel/drop/feedback failed");
        var dataType = typeof(OleFileSender).GetNestedType("FileData", flags)!;
        var paths = new[]{@"C:\テスト\a.txt", @"\\server\share\b.csv"};
        var data = (System.Runtime.InteropServices.ComTypes.IDataObject)System.Activator.CreateInstance(dataType,
            flags | System.Reflection.BindingFlags.Instance, null, new object[]{paths}, null)!;
        var format = new System.Runtime.InteropServices.ComTypes.FORMATETC { cfFormat=15,lindex=-1,
            dwAspect=System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            tymed=System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL };
        data.GetData(ref format,out var medium);
        try {
            for(uint i=0;i<paths.Length;i++) {
                var text=new System.Text.StringBuilder(1024);
                DragQueryFile(medium.unionmember,i,text,1024);
                if(text.ToString()!=paths[i]) throw new System.Exception("Native CF_HDROP path mismatch");
            }
        } finally { ReleaseStgMedium(ref medium); }
        format.cfFormat=1;
        if(data.QueryGetData(ref format)>=0) throw new System.Exception("Unsupported format accepted");
        var resultProperty = dataType.GetProperty("PerformedEffect", flags | System.Reflection.BindingFlags.Instance)!;
        SetEffect(data,"Performed DropEffect",2,false);
        if ((uint?)resultProperty.GetValue(data) != 2) throw new System.Exception("Performed move lost");
        SetEffect(data,"Logical Performed DropEffect",0,true);
        if ((uint?)resultProperty.GetValue(data) != 0) throw new System.Exception("Logical result must override physical result, including zero");
        SetEffect(data,"Logical Performed DropEffect",2,true);
        if ((uint?)resultProperty.GetValue(data) != 2) throw new System.Exception("Logical move lost");
        System.Console.WriteLine("PASS: native Shell result handoff; ownership true/false; logical effect precedence.");
        System.Console.WriteLine("PASS: OLE source cancel/release/feedback; native Unicode/UNC CF_HDROP; unsupported format rejection.");
    }
    static void SetEffect(System.Runtime.InteropServices.ComTypes.IDataObject data,string name,uint effect,bool transfer) {
        var memory=GlobalAlloc(0x42,new System.UIntPtr(4));
        if(memory==System.IntPtr.Zero) throw new System.OutOfMemoryException();
        var ptr=GlobalLock(memory);
        System.Runtime.InteropServices.Marshal.WriteInt32(ptr,unchecked((int)effect));
        GlobalUnlock(memory);
        var medium=new System.Runtime.InteropServices.ComTypes.STGMEDIUM { tymed=System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL, unionmember=memory };
        var format=new System.Runtime.InteropServices.ComTypes.FORMATETC {cfFormat=unchecked((short)RegisterClipboardFormat(name)),tymed=medium.tymed,lindex=-1,dwAspect=System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT};
        try { data.SetData(ref format,ref medium,transfer); }
        finally { if(!transfer) ReleaseStgMedium(ref medium); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="CreateWindowExW",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern System.IntPtr CreateWindowEx(uint ex,string cls,string? title,uint style,int x,int y,int w,int h,System.IntPtr parent,System.IntPtr menu,System.IntPtr instance,System.IntPtr param);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyWindow(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern System.IntPtr GlobalAlloc(uint flags,System.UIntPtr bytes);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern System.IntPtr GlobalLock(System.IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GlobalUnlock(System.IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="RegisterClipboardFormatW",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint RegisterClipboardFormat(string name);
    [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,EntryPoint="DragQueryFileW")]
    static extern uint DragQueryFile(System.IntPtr drop,uint index,System.Text.StringBuilder name,uint length);
    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($sources -join "`n") + $checks)
[DirTrail.Services.SenderChecks]::Run()
