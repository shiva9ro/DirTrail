$ErrorActionPreference = 'Stop'
# Does not connect to a device or copy any files.
Add-Type -TypeDefinition 'public class PortableCheckBootstrap {}'
$refs = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
Get-ChildItem "$PSHOME/ref/*.dll" | ForEach-Object { $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($_.FullName)) }
$sdk = Join-Path $env:USERPROFILE '.nuget/packages/microsoft.windows.sdk.net.ref/10.0.19041.57/lib/net8.0'
foreach ($name in @('Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll')) {
    $path = Join-Path $sdk $name
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path))
    [void][Reflection.Assembly]::LoadFrom($path)
}
$trees = [Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
foreach ($name in @('PortableDeviceService.cs','ThumbnailService.cs','PreviewCache.cs','OperationCenter.cs','PortableLocation.cs','PortableWpdNative.cs','PortableWpdReader.cs','PortableWpdListing.cs','../Models/FileItem.cs')) {
    $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText((Join-Path $PSScriptRoot "../Services/$name"))))
}
$check = @"
using System;
using System.Threading;
using System.Threading.Tasks;
namespace DirTrail.Services;
internal static class AppLog { internal static bool DetailedLogging => false; internal static void Write(string category, string message, Exception? error = null) {} }
internal static class UiText {
 internal static string Get(string key) => key;
 internal static string ErrorMessage(string message) => message;
}
public static class PortableChecks {
 private sealed class Capture(System.Collections.Generic.List<PortableReadProgress> snapshots) : IProgress<PortableReadProgress> {
  public void Report(PortableReadProgress value) => snapshots.Add(value);
 }
 public static async Task Run() {
  string device = PortableLocation.Device(@"USB\VID_1234#unit/特殊%");
  string child = PortableLocation.Child(device, "画像 #1%");
  if (PortableLocation.Parts(device)[0] != @"USB\VID_1234#unit/特殊%") throw new Exception("Device ID roundtrip");
  if (PortableLocation.Parts(child)[1] != "画像 #1%" || PortableLocation.Parent(child) != device || PortableLocation.Parent(device) != PortableLocation.Root || PortableLocation.Parent(PortableLocation.Root) != null) throw new Exception("Navigation path roundtrip");
  try { PortableLocation.Parts(device + "/%2e%2e"); throw new Exception("Traversal accepted"); } catch (ArgumentException) { }

  PortableDeviceService.RememberDeviceName(PortableLocation.Parts(device)[0], "Test Phone");
  if (PortableDeviceService.ChooseDeviceDisplayName("MTP USB Device", "Test Phone") != "Test Phone" ||
      PortableDeviceService.ChooseDeviceDisplayName("My phone", "Test Phone") != "My phone" ||
      PortableDeviceService.ChooseDeviceDisplayName("mtp", "MTP USB デバイス") != "PortableDeviceDisplayName")
      throw new Exception("Portable device display name");
  const string readable = @"Test Phone\画像 #1%";
  if (PortableDeviceService.DisplayAddress(child) != readable ||
      PortableDeviceService.ResolveDisplayAddress("\"" + readable + "\"") != child ||
      PortableDeviceService.ResolveDisplayAddress(@"C:\Camera") != null ||
      PortableDeviceService.ResolveDisplayAddress(child) != null) throw new Exception("Readable device addresses");
  try { PortableDeviceService.ResolveDisplayAddress(@"Test Phone\..\Camera"); throw new Exception("Readable address accepted traversal"); }
  catch (ArgumentException) {}
  PortableDeviceService.RememberDeviceName("second-device", "Test Phone");
  try { PortableDeviceService.ResolveDisplayAddress(readable); throw new Exception("Ambiguous device address accepted"); }
  catch (ArgumentException) {}

  string storage = PortableLocation.Child(device, "Internal storage");
  string file = PortableLocation.Child(storage, "sample.txt");
  if (PortableLocation.CanWriteTo(device) || PortableLocation.CanWriteTo(PortableLocation.Root) || !PortableLocation.CanWriteTo(storage)) throw new Exception("Write destination guard");
  if (PortableLocation.CanModify(storage) || PortableLocation.CanModify(device) || !PortableLocation.CanModify(file) || PortableLocation.CanModify(@"C:\temp")) throw new Exception("Device/storage mutation guard");
  var photo = new DirTrail.Models.FileItem { FullPath = PortableLocation.Child(storage, "photo.JPG"), Name = "photo.JPG" };
  if(!ThumbnailService.IsPortableEligible(photo)) throw new Exception("Unknown-size portable photo rejected");
  photo.Name = "video.mp4";
  if(!ThumbnailService.IsPortableEligible(photo)) throw new Exception("Portable video rejected");
  photo.IsDirectory = true;
  if(ThumbnailService.IsPortableEligible(photo)) throw new Exception("Directory thumbnail requested");
  photo.IsDirectory = false; photo.Name = "note.txt";
  if(ThumbnailService.IsPortableEligible(photo)) throw new Exception("Text thumbnail requested");
  int n = 0, pulses = 0;
  var snapshots = new System.Collections.Generic.List<PortableReadProgress>();
  var reporter = new Capture(snapshots);
  var listing = PortableWpdListing.Read(storage, () => n < 1700 ? (n++).ToString() : null,
    id => id == "4" ? throw new System.Runtime.InteropServices.COMException("missing", unchecked((int)0x80070490)) :
        new PortableWpdEntry(id, "file"+id+".jpg", null, false, false,
            id == "0" ? 0L : id == "1" ? 5L * 1024 * 1024 * 1024 : (long?)null,
            new DateTime(2026, 11, 26), new DateTime(2026, 11, 27)),
    CancellationToken.None, reporter, () => pulses++, PortableLocation.Parts(device)[0], 21);
  if(listing.Items.Length!=1699 || listing.Skipped!=1 || snapshots.Count<2 || snapshots[0].Items.Length!=8 || pulses<1700) throw new Exception("WPD incremental listing / skipped item / progress");
  if(snapshots[0].Items.Length!=8) throw new Exception("Published snapshot was mutated");
  var firstItem = listing.Items[0];
  if (firstItem.WpdObject is not { SessionId: 21, ObjectId: "0" } address ||
      address.DeviceId != PortableLocation.Parts(device)[0] || snapshots[0].Items[0].WpdObject != address)
      throw new Exception("Portable object identity was not published");
  if (await ThumbnailService.GetPortableAsync(firstItem, CancellationToken.None) != null)
      throw new Exception("A row from a closed WPD session was accepted");
  var refreshed = new DirTrail.Models.FileItem { Name = firstItem.Name, FullPath = firstItem.FullPath,
      Size = firstItem.Size, Created = firstItem.Created, Modified = firstItem.Modified,
      WpdObject = new(address.DeviceId, 22, address.ObjectId) };
  if (!firstItem.UpdateFrom(refreshed) || firstItem.WpdObject != refreshed.WpdObject)
      throw new Exception("A refreshed WPD session did not invalidate the row preview");
  if(listing.Items[0].SizeText!="0 B" || listing.Items[1].Size!=5L*1024*1024*1024 ||
     listing.Items[2].SizeText!="" || listing.Items[0].Created!=new DateTime(2026,11,26) ||
     listing.Items[0].Modified!=new DateTime(2026,11,27)) throw new Exception("WPD file metadata not preserved");
  try { PortableWpdListing.Read(storage, () => "same", id => new(id,"a",null,false,false), CancellationToken.None,null,()=>{}); throw new Exception("Repeated IDs accepted"); } catch(System.IO.IOException) {}
  n=0;
  try { PortableWpdListing.Read(storage, () => n++<2 ? n.ToString() : null, id=>new(id,"duplicate",null,false,false), CancellationToken.None,null,()=>{}); throw new Exception("Ambiguous names accepted"); } catch(System.IO.IOException) {}
  n=0;
  try { PortableWpdListing.Read(storage, () => n++==0 ? "bad" : null, id=>throw new System.Runtime.InteropServices.COMException("missing",unchecked((int)0x80070490)), CancellationToken.None,null,()=>{}); throw new Exception("All failures became empty"); } catch(System.IO.IOException) {}
  try { PortableWpdListing.Read(storage, () => throw new System.Runtime.InteropServices.COMException("disconnected",unchecked((int)0x8007048f)), id=>new(id,id,null,false,false), CancellationToken.None,null,()=>{}); throw new Exception("Disconnect swallowed"); } catch(System.Runtime.InteropServices.COMException) {}
  using(var canceled=new CancellationTokenSource()) {
    canceled.Cancel();
    try { PortableWpdListing.Read(storage,()=>throw new Exception("Native call after cancellation"),id=>new(id,id,null,false,false),canceled.Token,null,()=>{}); throw new Exception("Cancellation ignored"); } catch(OperationCanceledException) {}
  }
  if(System.Runtime.InteropServices.Marshal.SizeOf<PortableWpdNative.Key>()!=20) throw new Exception("PROPERTYKEY ABI size");
  // Exercise only in-memory WPD property bags. Does not open/enumerate a device.
  await Task.Run(() => {
   System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(PortableWpdNative.CoInitializeEx(IntPtr.Zero,0));
   PortableWpdNative.Values values=null; PortableWpdNative.Keys keys=null;
   try {
    values=PortableWpdNative.Create<PortableWpdNative.Values>("0c15d503-d017-47ce-9016-7b3f978721cc");
    keys=PortableWpdNative.Create<PortableWpdNative.Keys>("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
    var key=new PortableWpdNative.Key("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C",4);
    keys.Add(in key); keys.GetCount(out uint count);
    if(count!=1) throw new Exception("Key collection COM ABI");
    values.SetStringValue(in key,"写真.jpg");
    IntPtr text=IntPtr.Zero;
    try {
     System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(values.GetStringValue(in key,out text));
     if(System.Runtime.InteropServices.Marshal.PtrToStringUni(text)!="写真.jpg") throw new Exception("String COM ABI");
    } finally { if(text!=IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(text); }
    values.SetUnsignedIntegerValue(in key,0x80000000); values.GetUnsignedIntegerValue(in key,out uint access);
    if(access!=0x80000000) throw new Exception("Access COM ABI");
    var expected=Guid.NewGuid(); values.SetGuidValue(in key,in expected);
    System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(values.GetGuidValue(in key,out Guid actual));
    if(actual!=expected) throw new Exception("Guid COM ABI");
   } finally { PortableWpdNative.Release(keys); PortableWpdNative.Release(values); PortableWpdNative.CoUninitialize(); }
  });
  using(var bytes = new System.IO.MemoryStream(new byte[] {1,2,3,4,5})) {
   var bounded = await PortableDeviceService.ReadPreviewBytesAsync(bytes,4,CancellationToken.None);
   if(!bounded.Truncated || bounded.Bytes.Length!=4 || bounded.Bytes[3]!=4) throw new Exception("Preview byte limit");
   bytes.Position=0;
   var exact = await PortableDeviceService.ReadPreviewBytesAsync(bytes,5,CancellationToken.None);
   if(exact.Truncated || exact.Bytes.Length!=5) throw new Exception("Exact preview limit marked truncated");
   using var stop = new CancellationTokenSource(); stop.Cancel();
   try { await PortableDeviceService.ReadPreviewBytesAsync(bytes,4,stop.Token); throw new Exception("Preview cancellation ignored"); } catch(OperationCanceledException) {}
  }
  var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
  using var cancel = new CancellationTokenSource();
  var first = PortableDeviceService.RunAsync(() => release.Task, cancel.Token);
  cancel.Cancel();
  try { await first; throw new Exception("Cancellation ignored"); }
  catch (OperationCanceledException) { }
  bool ran = false;
  try { await PortableDeviceService.RunAsync(() => { ran=true; return Task.FromResult(true); }, CancellationToken.None); throw new Exception("Occupied slot reused"); }
  catch (InvalidOperationException) { }
  if (ran) throw new Exception("Work started while slot was occupied");
  using(var waitingCancel = new CancellationTokenSource()) {
   var waiting = PortableDeviceService.RunAsync(() => Task.FromResult(true), waitingCancel.Token, waitForPrevious:true);
   waitingCancel.Cancel();
   try { await waiting; throw new Exception("Queued navigation ignored cancellation"); } catch(OperationCanceledException) {}
  }
  bool nextRan = false;
  var next = PortableDeviceService.RunAsync(() => { nextRan=true; return Task.FromResult(true); }, CancellationToken.None, waitForPrevious:true);
  await Task.Delay(20);
  if(nextRan || next.IsCompleted) throw new Exception("Queued read overlapped native work");
  release.SetResult(true);
  await next;
  if(!nextRan) throw new Exception("Queued read did not resume after previous work ended");
  for (int i=0;i<100;i++) {
   try { await PortableDeviceService.RunAsync(() => Task.FromResult(true), CancellationToken.None); Console.WriteLine("PASS: paths, protected roots, WPD incremental listing, failures, duplicate IDs/names, cancellation, ABI layout, in-memory WPD COM interop and native work slot"); return; }
   catch (InvalidOperationException) { await Task.Delay(10); }
  }
  throw new Exception("Slot was not released");
 }
}
"@
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($check))
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$comp = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('PortableChecksAssembly', $trees, $refs, $options)
$stream = [IO.MemoryStream]::new()
$result = $comp.Emit($stream)
if (!$result.Success) { throw (($result.Diagnostics | Where-Object Severity -eq Error) -join "`n") }
[Reflection.Assembly]::Load($stream.ToArray()) | Out-Null
[DirTrail.Services.PortableChecks]::Run().GetAwaiter().GetResult()
