#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$PackageName,
    [string]$OutputRoot = (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults'),
    [ValidateSet('Start','Files1k','Files10k','Files100k','Images')]
    [string[]]$Cases = @('Start','Files1k','Files10k','Files100k','Images'),
    [ValidateSet('Both','Fresh','Background')][string]$Mode = 'Both',
    [switch]$FrameDiagnostics,
    [switch]$PassiveStartup,
    [ValidateSet('External','Profile')][string]$PassiveLaunch = 'External',
    [ValidateRange(1000,10000)][int]$PassiveObservationMs = 1200,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
if ($PassiveStartup -and ($FrameDiagnostics -or $Mode -ne 'Fresh' -or $Cases.Count -ne 1 -or $Cases[0] -ne 'Start')) {
    throw 'Use -PassiveStartup only with -Cases Start -Mode Fresh, without -FrameDiagnostics.'
}
if (!$PassiveStartup -and $PassiveLaunch -ne 'External') { throw '-PassiveLaunch Profile requires -PassiveStartup.' }

# Independent implementation of the visual timing method described in rustyfiles
# (rf-win/src/bench.rs, MIT; version 1.3.5). Do not touch its fixtures or results.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class DirTrailGuiSpeed {
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivation {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string args, uint flags, out int pid);
    }
    public static int Launch(string appId, string folder, string profile) {
        var manager = (IActivation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true));
        try {
            string args = (string.IsNullOrEmpty(folder) ? "" : "--open \"" + folder + "\" ") + "--data-dir \"" + profile + "\"";
            manager.ActivateApplication(appId, args, 0, out int pid); return pid;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct BitmapHeader {
        public uint Size; public int Width, Height; public ushort Planes, Bits;
        public uint Compression, ImageSize; public int XPels, YPels; public uint Used, Important;
    }
    delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr arg);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct ProcessEntry {
        public uint Size, Usage, Pid; public UIntPtr Heap; public uint Module, Threads, Parent; public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Name;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    sealed class ProcessSample { public long Start; public double Cpu; public long Ram, Peak; }
    static Dictionary<int,ProcessSample> SampleTree(int root) {
        var parents = new Dictionary<int,int>();
        IntPtr snapshot=CreateToolhelp32Snapshot(2,0);
        if (snapshot==new IntPtr(-1)) throw new InvalidOperationException("Cannot enumerate processes.");
        try {
            var entry=new ProcessEntry { Size=(uint)Marshal.SizeOf<ProcessEntry>() };
            if (!Process32First(snapshot,ref entry)) throw new InvalidOperationException("Cannot read process snapshot.");
            do { parents[(int)entry.Pid]=(int)entry.Parent; } while(Process32Next(snapshot,ref entry));
        } finally { CloseHandle(snapshot); }
        var tree=new HashSet<int>{root};
        bool added;
        do { added=false; foreach(var pair in parents) if(tree.Contains(pair.Value)) added |= tree.Add(pair.Key); } while(added);
        var result=new Dictionary<int,ProcessSample>();
        foreach(int id in tree) {
            try {
                using var p=Process.GetProcessById(id);
                result[id]=new ProcessSample { Start=p.StartTime.ToUniversalTime().Ticks, Cpu=p.TotalProcessorTime.TotalMilliseconds, Ram=p.WorkingSet64, Peak=p.PeakWorkingSet64 };
            } catch (Exception) when(id!=root) { /* Child may have exited between snapshot and sample. */ }
        }
        return result;
    }

    public static IntPtr FindWindow(int pid) {
        IntPtr result = IntPtr.Zero;
        EnumWindows((hwnd, arg) => {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out int owner);
            if (owner != pid) return true;
            var title = new StringBuilder(128);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString() != "DirTrail") return true;
            result = hwnd; return false;
        }, IntPtr.Zero);
        return result;
    }
    public static bool Close(IntPtr hwnd, int pid) {
        return IsWindow(hwnd) && GetWindowThreadProcessId(hwnd, out int owner) != 0 && owner == pid
            && PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
    }

    public sealed class Reading {
        public double WindowMs, SettledMs, CaptureEndMs;
        public double CpuMs;
        public long Ram, PeakRam;
        public int Processes;
        public int Width, Height, Samples, CaptureFailures;
        public bool TimedOut;
        public bool PassiveStable;
        public double[] Changes;
        public FrameSample[] Frames;
        public PassiveFrame[] PassiveFrames;
        public IntPtr Window;
    }
    public sealed class PassiveFrame {
        public double StartMs { get; set; }
        public double EndMs { get; set; }
        public string Status { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double? DarkPercent { get; set; }
        public double? CenterDarkPercent { get; set; }
        public bool? HashChanged { get; set; }
        public bool? BoundsChanged { get; set; }
        public int? RgbPixels { get; set; }
        public string RgbBounds { get; set; }
        public string Thumbnail { get; set; }
        public string BlockingHwnd { get; set; }
        public string BlockingRootHwnd { get; set; }
        public string BlockingOwnerHwnd { get; set; }
        public int? BlockingPid { get; set; }
        public string BlockingClass { get; set; }
        public int? HitX { get; set; }
        public int? HitY { get; set; }
        public int? CursorX { get; set; }
        public int? CursorY { get; set; }
    }
    public sealed class FrameSample {
        public double StartMs { get; set; }
        public double PrintWindowMs { get; set; }
        public double CompareMs { get; set; }
        public string Status { get; set; }
        public bool? HashChanged { get; set; }
        public int? RgbPixels { get; set; }
        public int? AlphaPixels { get; set; }
        public int? AlphaOnlyPixels { get; set; }
        public string RgbBounds { get; set; }
        public string AlphaBounds { get; set; }
    }
    struct PixelBounds {
        int left, top, right, bottom;
        public int Count;
        public void Add(int x, int y) {
            if (Count++ == 0) { left = right = x; top = bottom = y; }
            else {
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x); bottom = Math.Max(bottom, y);
            }
        }
        public override string ToString() => Count == 0 ? "" : $"{left},{top},{right},{bottom}";
    }
    // The DIB is top-down BGRA. Compare every pixel, not just the words sampled
    // by the reference hash. Bounds are inclusive, in window-relative physical pixels.
    public static void CompareFrame(long[] previous, long[] current, int width, FrameSample frame) {
        var rgb = new PixelBounds();
        var alpha = new PixelBounds();
        int alphaOnly = 0;
        for (int i = 0; i < current.Length; i++) {
            ulong difference = unchecked((ulong)(previous[i] ^ current[i]));
            if (difference == 0) continue;
            for (int half = 0; half < 2; half++) {
                uint pixel = unchecked((uint)(difference >> (half * 32)));
                if (pixel == 0) continue;
                int index = i * 2 + half;
                bool rgbChanged = (pixel & 0x00ffffffu) != 0;
                bool alphaChanged = (pixel & 0xff000000u) != 0;
                if (rgbChanged) rgb.Add(index % width, index / width);
                if (alphaChanged) {
                    alpha.Add(index % width, index / width);
                    if (!rgbChanged) alphaOnly++;
                }
            }
        }
        frame.RgbPixels = rgb.Count;
        frame.AlphaPixels = alpha.Count;
        frame.AlphaOnlyPixels = alphaOnly;
        frame.RgbBounds = rgb.ToString();
        frame.AlphaBounds = alpha.ToString();
    }
    public static Reading Measure(int pid, Stopwatch clock, bool shared, bool frameDiagnostics) {
        var previousDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previousDpi == IntPtr.Zero) throw new InvalidOperationException("Cannot select per-monitor DPI awareness.");
        IntPtr hwnd = IntPtr.Zero, dc = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try {
            while (clock.ElapsedMilliseconds < 45000 && (hwnd = FindWindow(pid)) == IntPtr.Zero) Thread.Sleep(5);
            if (hwnd == IntPtr.Zero) throw new TimeoutException("No visible DirTrail window within 45 seconds.");
            var r = new Reading { Window = hwnd, WindowMs = clock.Elapsed.TotalMilliseconds };
            GetCursorPos(out Point point);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromPoint(point, 2), ref info)) throw new InvalidOperationException("Cannot resolve monitor.");
            if (info.Work.Right-info.Work.Left < 1200 || info.Work.Bottom-info.Work.Top < 800)
                throw new InvalidOperationException("Monitor work area is smaller than 1200 x 800 physical pixels.");
            if (!MoveWindow(hwnd, info.Work.Left, info.Work.Top, 1200, 800, true) ||
                !SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0053) || !GetWindowRect(hwnd, out Rect bounds))
                throw new InvalidOperationException("Cannot set the benchmark window bounds.");
            r.Width = bounds.Right-bounds.Left; r.Height = bounds.Bottom-bounds.Top;
            if (r.Width != 1200 || r.Height != 800) throw new InvalidOperationException("Window size is not 1200 x 800.");
            // As in the reference benchmark, shared-process CPU is measured
            // from window appearance; a fresh process contributes its lifetime CPU.
            var cpuAtWindow = SampleTree(pid);
            dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate capture DC.");
            var header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = r.Width, Height = -r.Height, Planes = 1, Bits = 32 };
            bmp = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate capture bitmap.");
            old = SelectObject(dc,bmp);
            var pixels = new long[r.Width*r.Height/2];
            var blank = new long[pixels.Length];
            var changes = new List<double>();
            var frames = frameDiagnostics ? new List<FrameSample>() : null;
            var previous = frameDiagnostics ? new long[pixels.Length] : null;
            ulong? lastHash = null;
            double lastChange = 0, lastGood = 0;
            while (clock.ElapsedMilliseconds < 45000) {
                if (!IsWindowVisible(hwnd)) throw new InvalidOperationException("Test window disappeared during capture.");
                double now = clock.Elapsed.TotalMilliseconds;
                Marshal.Copy(blank, 0, bits, blank.Length);
                double printStart = frameDiagnostics ? clock.Elapsed.TotalMilliseconds : 0;
                if (PrintWindow(hwnd, dc, 2)) {
                    var frame = frameDiagnostics ? new FrameSample {
                        StartMs = now, PrintWindowMs = clock.Elapsed.TotalMilliseconds - printStart
                    } : null;
                    Marshal.Copy(bits, pixels, 0, pixels.Length);
                    ulong hash = 14695981039346656037UL;
                    bool varied = false;
                    for (int i=0; i<pixels.Length; i+=2) {
                        unchecked { hash = (hash ^ (ulong)pixels[i])*1099511628211UL; }
                        varied |= pixels[i] != pixels[0];
                    }
                    // An all-black/constant frame is not evidence of a drawn list.
                    if (varied) {
                        r.Samples++;
                        if (frame != null) {
                            frame.Status = lastHash.HasValue ? "Compared" : "Baseline";
                            frame.HashChanged = lastHash.HasValue ? lastHash != hash : (bool?)null;
                            double compareStart = clock.Elapsed.TotalMilliseconds;
                            if (lastHash.HasValue) CompareFrame(previous, pixels, r.Width, frame);
                            Array.Copy(pixels, previous, pixels.Length);
                            frame.CompareMs = clock.Elapsed.TotalMilliseconds - compareStart;
                            frames.Add(frame);
                        }
                        if (lastHash != hash || now-lastGood >= 500) { lastHash = hash; lastChange = now; changes.Add(now); }
                        lastGood = now;
                        if (now-lastChange >= 500) break;
                    } else {
                        r.CaptureFailures++;
                        if (frame != null) { frame.Status = "Constant"; frames.Add(frame); }
                    }
                } else {
                    r.CaptureFailures++;
                    if (frameDiagnostics) frames.Add(new FrameSample {
                        StartMs = now, PrintWindowMs = clock.Elapsed.TotalMilliseconds - printStart, Status = "CaptureFailed"
                    });
                }
                Thread.Sleep(25);
            }
            if (r.Samples == 0) throw new InvalidOperationException("No valid rendered frame captured.");
            r.TimedOut = clock.ElapsedMilliseconds >= 45000;
            r.SettledMs = lastChange; r.CaptureEndMs = clock.Elapsed.TotalMilliseconds; r.Changes = changes.ToArray();
            r.Frames = frames?.ToArray();
            var final=SampleTree(pid); r.Processes=final.Count;
            foreach(var pair in final) {
                var sample=pair.Value; r.Ram+=sample.Ram;
                double before=shared && cpuAtWindow.TryGetValue(pair.Key,out var prior) && prior.Start==sample.Start ? prior.Cpu : 0;
                r.CpuMs+=Math.Max(0,sample.Cpu-before);
            }
            if (!shared && final.TryGetValue(pid,out var owner)) r.PeakRam=owner.Peak;
            return r;
        } finally {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0013);
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    // Observe the composed desktop, without moving, activating, or requesting a
    // paint from the window. Keep this diagnostic separate from the reference benchmark.
    const int PassiveWidth=240, PassiveHeight=160;

    // Move the pointer before launch, never during the timed observation.
    // Keep the original monitor to avoid changing its DPI/placement conditions.
    public static int[] ParkPassiveCursor() {
        var previousDpi=SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previousDpi==IntPtr.Zero) throw new InvalidOperationException("Cannot select per-monitor DPI awareness.");
        try {
            if (!GetCursorPos(out Point original)) throw new InvalidOperationException("Cannot read cursor position.");
            var monitor=MonitorFromPoint(original,2);
            var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if (monitor==IntPtr.Zero || !GetMonitorInfo(monitor,ref info)) throw new InvalidOperationException("Cannot resolve cursor monitor.");
            int x=info.Work.Left+1, y=info.Work.Top+1;
            if (!SetCursorPos(x,y)) throw new InvalidOperationException("Cannot park cursor.");
            return new[]{original.X,original.Y,x,y};
        } finally { SetThreadDpiAwarenessContext(previousDpi); }
    }
    public static bool RestorePassiveCursor(int[] parking) {
        var previousDpi=SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previousDpi==IntPtr.Zero) throw new InvalidOperationException("Cannot select per-monitor DPI awareness.");
        try {
            if (!GetCursorPos(out Point current)) throw new InvalidOperationException("Cannot read cursor position.");
            // Do not override a pointer moved by the user during the benchmark.
            if (current.X!=parking[2] || current.Y!=parking[3]) return false;
            if (!SetCursorPos(parking[0],parking[1])) throw new InvalidOperationException("Cannot restore cursor.");
            return true;
        } finally { SetThreadDpiAwarenessContext(previousDpi); }
    }
    static bool TryPassiveBounds(IntPtr hwnd, out Rect bounds) {
        bounds=default;
        if (!GetClientRect(hwnd,out Rect client)) return false;
        var origin=new Point();
        if (!ClientToScreen(hwnd,ref origin) || client.Right<40 || client.Bottom<40) return false;
        // Exclude the edges (resize borders, rounded corners and shadows).
        bounds=new Rect { Left=origin.X+12, Top=origin.Y+12, Right=origin.X+client.Right-12, Bottom=origin.Y+client.Bottom-12 };
        return true;
    }
    static bool SameBounds(Rect a, Rect b) => a.Left==b.Left && a.Top==b.Top && a.Right==b.Right && a.Bottom==b.Bottom;
    static void RecordBlocker(PassiveFrame frame, IntPtr hit) {
        IntPtr root=GetAncestor(hit,2);
        frame.BlockingHwnd=$"0x{hit.ToInt64():X}";
        frame.BlockingRootHwnd=$"0x{root.ToInt64():X}";
        frame.BlockingOwnerHwnd=$"0x{GetWindow(root,4).ToInt64():X}";
        if (GetWindowThreadProcessId(hit,out int pid)!=0) frame.BlockingPid=pid;
        var name=new StringBuilder(256);
        if (GetClassName(hit,name,name.Capacity)>0) frame.BlockingClass=name.ToString();
        if (GetCursorPos(out Point cursor)) { frame.CursorX=cursor.X; frame.CursorY=cursor.Y; }
    }
    static string PassiveVisibility(IntPtr hwnd, Rect b, PassiveFrame frame) {
        IntPtr foreground=GetForegroundWindow();
        if (foreground!=hwnd) { RecordBlocker(frame,foreground); return "NotForeground"; }
        int x=GetSystemMetrics(76), y=GetSystemMetrics(77);
        if (b.Left<x || b.Top<y || b.Right>x+GetSystemMetrics(78) || b.Bottom>y+GetSystemMetrics(79)) return "OffScreen";
        // Reject covered samples rather than forcing the application to the top.
        foreach (int px in new[]{b.Left,(b.Left+b.Right)/2,b.Right-1})
            foreach (int py in new[]{b.Top,(b.Top+b.Bottom)/2,b.Bottom-1}) {
                IntPtr hit=WindowFromPoint(new Point { X=px, Y=py });
                if (hit!=hwnd && GetAncestor(hit,2)!=hwnd) {
                    frame.HitX=px; frame.HitY=py; RecordBlocker(frame,hit); return "Covered";
                }
            }
        return null;
    }
    static void SaveThumbnail(string path, int[] pixels) {
        using var output=new BinaryWriter(File.Create(path));
        output.Write((ushort)0x4d42); output.Write(54+pixels.Length*4); output.Write(0); output.Write(54);
        output.Write(40); output.Write(PassiveWidth); output.Write(-PassiveHeight); output.Write((ushort)1); output.Write((ushort)32);
        output.Write(0); output.Write(pixels.Length*4); output.Write(0); output.Write(0); output.Write(0); output.Write(0);
        foreach (int pixel in pixels) output.Write(pixel & 0x00ffffff);
    }
    public static Reading ObservePassive(int pid, Stopwatch clock, string thumbnailDirectory, int observationMs) {
        var previousDpi=SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (previousDpi==IntPtr.Zero) throw new InvalidOperationException("Cannot select per-monitor DPI awareness.");
        IntPtr hwnd=IntPtr.Zero, screen=IntPtr.Zero, dc=IntPtr.Zero, bmp=IntPtr.Zero, old=IntPtr.Zero;
        try {
            while (clock.ElapsedMilliseconds<45000 && (hwnd=FindWindow(pid))==IntPtr.Zero) Thread.Sleep(5);
            if (hwnd==IntPtr.Zero) throw new TimeoutException("No visible DirTrail window within 45 seconds.");
            var r=new Reading { Window=hwnd, WindowMs=clock.Elapsed.TotalMilliseconds };
            const int quietMs=250;
            double until=r.WindowMs+observationMs;
            double limit=r.WindowMs+Math.Max(observationMs,2500);
            double quietSince=r.WindowMs;
            screen=GetDC(IntPtr.Zero);
            dc=CreateCompatibleDC(screen);
            if (screen==IntPtr.Zero || dc==IntPtr.Zero) throw new InvalidOperationException("Cannot allocate passive capture DC.");
            var header=new BitmapHeader { Size=(uint)Marshal.SizeOf<BitmapHeader>(), Width=PassiveWidth, Height=-PassiveHeight, Planes=1, Bits=32 };
            bmp=CreateDIBSection(dc,ref header,0,out IntPtr bits,IntPtr.Zero,0);
            if (bmp==IntPtr.Zero || bits==IntPtr.Zero) throw new InvalidOperationException("Cannot allocate passive capture bitmap.");
            old=SelectObject(dc,bmp);
            // The default BLACKONWHITE mode ANDs eliminated pixels and can
            // turn real text and controls black when shrinking a dark UI.
            if (SetStretchBltMode(dc,3)==0) throw new InvalidOperationException("Cannot select COLORONCOLOR for passive capture.");
            var pixels=new int[PassiveWidth*PassiveHeight];
            var previousPixels=new int[pixels.Length];
            var frames=new List<PassiveFrame>();
            var thumbnails=new List<(string Name,int[] Pixels)>();
            var changes=new List<double>();
            ulong? lastHash=null;
            Rect lastBounds=default;
            PassiveFrame lastCaptured=null;
            while (clock.Elapsed.TotalMilliseconds<until || (!r.PassiveStable && clock.Elapsed.TotalMilliseconds<limit)) {
                if (!IsWindowVisible(hwnd)) throw new InvalidOperationException("Test window disappeared during passive capture.");
                var frame=new PassiveFrame { StartMs=clock.Elapsed.TotalMilliseconds };
                if (!TryPassiveBounds(hwnd,out Rect b)) frame.Status="BoundsUnavailable";
                else {
                    frame.X=b.Left; frame.Y=b.Top; frame.Width=b.Right-b.Left; frame.Height=b.Bottom-b.Top;
                    frame.Status=PassiveVisibility(hwnd,b,frame);
                    if (frame.Status==null) {
                        bool captured=StretchBlt(dc,0,0,PassiveWidth,PassiveHeight,screen,b.Left,b.Top,frame.Width,frame.Height,0x00cc0020);
                        frame.EndMs=clock.Elapsed.TotalMilliseconds;
                        if (!captured) frame.Status="CaptureFailed";
                        else if (!TryPassiveBounds(hwnd,out Rect after) || !SameBounds(b,after)) frame.Status="GeometryChanged";
                        else if ((frame.Status=PassiveVisibility(hwnd,after,frame))==null) {
                            Marshal.Copy(bits,pixels,0,pixels.Length);
                            ulong hash=14695981039346656037UL;
                            int dark=0, centerDark=0;
                            var rgbDifference=new PixelBounds();
                            for(int i=0;i<pixels.Length;i++) {
                                int rgb=pixels[i]&0x00ffffff;
                                unchecked { hash=(hash^(uint)rgb)*1099511628211UL; }
                                if (lastHash.HasValue && rgb!=(previousPixels[i]&0x00ffffff))
                                    rgbDifference.Add(i%PassiveWidth,i/PassiveWidth);
                                if ((rgb&255)<=16 && ((rgb>>8)&255)<=16 && ((rgb>>16)&255)<=16) {
                                    dark++;
                                    int px=i%PassiveWidth, py=i/PassiveWidth;
                                    if (px>=PassiveWidth/4 && px<PassiveWidth*3/4 && py>=PassiveHeight/4 && py<PassiveHeight*3/4) centerDark++;
                                }
                            }
                            frame.Status="Captured";
                            frame.DarkPercent=100.0*dark/pixels.Length;
                            frame.CenterDarkPercent=100.0*centerDark/(PassiveWidth*PassiveHeight/4);
                            frame.HashChanged=lastHash.HasValue ? lastHash!=hash : (bool?)null;
                            frame.BoundsChanged=lastHash.HasValue ? !SameBounds(lastBounds,b) : (bool?)null;
                            frame.RgbPixels=lastHash.HasValue ? rgbDifference.Count : (int?)null;
                            frame.RgbBounds=lastHash.HasValue ? rgbDifference.ToString() : null;
                            bool changed=!lastHash.HasValue || rgbDifference.Count>0 || frame.BoundsChanged==true;
                            if (changed) {
                                changes.Add(frame.EndMs); quietSince=frame.EndMs;
                                if (thumbnails.Count<24) {
                                    frame.Thumbnail=$"frame-{frames.Count:D3}-{frame.EndMs:F0}ms.bmp";
                                    thumbnails.Add((frame.Thumbnail,(int[])pixels.Clone()));
                                }
                            }
                            lastHash=hash; lastBounds=b;
                            Array.Copy(pixels,previousPixels,pixels.Length);
                            r.PassiveStable=!changed && frame.EndMs-quietSince>=quietMs;
                            lastCaptured=frame;
                            r.Width=frame.Width; r.Height=frame.Height; r.Samples++;
                        }
                    }
                }
                if (frame.EndMs==0) frame.EndMs=clock.Elapsed.TotalMilliseconds;
                if (frame.Status!="Captured") {
                    r.CaptureFailures++; r.PassiveStable=false; quietSince=frame.EndMs;
                }
                frames.Add(frame);
                Thread.Sleep(25);
            }
            r.CaptureEndMs=clock.Elapsed.TotalMilliseconds;
            r.Changes=changes.ToArray(); r.SettledMs=changes.Count==0 ? 0 : changes[changes.Count-1];
            r.PassiveFrames=frames.ToArray();
            // Diagnostic CPU/memory sample uses the longer passive observation interval.
            var final=SampleTree(pid); r.Processes=final.Count;
            foreach(var sample in final.Values) { r.CpuMs+=sample.Cpu; r.Ram+=sample.Ram; }
            if (final.TryGetValue(pid,out var owner)) r.PeakRam=owner.Peak;
            // Save only small app-interior thumbnails, after the timed interval.
            if (lastCaptured!=null && lastCaptured.Thumbnail==null && frames[frames.Count-1]==lastCaptured) {
                lastCaptured.Thumbnail=$"frame-final-{lastCaptured.EndMs:F0}ms.bmp";
                thumbnails.Add((lastCaptured.Thumbnail,(int[])pixels.Clone()));
            }
            Directory.CreateDirectory(thumbnailDirectory);
            foreach(var image in thumbnails) SaveThumbnail(Path.Combine(thumbnailDirectory,image.Name),image.Pixels);
            return r;
        } finally {
            if (old!=IntPtr.Zero) SelectObject(dc,old);
            if (bmp!=IntPtr.Zero) DeleteObject(bmp);
            if (dc!=IntPtr.Zero) DeleteDC(dc);
            if (screen!=IntPtr.Zero) ReleaseDC(IntPtr.Zero,screen);
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    // PNG fixture generator: RGB, 320x240, with the same color/gradient inputs
    // as the RustyFiles 1.3.5 image dataset. PNG encoder may differ.
    static void UInt32(Stream s, uint n) { s.WriteByte((byte)(n>>24)); s.WriteByte((byte)(n>>16)); s.WriteByte((byte)(n>>8)); s.WriteByte((byte)n); }
    static void Chunk(Stream s, string name, byte[] bytes) {
        UInt32(s, (uint)bytes.Length); byte[] tag = Encoding.ASCII.GetBytes(name);
        s.Write(tag); s.Write(bytes); uint crc = 0xffffffff;
        foreach (var a in new[]{tag,bytes}) foreach (byte b in a) { crc ^= b; for(int k=0;k<8;k++) crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0); }
        UInt32(s,~crc);
    }
    public static void MakeImage(string path, int index) {
        const int w=320,h=240; var raw = new byte[h*(1+w*3)];
        float hue = index*47%360;
        var gradient=new byte[(w+h-1)*3];
        for(int i=0;i<w+h-1;i++) for(int c=0;c<3;c++) {
            float t=(float)i/(w+h);
            gradient[i*3+c]=(byte)((MathF.Sin((hue+c*120)/360f*MathF.Tau)*0.5f+0.5f)*200*(0.5f+t*0.5f)+30);
        }
        for(int y=0;y<h;y++) Array.Copy(gradient,y*3,raw,y*(1+w*3)+1,w*3);
        using var data = new MemoryStream();
        using(var z = new ZLibStream(data, CompressionLevel.Fastest, true)) z.Write(raw);
        using var output=File.Create(path);
        output.Write(new byte[]{137,80,78,71,13,10,26,10});
        using var ihdr=new MemoryStream(); UInt32(ihdr,w); UInt32(ihdr,h); ihdr.Write(new byte[]{8,2,0,0,0});
        Chunk(output,"IHDR",ihdr.ToArray()); Chunk(output,"IDAT",data.ToArray()); Chunk(output,"IEND",Array.Empty<byte>());
    }
}
'@

function Get-CompleteMedian($group, [string]$property) {
    $values = @($group | ForEach-Object { $_.$property } | Where-Object { $null -ne $_ } | Sort-Object)
    if ($values.Count -ne 3) { return $null }
    return $values[1]
}
function Read-StartupTiming($logFiles, [DateTimeOffset]$launchUtc) {
    $events = @(foreach ($file in $logFiles) {
        foreach ($line in (Get-Content -LiteralPath $file.FullName)) {
            if ($line -notmatch '"category"\s*:\s*"(startup-timing|activation)"') { continue }
            try { $line | ConvertFrom-Json } catch { continue }
        }
    })
    $timing = @($events | Where-Object category -eq 'startup-timing' | Select-Object -Last 1)
    if ($timing.Count -ne 1 -or $timing[0].message -notmatch '^result=ready ') { throw 'Startup completion log was not verified.' }
    $message = $timing[0].message
    $origin = [regex]::Match($message,'\boriginUtc=(\S+)')
    $ready = [regex]::Match($message,'\bloaded\.ui-enabled:([\d.]+)(?:,|$)')
    $processOffset = [regex]::Match($message,'\bprocessToOriginMs=([\d.]+)')
    if (!$origin.Success -or !$ready.Success) { throw 'Startup completion timing is missing.' }
    $elapsed = [double]::Parse($ready.Groups[1].Value,[Globalization.CultureInfo]::InvariantCulture)
    $originUtc = [DateTimeOffset]::Parse($origin.Groups[1].Value,[Globalization.CultureInfo]::InvariantCulture)
    $open = $events | Where-Object { $_.category -eq 'activation' -and $_.message -like 'open-tab id=*' } | Select-Object -First 1
    $reuse = $events | Where-Object { $_.category -eq 'activation' -and $_.message -like 'reuse-tab id=*' } | Select-Object -First 1
    [pscustomobject]@{
        ReadyMs = [math]::Round(($originUtc-$launchUtc).TotalMilliseconds+$elapsed,1)
        ProcessReadyMs = if ($processOffset.Success) { [math]::Round([double]::Parse($processOffset.Groups[1].Value,[Globalization.CultureInfo]::InvariantCulture)+$elapsed,1) } else { $null }
        ExternalOpenMs = if ($open) { [math]::Round(([DateTimeOffset]$open.time-$launchUtc).TotalMilliseconds,1) } else { $null }
        ExternalReuseMs = if ($reuse) { [math]::Round(([DateTimeOffset]$reuse.time-$launchUtc).TotalMilliseconds,1) } else { $null }
    }
}
if ($CheckOnly) {
    $checkRows = @(@{WindowMs=10;SettledMs=200},@{WindowMs=30;SettledMs=100},@{WindowMs=20;SettledMs=300})
    if ((Get-CompleteMedian $checkRows WindowMs) -ne 20 -or (Get-CompleteMedian $checkRows SettledMs) -ne 200) { throw 'Independent median check failed.' }
    $checkRows[0].SettledMs = $null
    if ($null -ne (Get-CompleteMedian $checkRows SettledMs)) { throw 'Unconfirmed timing unexpectedly included in median.' }
    Write-Output 'PASS: benchmark helper loaded; independent medians verified.'; return
}
if (!$IsWindows -or ![Environment]::UserInteractive -or [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run from an unlocked Windows desktop with pwsh -STA.'
}
if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) {
    throw 'Exit DirTrail completely (including its tray instance) before starting. No existing instance will be terminated.'
}
$packages = @(Get-AppxPackage -PackageTypeFilter Main | Where-Object {
    if ($PackageName) { $_.Name -eq $PackageName -or $_.PackageFamilyName -eq $PackageName }
    else { $_.Name -in 'DirTrail','shiva9ro.DirTrail','DirTrail.Validation' }
})
if ($packages.Count -ne 1) { throw 'Select exactly one installed DirTrail package with -PackageName.' }
$package = $packages[0]
$appId = "$($package.PackageFamilyName)!App"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$root = Join-Path $OutputRoot ('DirTrail-GuiSpeed-' + [guid]::NewGuid().ToString('N'))
$fixtures = Join-Path $root 'fixtures'
[void][IO.Directory]::CreateDirectory($fixtures)
$rows = [Collections.Generic.List[object]]::new()
$owned = [Collections.Generic.Dictionary[int,Diagnostics.Process]]::new()
$meta = [ordered]@{ Package=$package.PackageFullName; Version=[string]$package.Version; Architecture=[string]$package.Architecture;
    OS=[Environment]::OSVersion.VersionString; OSArchitecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
    Started=(Get-Date).ToString('o'); WindowWidth=1200; WindowHeight=800; QuietMs=500; PollSleepMs=25; TimeoutMs=45000;
    Launch='Package activation manager'; Warmup=1; Trials=3; State='Running'; Cases=$Cases; Mode=$Mode;
    CpuScope='Visible process and live descendants; shared CPU from window appearance';
    Cache='Warm-up, not OS-cold'; WarmMode='Same hidden instance and tab; fresh isolated profile per case';
    Metric='Last visible frame change; not all entries loaded'; ImageEncoder='RGB PNG, same gradient, independent encoding' }
if ($FrameDiagnostics) {
    $meta.FrameDiagnostics = $true
    $meta.FrameBounds = 'Window-relative physical pixels: inclusive left,top,right,bottom; comparison with previous valid frame'
    $meta.FrameDiagnosticsOverhead = 'Full-pixel comparisons are diagnostic only; do not compare these timings directly to ordinary benchmark results'
}
if ($PassiveStartup) {
    $meta.PassiveStartup = $true
    $meta.WindowWidth = $null; $meta.WindowHeight = $null; $meta.QuietMs = 250
    $meta.PassiveLaunch = $PassiveLaunch
    $meta.ObservationMsAfterWindow = $PassiveObservationMs
    $meta.MaxObservationMsAfterWindow = [math]::Max($PassiveObservationMs,2500)
    $meta.Capture = 'Composed desktop, foreground unobscured window client crop downsampled to 240x160 with COLORONCOLOR; no move, topmost or PrintWindow'
    $meta.Metric = 'SettledMs: last observed RGB/geometry change confirmed by 250ms of valid quiet samples; null if unconfirmed. LastChangeMs retains the last observed change. Observation extends only if quiet has not been confirmed.'
    $meta.ReadyMetric = 'ReadyMs aligns the application startup log to activation-clock start using UTC; ProcessReadyMs is measured relative to process start. ExternalOpenMs and ExternalReuseMs are activation log events, not presentation timestamps.'
    $meta.PassiveFrames = 'RgbPixels and RgbBounds: changed pixels and inclusive bounds in the 240x160 sample, compared with the previous valid frame; DarkPercent and CenterDarkPercent: RGB channels <=16. Thumbnails saved after capture. Occlusion/foreground failures record blocker class, handles, PID and cursor location.'
    $meta.CpuScope = 'Fresh process and live descendants at end of passive observation; duration may vary, not comparable to ordinary benchmark CPU'
}

function Save-Results {
    $summary = @(foreach ($g in ($rows | Where-Object { $_.Trial -gt 0 -and $_.Status -eq 'OK' } | Group-Object Case,Mode)) {
        if ($g.Count -ne 3) { continue }
        $m = $g.Group[0]
        $item = [ordered]@{ Case=$m.Case; Mode=$m.Mode; Runs=3; SettledMs=(Get-CompleteMedian $g.Group SettledMs); WindowMs=(Get-CompleteMedian $g.Group WindowMs); CpuMs=(Get-CompleteMedian $g.Group CpuMs); WorkingSetMiB=(Get-CompleteMedian $g.Group WorkingSetMiB) }
        if ($PassiveStartup) {
            $item.PassiveLaunch=$PassiveLaunch
            $item.ReadyMs=Get-CompleteMedian $g.Group ReadyMs
            $item.ProcessReadyMs=Get-CompleteMedian $g.Group ProcessReadyMs
            $item.LastChangeMs=Get-CompleteMedian $g.Group LastChangeMs
            $item.SettledConfirmed=@($g.Group | Where-Object PassiveStable).Count
            $item.ExternalOpenMs=Get-CompleteMedian $g.Group ExternalOpenMs
            $item.ExternalReuseMs=Get-CompleteMedian $g.Group ExternalReuseMs
        }
        [pscustomobject]$item
    })
    $rows | Export-Csv (Join-Path $root 'runs.csv') -Encoding utf8
    $summary | Export-Csv (Join-Path $root 'summary.csv') -Encoding utf8
    @{ Environment=$meta; Runs=$rows.ToArray(); Summary=$summary } | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $root 'results.json') -Encoding utf8
}
function New-Fixture([string]$case) {
    $count = switch ($case) { Start {0} Files1k {1000} Files10k {10000} Files100k {100000} Images {2000} }
    $leaf = switch ($case) { Start {'rf-bench empty'} Files1k {'rf-bench 1000'} Files10k {'rf-bench 10000'} Files100k {'rf-bench 100000'} Images {'rf-bench images'} }
    $dir = Join-Path $fixtures $leaf
    [void][IO.Directory]::CreateDirectory($dir)
    $ext = @('txt','pdf','docx','zip','mp3','rs','md','json','csv','log')
    $body = [byte[]]::new(600); [Array]::Fill[byte]($body, [byte]120)
    Write-Host "Preparing $case ($count items)..."
    for ($i=0; $i -lt $count; $i++) {
        if ($case -eq 'Images') { [DirTrailGuiSpeed]::MakeImage([IO.Path]::Combine($dir, ('picture {0:D4}.png' -f $i)), $i) }
        else { $bytes = [byte[]]::new(($i*37)%600); [Array]::Copy($body,$bytes,$bytes.Length); [IO.File]::WriteAllBytes([IO.Path]::Combine($dir, ('file {0:D6}.{1}' -f $i,$ext[$i%10])), $bytes) }
        if (($case -eq 'Images' -and ($i+1)%500 -eq 0) -or ($i+1)%10000 -eq 0) { Write-Host "  $($i+1)/$count" }
    }
    if ($count -gt 0) { $marker=Join-Path $dir '.rf-bench-done'; [IO.File]::WriteAllBytes($marker,[byte[]]::new(0)); [IO.File]::SetAttributes($marker,[IO.FileAttributes]::Hidden) }
    $dir
}
function Confirm-Tab([IntPtr]$handle,[string]$folder) {
    # UIA only after the measured interval. Verify the visible selected tab, not a hidden tab.
    $window = [Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'Pane.Left.PaneTabs')
    $tabs = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    if (!$tabs) { throw 'Cannot verify the left tab bar.' }
    $tabCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::TabItem)
    foreach ($item in $tabs.FindAll([Windows.Automation.TreeScope]::Descendants,$tabCondition)) {
        $pattern = $null
        if ($item.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern) -and $pattern.Current.IsSelected -and $item.Current.Name -eq [IO.Path]::GetFileName($folder)) { return }
    }
    throw "Expected selected tab not verified: $folder"
}
function Wait-Hidden([Diagnostics.Process]$process,[IntPtr]$hwnd,[bool]$background) {
    if (![DirTrailGuiSpeed]::Close($hwnd,$process.Id)) { throw 'Could not close the owned window.' }
    if (!$background) { if (!$process.WaitForExit(10000)) { throw 'Fresh instance did not exit.' }; return }
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt 10000) {
        if ($process.HasExited) { throw 'Background instance exited rather than hiding.' }
        if (![DirTrailGuiSpeed]::IsWindowVisible($hwnd)) { return }
        Start-Sleep -Milliseconds 20
    }
    throw 'Background window did not hide.'
}
function Stop-Owned([Diagnostics.Process]$process) {
    if (!$process) { return }
    # Process object holds the original process identity; never terminate by name or a recycled PID.
    if (!$process.HasExited) { $process.Kill(); if (!$process.WaitForExit(10000)) { throw 'Owned test instance did not terminate.' } }
    $process.Dispose()
}

$cursorParking = $null
Write-Host "Results: $root"
try {
    Save-Results
    $paths = @{}; foreach ($case in ($Cases | Select-Object -Unique)) { $paths[$case] = New-Fixture $case }
    $empty = Join-Path $fixtures 'empty-other-pane'; [void][IO.Directory]::CreateDirectory($empty)
    $modes = if ($Mode -eq 'Both') { @('Fresh','Background') } else { @($Mode) }
    foreach ($case in ($Cases | Select-Object -Unique)) {
        foreach ($kind in $modes) {
            $profile = Join-Path $root "profile-$case-$kind"; [void][IO.Directory]::CreateDirectory($profile)
            $background = $kind -eq 'Background'; $process = $null
            @{
                DualPane=$false; PreviewVisible=$false; RestoreSession=$false; RestoreWindow=$false;
                LeaveAppRunning=$background; LeftStart=$paths[$case]; RightStart=$empty;
                RecordHistory=$false; ZoxideEnabled=$false; ExplorerTakeoverEnabled=$false; FileDialogAutoShowEnabled=$false; DetailedLogging=$false
            } | ConvertTo-Json | Set-Content (Join-Path $profile 'settings.json') -Encoding utf8
            try {
                for ($trial=0; $trial -le 3; $trial++) {
                    $row = [ordered]@{ Case=$case; Mode=$kind; Trial=$trial; Status='Failed'; Error=''; Shared=$background -and $trial -gt 0;
                        Pid=$null; WindowMs=$null; SettledMs=$null; CaptureEndMs=$null; CpuMs=$null; WorkingSetMiB=$null; PeakWorkingSetMiB=$null; ProcessCount=$null;
                        Width=$null; Height=$null; Samples=$null; CaptureFailures=$null; TimedOut=$false; Changes=$null }
                    if ($PassiveStartup) {
                        $row.PassiveLaunch=$PassiveLaunch; $row.ReadyMs=$null; $row.ProcessReadyMs=$null
                        $row.ExternalOpenMs=$null; $row.ExternalReuseMs=$null; $row.LastChangeMs=$null; $row.PassiveStable=$false
                    }
                    try {
                        if (!$process -or !$background) {
                            if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) { throw 'Unexpected DirTrail process before fresh activation.' }
                        }
                        if ($PassiveStartup -and $null -eq $cursorParking) {
                            $cursorParking = [DirTrailGuiSpeed]::ParkPassiveCursor()
                            $meta.CursorParking = [ordered]@{
                                OriginalX=$cursorParking[0]; OriginalY=$cursorParking[1]
                                ParkedX=$cursorParking[2]; ParkedY=$cursorParking[3]
                            }
                        }
                        $folderArgument = if ($PassiveStartup -and $PassiveLaunch -eq 'Profile') { '' } else { $paths[$case] }
                        $launchUtc=[DateTimeOffset]::UtcNow
                        $clock=[Diagnostics.Stopwatch]::StartNew()
                        $launched=[DirTrailGuiSpeed]::Launch($appId,$folderArgument,$profile)
                        if (!$row.Shared) {
                            $process=[Diagnostics.Process]::GetProcessById($launched)
                            if ($process.ProcessName -ne 'DirTrail') { $process=$null; throw 'Package activation returned an unexpected process.' }
                            $null=$process.SafeHandle
                            $owned.Add($process.Id,$process)
                        } elseif ($launched -ne $process.Id) {
                            # A redirected activation may briefly launch another process. It must exit;
                            # retain its identity for cleanup if it unexpectedly survives the run.
                            $sender=Get-Process -Id $launched -ErrorAction SilentlyContinue
                            if ($sender -and $sender.ProcessName -eq 'DirTrail' -and !$owned.ContainsKey($sender.Id)) {
                                try { $null=$sender.SafeHandle; $owned.Add($sender.Id,$sender) }
                                catch { if (!$sender.HasExited) { throw } }
                            }
                        }
                        $row.Pid=$process.Id
                        if ($PassiveStartup) {
                            $reading=[DirTrailGuiSpeed]::ObservePassive($process.Id,$clock,(Join-Path $root "passive-$trial"),$PassiveObservationMs)
                            $reading.PassiveFrames | Export-Csv (Join-Path $root "passive-$trial.csv") -NoTypeInformation -Encoding utf8
                        } else {
                            $reading=[DirTrailGuiSpeed]::Measure($process.Id,$clock,$row.Shared,[bool]$FrameDiagnostics)
                        }
                        if ($FrameDiagnostics) {
                            $reading.Frames | Export-Csv (Join-Path $root "frames-$case-$kind-$trial.csv") -NoTypeInformation -Encoding utf8
                        }
                        $row.WindowMs=[math]::Round($reading.WindowMs,3); $row.SettledMs=[math]::Round($reading.SettledMs,3)
                        if ($PassiveStartup) {
                            $row.LastChangeMs=$row.SettledMs; $row.PassiveStable=$reading.PassiveStable
                            if (!$row.PassiveStable) { $row.SettledMs=$null }
                        }
                        $row.CaptureEndMs=[math]::Round($reading.CaptureEndMs,3); $row.CpuMs=[math]::Round($reading.CpuMs,3)
                        $row.WorkingSetMiB=[math]::Round($reading.Ram/1MB,2); $row.ProcessCount=$reading.Processes
                        if (!$row.Shared) { $row.PeakWorkingSetMiB=[math]::Round($reading.PeakRam/1MB,2) }
                        $row.Width=$reading.Width; $row.Height=$reading.Height; $row.Samples=$reading.Samples
                        $row.CaptureFailures=$reading.CaptureFailures; $row.Changes=$reading.Changes; $row.TimedOut=$reading.TimedOut
                        if ($PassiveStartup -and ($reading.Samples -eq 0 -or $reading.PassiveFrames[-1].Status -ne 'Captured')) { throw 'No valid final passive sample. Keep the test window in the foreground without overlapping windows or input.' }
                        if ($reading.TimedOut) { throw 'Capture did not stabilize within 45 seconds.' }
                        if (!(Get-ChildItem (Join-Path $profile 'Logs') -Filter "DirTrail-*-p$($process.Id)*.log*" -File -ErrorAction SilentlyContinue)) { throw 'Isolated profile log was not verified.' }
                        Confirm-Tab $reading.Window $paths[$case]
                        Wait-Hidden $process $reading.Window $background
                        if ($PassiveStartup) {
                            $logFiles = @(Get-ChildItem (Join-Path $profile 'Logs') -Filter "DirTrail-*-p$($process.Id)*.log*" -File)
                            $timing=Read-StartupTiming $logFiles $launchUtc
                            foreach ($property in 'ReadyMs','ProcessReadyMs','ExternalOpenMs','ExternalReuseMs') { $row[$property]=$timing.$property }
                            if ($PassiveLaunch -eq 'Profile' -and $null -ne $row.ExternalOpenMs) { throw 'Profile startup unexpectedly processed an external open request.' }
                            if ($PassiveLaunch -eq 'External' -and $null -eq $row.ExternalReuseMs) { throw 'External startup request did not verify reuse of the selected tab.' }
                            if ($row.ReadyMs -gt $row.CaptureEndMs) { $row.PassiveStable=$false; $row.SettledMs=$null }
                        }
                        $row.Status='OK'
                        if (!$background) { [void]$owned.Remove($process.Id); $process.Dispose(); $process=$null }
                    } catch { $row.Error=$_.Exception.Message; throw }
                    finally {
                        $rows.Add([pscustomobject]$row); Save-Results
                        if ($PassiveStartup) {
                            $settled = if ($row.PassiveStable) { "$($row.SettledMs) ms" } else { 'unconfirmed' }
                            Write-Host "$case $kind $PassiveLaunch trial $trial`: $($row.Status) ready=$($row.ReadyMs) ms settled=$settled last-change=$($row.LastChangeMs) ms $($row.Error)"
                        }
                        else { Write-Host "$case $kind trial $trial`: $($row.Status) $($row.SettledMs) ms $($row.Error)" }
                    }
                    Start-Sleep -Milliseconds 400
                }
            } finally {
                if ($process -and $owned.ContainsKey($process.Id)) { $id=$process.Id; Stop-Owned $process; [void]$owned.Remove($id) }
            }
        }
    }
    $meta.State='Completed'
} catch { $meta.State='Failed'; $meta.Error=$_.Exception.Message; throw }
finally {
    foreach ($p in @($owned.Values)) { try { Stop-Owned $p } catch { Write-Warning $_.Exception.Message } }
    if ($null -ne $cursorParking) {
        try { $meta.CursorParking.Restored = [DirTrailGuiSpeed]::RestorePassiveCursor($cursorParking) }
        catch { Write-Warning "Could not restore cursor: $($_.Exception.Message)" }
    }
    $meta.Ended=(Get-Date).ToString('o'); Save-Results
    Write-Host "Results: $root"
}
Import-Csv (Join-Path $root 'summary.csv') | Format-Table -AutoSize
