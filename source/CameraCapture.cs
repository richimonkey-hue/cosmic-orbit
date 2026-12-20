// Local, explicitly started DirectShow video capture. Enumeration does not bind/open a camera.
// Microsoft references: selecting-a-capture-device and using-the-sample-grabber (DirectShow).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Threading;

namespace PrintDesk
{
    public sealed class CameraDevice
    {
        public string Name, Id; public int Mode;
        public override string ToString() { return Name ?? "Camera"; }
    }
    public sealed class CameraFrame
    {
        // Independent managed copy. Rows are top-down, BGR24, with Stride bytes per row.
        public byte[] Pixels;
        public int Width, Height, Stride;
        public DateTime TimestampUtc;
    }

    public sealed class CameraCapture : IDisposable
    {
        private static readonly Guid VideoDevices = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
        private static readonly Guid MediaVideo = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid Rgb24 = new Guid("E436EB7D-524F-11CE-9F53-0020AF0BA770");
        private static readonly Guid VideoInfo = new Guid("05589F80-C356-11CE-BF01-00AA0055595A");
        private static readonly Guid CapturePin = new Guid("FB6C4281-0353-11D1-905F-0000C0CC16BA");
        private object graphObject, builderObject, sourceObject, grabberObject, rendererObject;
        private DsGraph graph;
        private DsCaptureBuilder builder;
        private DsSampleGrabber grabber;
        private DsMediaControl control;
        private DsMediaEvent events;
        private Callback callback;
        private DispatcherTimer eventTimer;
        private volatile bool running;
        private bool disposed;
        private int generation, width, height, inputStride;
        private bool bottomUp;
        private int fpsLimit=8;private long lastFrameTick;
        private int frameFault;
        public bool Running { get { return running; } }
        // Frame callbacks run on a capture worker; UI subscribers must use BeginInvoke, never Invoke.
        public event Action<CameraFrame> Frame;
        public event Action<string> Error;

        public static List<CameraDevice> Enumerate()
        {
            var result = new List<CameraDevice>();
            object enumeratorObject = null;
            IEnumMoniker enumerator = null;
            try
            {
                enumeratorObject = Create("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
                Guid category = VideoDevices;
                int hr = ((DsDeviceEnumerator)enumeratorObject).CreateClassEnumerator(ref category, out enumerator, 0);
                if (hr == 1 || enumerator == null) return result;
                Check(hr, "List cameras");
                IMoniker[] next = new IMoniker[1];
                while (enumerator.Next(1, next, IntPtr.Zero) == 0)
                {
                    IMoniker moniker = next[0]; object bagObject = null;
                    try
                    {
                        string id; moniker.GetDisplayName(null, null, out id);
                        if(String.IsNullOrWhiteSpace(id)||result.Exists(d=>d.Id==id)) continue;
                        string name=null;
                        try {
                            Guid iid=typeof(DsPropertyBag).GUID;
                            moniker.BindToStorage(null,null,ref iid,out bagObject);
                            object value;
                            if(((DsPropertyBag)bagObject).Read("FriendlyName",out value,IntPtr.Zero)>=0)name=Convert.ToString(value);
                        }catch(COMException){}catch(InvalidCastException){}catch(UnauthorizedAccessException){}
                        if(String.IsNullOrWhiteSpace(name))name="Windows camera";
                        string label=name;int ordinal=1;
                        while(result.Exists(d=>d.Name==label))label=name+" ("+(++ordinal)+")";
                        result.Add(new CameraDevice{Name=label,Id=id});
                    }
                    catch(COMException){}catch(UnauthorizedAccessException){}
                    finally { Release(bagObject); Release(moniker); next[0] = null; }
                }
            }
            finally { Release(enumerator); Release(enumeratorObject); }
            return result;
        }

        public void Start(CameraDevice device)
        {
            if(device==null)throw new ArgumentNullException("device");
            fpsLimit=device.Mode==1?5:8;try { Open(device,device.Mode); }
            catch(InvalidOperationException e){
                if(device.Mode==3 || e.InnerException is UnauthorizedAccessException || running)throw;
                Open(device,3);
            }
        }
        private void Open(CameraDevice device,int mode)
        {
            if (disposed) throw new ObjectDisposedException("CameraCapture");
            if (device == null || String.IsNullOrWhiteSpace(device.Id)) throw new ArgumentException("Choose a camera first.", "device");
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("Start the camera from the Windows app's UI thread.");
            if (running) throw new InvalidOperationException("The camera is already running.");
            Stop();
            try
            {
                // Binding to the chosen moniker is the first operation which opens the device.
                sourceObject = BindDevice(device.Id);
                graphObject = Create("E436EBB3-524F-11CE-9F53-0020AF0BA770");
                graph = (DsGraph)graphObject; control = (DsMediaControl)graphObject; events = (DsMediaEvent)graphObject;
                builderObject = Create("BF87B6E1-8C27-11D0-B3F0-00AA003761C5");
                builder = (DsCaptureBuilder)builderObject;
                Check(builder.SetFiltergraph(graph), "Create camera graph");
                Check(graph.AddFilter((DsBaseFilter)sourceObject, "Selected camera"), "Add selected camera");
                if(mode!=3) PreferDiagnosticFormat(mode);
                EnableAutomaticLowLightControls();
                grabberObject = Create("C1F400A0-3F08-11D3-9F0B-006008039E37");
                grabber = (DsSampleGrabber)grabberObject;
                Check(graph.AddFilter((DsBaseFilter)grabberObject, "Cosmic Orbit frame capture"), "Add frame capture");
                var wanted = new DsMediaType { MajorType = MediaVideo, SubType = Rgb24, FormatType = VideoInfo };
                Check(grabber.SetMediaType(wanted), "Request RGB camera frames");
                Check(grabber.SetOneShot(false), "Configure camera stream");
                Check(grabber.SetBufferSamples(false), "Configure camera buffering");
                rendererObject = Create("C1F400A4-3F08-11D3-9F0B-006008039E37");
                Check(graph.AddFilter((DsBaseFilter)rendererObject, "Local frame sink"), "Add local frame sink");
                Guid pin = CapturePin, video = MediaVideo;
                Check(builder.RenderStream(ref pin, ref video, sourceObject, (DsBaseFilter)grabberObject, (DsBaseFilter)rendererObject), "Connect camera stream");
                var connected = new DsMediaType();
                try
                {
                    Check(grabber.GetConnectedMediaType(connected), "Read camera format");
                    if (connected.SubType != Rgb24 || connected.FormatType != VideoInfo || connected.FormatPointer == IntPtr.Zero || connected.FormatSize < Marshal.SizeOf(typeof(DsVideoInfo)))
                        throw new InvalidOperationException("The camera did not provide a supported RGB24 video format.");
                    DsVideoInfo format = (DsVideoInfo)Marshal.PtrToStructure(connected.FormatPointer, typeof(DsVideoInfo));
                    width = format.Bitmap.Width;
                    if (format.Bitmap.Height == Int32.MinValue) throw new InvalidOperationException("The camera reported an invalid frame height.");
                    height = Math.Abs(format.Bitmap.Height); bottomUp = format.Bitmap.Height > 0;
                    if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || format.Bitmap.BitCount != 24 || format.Bitmap.Compression != 0)
                        throw new InvalidOperationException("The camera reported an unsupported frame size or pixel format.");
                    inputStride = checked(((width * 3 + 3) / 4) * 4);
                    if (format.Bitmap.ImageSize > inputStride * (long)height && format.Bitmap.ImageSize % height == 0)
                    {
                        int actual = format.Bitmap.ImageSize / height;
                        if (actual >= inputStride && actual <= inputStride + 4096 && actual % 4 == 0) inputStride = actual;
                    }
                    if (inputStride * (long)height > 256L * 1024 * 1024) throw new InvalidOperationException("The camera frame buffer is too large.");
                }
                finally { FreeMediaType(connected); }
                Interlocked.Exchange(ref lastFrameTick, 0); Interlocked.Exchange(ref frameFault, 0);
                int activeGeneration = Interlocked.Increment(ref generation);
                callback = new Callback(this, activeGeneration);
                Check(grabber.SetCallback(callback, 1), "Set camera frame callback");
                running = true;
                Check(control.Run(), "Start camera preview");
                eventTimer = new DispatcherTimer(DispatcherPriority.Background);
                eventTimer.Interval = TimeSpan.FromSeconds(1); eventTimer.Tick += PollEvents; eventTimer.Start();
            }
            catch (UnauthorizedAccessException ex)
            {
                Stop();
                throw new InvalidOperationException("Windows blocked access to this camera. Open Windows Settings > Privacy & security > Camera, check Camera access and Let desktop apps access your camera, then close other camera apps and try again.", ex);
            }
            catch (COMException ex)
            {
                Stop();
                throw new InvalidOperationException("The camera could not be started. Close other camera apps and check Windows camera privacy settings. " + ex.Message, ex);
            }
            catch { Stop(); throw; }
        }

        private void EnableAutomaticLowLightControls()
        {
            // Cameras that expose DirectShow controls handle exposure/gain in hardware.
            // Unsupported controls are normal; the app also has a software low-light assist.
            try
            {
                DsCameraControl camera = sourceObject as DsCameraControl;
                if (camera != null) TryEnableAutomatic(camera, 4); // CameraControl_Exposure
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            try
            {
                DsVideoProcAmp video = sourceObject as DsVideoProcAmp;
                if (video != null) TryEnableAutomatic(video, 9); // VideoProcAmp_Gain
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
        }

        private static void TryEnableAutomatic(DsCameraControl control, int property)
        {
            int minimum, maximum, step, defaultValue, capabilities;
            if (control.GetRange(property, out minimum, out maximum, out step, out defaultValue, out capabilities) >= 0 &&
                (capabilities & 1) != 0) control.Set(property, defaultValue, 1); // CameraControl_Flags_Auto
        }

        private static void TryEnableAutomatic(DsVideoProcAmp control, int property)
        {
            int minimum, maximum, step, defaultValue, capabilities;
            if (control.GetRange(property, out minimum, out maximum, out step, out defaultValue, out capabilities) >= 0 &&
                (capabilities & 1) != 0) control.Set(property, defaultValue, 1); // VideoProcAmp_Flags_Auto
        }

        // Prefer the clearest moderate stream advertised by the camera; a native
        // higher-resolution default remains intact when no compatible mode is listed.
        private void PreferDiagnosticFormat(int mode)
        {
            object configuration = null;
            try
            {
                Guid pin = CapturePin, video = MediaVideo, iid = typeof(DsStreamConfig).GUID;
                if (builder.FindInterface(ref pin, ref video, (DsBaseFilter)sourceObject, ref iid, out configuration) < 0 || configuration == null) return;
                DsStreamConfig config = (DsStreamConfig)configuration;
                int count, bytes;
                if (config.GetNumberOfCapabilities(out count, out bytes) < 0 || count < 1 || count > 512 || bytes < 1 || bytes > 4096) return;
                IntPtr capabilities = Marshal.AllocCoTaskMem(bytes);
                try
                {
                    long bestPixels = -1; int bestIndex = -1;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr pointer = IntPtr.Zero; DsMediaType type = null;
                        try
                        {
                            if (config.GetStreamCaps(i, out pointer, capabilities) < 0 || pointer == IntPtr.Zero) continue;
                            type = (DsMediaType)Marshal.PtrToStructure(pointer, typeof(DsMediaType));
                            if (type.FormatType != VideoInfo || type.FormatPointer == IntPtr.Zero || type.FormatSize < Marshal.SizeOf(typeof(DsVideoInfo))) continue;
                            DsVideoInfo format = (DsVideoInfo)Marshal.PtrToStructure(type.FormatPointer, typeof(DsVideoInfo));
                            if (format.Bitmap.Height == Int32.MinValue) continue;
                            int w = format.Bitmap.Width, h = Math.Abs(format.Bitmap.Height);
                            if(w<160||h<120||w>(mode==1?640:mode==2?1920:1280)||h>(mode==1?480:mode==2?1080:720))continue;
                            long pixels = (long)w * h;
                            long fps=format.AverageFrameTime>0?10000000L/format.AverageFrameTime:0;
                            pixels=pixels*1000-Math.Min(999,Math.Abs(fps-(mode==1?15:30)));
                            if (pixels > bestPixels) { bestPixels = pixels; bestIndex = i; }
                        }
                        finally { FreeMediaType(type); if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer); }
                        
                    }
                    // Repeated SetFormat calls can restart a USB device each time.
                    // Read capabilities first, then request only the best advertised size.
                    if (bestIndex >= 0)
                    {
                        IntPtr pointer = IntPtr.Zero; DsMediaType selected = null;
                        try
                        {
                            if (config.GetStreamCaps(bestIndex, out pointer, capabilities) >= 0 && pointer != IntPtr.Zero)
                            {
                                selected = (DsMediaType)Marshal.PtrToStructure(pointer, typeof(DsMediaType));
                                config.SetFormat(selected); // Failure leaves the device's default format in place.
                            }
                        }
                        finally { FreeMediaType(selected); if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer); }
                    }
                }
                finally { Marshal.FreeCoTaskMem(capabilities); }
            }
            catch (COMException) { /* The device's default format is the fallback. */ }
            finally { Release(configuration); }
        }

        private static object BindDevice(string selectedId)
        {
            object enumeratorObject = null; IEnumMoniker enumerator = null;
            try
            {
                enumeratorObject = Create("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
                Guid category = VideoDevices;
                int hr = ((DsDeviceEnumerator)enumeratorObject).CreateClassEnumerator(ref category, out enumerator, 0);
                if (hr == 1 || enumerator == null) throw new InvalidOperationException("No webcam is available. Connect it, then refresh the camera list.");
                Check(hr, "Find selected camera"); IMoniker[] next = new IMoniker[1];
                while (enumerator.Next(1, next, IntPtr.Zero) == 0)
                {
                    IMoniker moniker = next[0];
                    try
                    {
                        string id; try{moniker.GetDisplayName(null,null,out id);}catch(COMException){continue;}catch(UnauthorizedAccessException){continue;}
                        if (String.Equals(id, selectedId, StringComparison.Ordinal))
                        {
                            Guid iid = typeof(DsBaseFilter).GUID; object source;
                            moniker.BindToObject(null, null, ref iid, out source); return source;
                        }
                    }
                    finally { Release(moniker); next[0] = null; }
                }
                throw new InvalidOperationException("That webcam is no longer available. Refresh the camera list and choose it again.");
            }
            finally { Release(enumerator); Release(enumeratorObject); }
        }

        private void Receive(int frameGeneration, IntPtr buffer, int bytes)
        {
            if (!running || frameGeneration != generation || Volatile.Read(ref frameFault) != 0) return;
            long now = Stopwatch.GetTimestamp(), previous = Interlocked.Read(ref lastFrameTick);
            if (now - previous < Stopwatch.Frequency / fpsLimit || Interlocked.CompareExchange(ref lastFrameTick, now, previous) != previous) return;
            try
            {
                CameraFrame frame = CopyFrame(buffer, bytes, width, height, inputStride, bottomUp);
                Action<CameraFrame> handler = Frame;
                if (handler != null) handler(frame);
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref frameFault, 1) == 0) RaiseError("Camera frame delivery stopped: " + ex.Message);
            }
        }

        internal static CameraFrame CopyFrame(IntPtr buffer, int bytes, int w, int h, int sourceStride, bool isBottomUp)
        {
            if (buffer == IntPtr.Zero || w < 1 || h < 1 || w > 8192 || h > 8192 || sourceStride < w * 3 || sourceStride > 32768)
                throw new InvalidOperationException("The camera supplied an invalid image buffer.");
            int rowBytes = checked(w * 3), outputStride = checked(((rowBytes + 3) / 4) * 4);
            long required = (long)sourceStride * (h - 1) + rowBytes;
            if (bytes < required || (long)outputStride * h > 256L * 1024 * 1024)
                throw new InvalidOperationException("The camera supplied an incomplete image frame.");
            byte[] pixels = new byte[checked(outputStride * h)];
            for (int row = 0; row < h; row++)
            {
                int sourceRow = isBottomUp ? h - 1 - row : row;
                Marshal.Copy(IntPtr.Add(buffer, checked(sourceRow * sourceStride)), pixels, row * outputStride, rowBytes);
            }
            return new CameraFrame { Pixels = pixels, Width = w, Height = h, Stride = outputStride, TimestampUtc = DateTime.UtcNow };
        }

        private void PollEvents(object sender, EventArgs args)
        {
            if (!running || events == null) return;
            if (Volatile.Read(ref frameFault) != 0) { Stop(); return; }
            for (int i = 0; i < 32; i++)
            {
                int code; IntPtr first, second;
                int result = events.GetEvent(out code, out first, out second, 0);
                if (result < 0) break;
                string reason = null;
                try
                {
                    if (code == 3 || code == 0x1f || code == 1)
                        reason = code == 0x1f ? "The camera was disconnected." : "The camera stream stopped. Close other camera apps, then try starting it again.";
                }
                finally { events.FreeEventParams(code, first, second); }
                if (reason != null) { Stop(); RaiseError(reason); return; }
            }
        }
        private void RaiseError(string message) { try { Action<string> h = Error; if (h != null) h(message); } catch { } }
        public void Stop()
        {
            running = false; Interlocked.Increment(ref generation);
            if (eventTimer != null) { eventTimer.Stop(); eventTimer.Tick -= PollEvents; eventTimer = null; }
            try { if (control != null) control.Stop(); } catch (COMException) { }
            try { if (grabber != null) grabber.SetCallback(null, 1); } catch (COMException) { }
            control = null; events = null; grabber = null; graph = null; builder = null;
            Release(builderObject); builderObject = null;
            Release(graphObject); graphObject = null;
            Release(sourceObject); sourceObject = null;
            Release(grabberObject); grabberObject = null;
            Release(rendererObject); rendererObject = null; callback = null;
        }
        public void Dispose() { if (disposed) return; Stop(); disposed = true; }
        private static object Create(string clsid) { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true)); }
        private static void Check(int result, string operation) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
        private static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
        private static void FreeMediaType(DsMediaType type)
        {
            if (type == null) return;
            if (type.FormatPointer != IntPtr.Zero) { Marshal.FreeCoTaskMem(type.FormatPointer); type.FormatPointer = IntPtr.Zero; type.FormatSize = 0; }
            if (type.Unknown != IntPtr.Zero) { Marshal.Release(type.Unknown); type.Unknown = IntPtr.Zero; }
        }
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class Callback : DsGrabberCallback
        {
            private readonly CameraCapture owner; private readonly int generation;
            public Callback(CameraCapture owner, int generation) { this.owner = owner; this.generation = generation; }
            public int SampleCB(double time, IntPtr sample) { return 0; }
            public int BufferCB(double time, IntPtr buffer, int length) { owner.Receive(generation, buffer, length); return 0; }
        }
    }

    [StructLayout(LayoutKind.Sequential)] internal sealed class DsMediaType
    {
        public Guid MajorType, SubType;
        [MarshalAs(UnmanagedType.Bool)] public bool FixedSizeSamples;
        [MarshalAs(UnmanagedType.Bool)] public bool TemporalCompression;
        public int SampleSize;
        public Guid FormatType;
        public IntPtr Unknown;
        public int FormatSize;
        public IntPtr FormatPointer;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct DsRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct DsBitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct DsVideoInfo
    {
        public DsRect Source, Target;
        public int BitRate, BitErrorRate;
        public long AverageFrameTime;
        public DsBitmapInfo Bitmap;
    }
    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsDeviceEnumerator
    {
        [PreserveSig] int CreateClassEnumerator([In] ref Guid category, out IEnumMoniker enumerator, int flags);
    }
    [ComImport, Guid("C6E13370-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsCameraControl
    {
        [PreserveSig] int GetRange(int property, out int minimum, out int maximum, out int step, out int defaultValue, out int capabilities);
        [PreserveSig] int Set(int property, int value, int flags);
        [PreserveSig] int Get(int property, out int value, out int flags);
    }
    [ComImport, Guid("C6E13360-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsVideoProcAmp
    {
        [PreserveSig] int GetRange(int property, out int minimum, out int maximum, out int step, out int defaultValue, out int capabilities);
        [PreserveSig] int Set(int property, int value, int flags);
        [PreserveSig] int Get(int property, out int value, out int flags);
    }
    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsPropertyBag
    {
        [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] out object value, IntPtr errorLog);
        [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
    }
    // IBaseFilter is used only as an opaque interface pointer; none of its vtable methods are called.
    [ComImport, Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsBaseFilter { }
    [ComImport, Guid("56A868A9-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsGraph
    {
        [PreserveSig] int AddFilter(DsBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int RemoveFilter(DsBaseFilter filter);
        [PreserveSig] int EnumFilters(out IntPtr filters);
        [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string name, out DsBaseFilter filter);
        [PreserveSig] int ConnectDirect(IntPtr outputPin, IntPtr inputPin, IntPtr mediaType);
        [PreserveSig] int Reconnect(IntPtr pin);
        [PreserveSig] int Disconnect(IntPtr pin);
        [PreserveSig] int SetDefaultSyncSource();
        [PreserveSig] int Connect(IntPtr outputPin, IntPtr inputPin);
        [PreserveSig] int Render(IntPtr pin);
        [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.LPWStr)] string playlist);
        [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.LPWStr)] string name, out DsBaseFilter filter);
        [PreserveSig] int SetLogFile(IntPtr file);
        [PreserveSig] int Abort();
        [PreserveSig] int ShouldOperationContinue();
    }
    [ComImport, Guid("93E5A4E0-2D50-11D2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsCaptureBuilder
    {
        [PreserveSig] int SetFiltergraph(DsGraph graph);
        [PreserveSig] int GetFiltergraph(out DsGraph graph);
        [PreserveSig] int SetOutputFileName([In] ref Guid type, [MarshalAs(UnmanagedType.LPWStr)] string file, out DsBaseFilter renderer, out IntPtr sink);
        [PreserveSig] int FindInterface([In] ref Guid category, [In] ref Guid type, DsBaseFilter source, [In] ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int RenderStream([In] ref Guid category, [In] ref Guid type, [MarshalAs(UnmanagedType.IUnknown)] object source, DsBaseFilter compressor, DsBaseFilter renderer);
        [PreserveSig] int ControlStream([In] ref Guid category, [In] ref Guid type, DsBaseFilter filter, IntPtr start, IntPtr stop, short startCookie, short stopCookie);
        [PreserveSig] int AllocCapFile([MarshalAs(UnmanagedType.LPWStr)] string file, long size);
        [PreserveSig] int CopyCaptureFile([MarshalAs(UnmanagedType.LPWStr)] string oldFile, [MarshalAs(UnmanagedType.LPWStr)] string newFile, int allowEscape, IntPtr callback);
        [PreserveSig] int FindPin([MarshalAs(UnmanagedType.IUnknown)] object source, int direction, [In] ref Guid category, [In] ref Guid type, [MarshalAs(UnmanagedType.Bool)] bool unconnected, int index, out IntPtr pin);
    }
    [ComImport, Guid("6B652FFF-11FE-4FCE-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsSampleGrabber
    {
        [PreserveSig] int SetOneShot([MarshalAs(UnmanagedType.Bool)] bool oneShot);
        [PreserveSig] int SetMediaType([In] DsMediaType type);
        [PreserveSig] int GetConnectedMediaType([Out] DsMediaType type);
        [PreserveSig] int SetBufferSamples([MarshalAs(UnmanagedType.Bool)] bool buffer);
        [PreserveSig] int GetCurrentBuffer(ref int bytes, IntPtr buffer);
        [PreserveSig] int GetCurrentSample(out IntPtr sample);
        [PreserveSig] int SetCallback(DsGrabberCallback callback, int method);
    }
    [ComImport, Guid("0579154A-2B53-4994-B0D0-E773148EFF85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsGrabberCallback
    {
        [PreserveSig] int SampleCB(double time, IntPtr sample);
        [PreserveSig] int BufferCB(double time, IntPtr buffer, int length);
    }
    [ComImport, Guid("C6E13340-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface DsStreamConfig
    {
        [PreserveSig] int SetFormat([In] DsMediaType mediaType);
        [PreserveSig] int GetFormat(out IntPtr mediaType);
        [PreserveSig] int GetNumberOfCapabilities(out int count, out int bytes);
        [PreserveSig] int GetStreamCaps(int index, out IntPtr mediaType, IntPtr capabilities);
    }
    [ComImport, Guid("56A868B1-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    internal interface DsMediaControl
    {
        [PreserveSig] int Run();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int GetState(int timeout, out int state);
        [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.BStr)] string file);
        [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.BStr)] string file, [MarshalAs(UnmanagedType.IDispatch)] out object filter);
        [PreserveSig] int GetFilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object collection);
        [PreserveSig] int GetRegisteredFilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object collection);
        [PreserveSig] int StopWhenReady();
    }
    [ComImport, Guid("56A868B6-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    internal interface DsMediaEvent
    {
        [PreserveSig] int GetEventHandle(out IntPtr handle);
        [PreserveSig] int GetEvent(out int code, out IntPtr first, out IntPtr second, int timeout);
        [PreserveSig] int WaitForCompletion(int timeout, out int code);
        [PreserveSig] int CancelDefaultHandling(int code);
        [PreserveSig] int RestoreDefaultHandling(int code);
        [PreserveSig] int FreeEventParams(int code, IntPtr first, IntPtr second);
    }
}