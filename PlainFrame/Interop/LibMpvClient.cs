using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PlainFrame.Models;

namespace PlainFrame.Interop;

/// <summary>
/// Full-featured in-process P/Invoke wrapper for libmpv-2.dll rendering natively into a Win32 HWND via --wid
/// (--vo=gpu-next --gpu-context=d3d11, zero copy, full HDR/10-bit/hwdec).
/// </summary>
public sealed class LibMpvClient : IDisposable
{
    private const string Dll = "libmpv-2.dll";

    private const int MPV_FORMAT_NONE = 0;
    private const int MPV_FORMAT_STRING = 1;
    private const int MPV_FORMAT_FLAG = 3;
    private const int MPV_FORMAT_INT64 = 4;
    private const int MPV_FORMAT_DOUBLE = 5;

    private const int MPV_EVENT_NONE = 0;
    private const int MPV_EVENT_SHUTDOWN = 1;
    private const int MPV_EVENT_FILE_LOADED = 8;
    private const int MPV_EVENT_VIDEO_RECONFIG = 17;
    private const int MPV_EVENT_PLAYBACK_RESTART = 21;
    private const int MPV_EVENT_PROPERTY_CHANGE = 22;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_create();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(IntPtr ctx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_free(IntPtr data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref long data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref int data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref long data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref double data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out int data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out long data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out double data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(IntPtr ctx, ulong userdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command_async(IntPtr ctx, ulong replyUserdata, IntPtr[] args);

    private readonly object _lock = new();
    private IntPtr _ctx;
    private Thread? _eventThread;
    private volatile bool _running;
    private int _lastCompW = -1;
    private int _lastCompH = -1;

    public bool IsInitialized => _ctx != IntPtr.Zero;

    public event Action? FileLoaded;
    public event Action? VideoReconfig;
    public event Action? PlaybackRestart;
    public event Action<bool>? PauseChanged;
    public event Action<bool>? SeekingChanged;
    public event Action<double>? TimePosChanged;
    public event Action<double>? DurationChanged;
    public event Action<double>? VolumeChanged;
    public event Action<bool>? MuteChanged;
    public event Action<double>? SpeedChanged;
    public event Action<bool>? EofReachedChanged;
    public event Action<double>? VideoAspectChanged;
    public event Action<double>? VideoOutAspectChanged;
    public event Action<long>? VideoWidthChanged;
    public event Action<long>? VideoHeightChanged;
    public event Action? TrackListChanged;
    public event Action<int?>? AidChanged;
    public event Action<int?>? SidChanged;
    public event Action<double>? AudioDelayChanged;
    public event Action<double>? SubDelayChanged;
    public event Action<double>? SubPosChanged;
    public event Action<double>? SubScaleChanged;
    public event Action<double>? FpsChanged;
    public event Action<long>? FrameCountChanged;
    public event Action<long>? FrameNumberChanged;
    public event Action<IntPtr>? SwapChainChanged;

    public void InitializeMainComposition(int initWidth, int initHeight, string hwdec = "auto", int volume = 100, bool mute = false)
    {
        lock (_lock)
        {
            if (_ctx != IntPtr.Zero) return;
            _ctx = mpv_create();
            if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");

            SetOpt("config", "no");
            SetOpt("idle", "yes");
            SetOpt("keep-open", "yes");
            SetOpt("osc", "no");
            SetOpt("osd-bar", "no");
            SetOpt("osd-level", "0");
            SetOpt("vo", "gpu-next");
            SetOpt("gpu-context", "d3d11");
            int cw = Math.Max(64, initWidth);
            int ch = Math.Max(64, initHeight);
            _lastCompW = cw;
            _lastCompH = ch;
            SetOpt("d3d11-output-mode", "composition");
            SetOpt("d3d11-composition-size", $"{cw}x{ch}");
            SetOpt("force-window", "yes");
            SetOpt("hwdec", hwdec);
            SetOpt("force-seekable", "yes");
            SetOpt("demuxer-lavf-buffersize", "131072");
            SetOpt("sub-auto", "fuzzy");
            SetOpt("sub-font", "Microsoft YaHei UI");
            SetOpt("sub-border-size", "1.2");
            SetOpt("sub-border-color", "#73000000");
            SetOpt("sub-shadow-offset", "1.6");
            SetOpt("sub-shadow-color", "#9A000000");
            SetOpt("volume-max", "100");
            SetOpt("volume", Math.Clamp(volume, 0, 100).ToString(CultureInfo.InvariantCulture));
            SetOpt("mute", mute ? "yes" : "no");
            SetOpt("video-margin-ratio-top", "0");
            SetOpt("video-margin-ratio-bottom", "0");
            SetOpt("input-cursor", "no");
            SetOpt("input-default-bindings", "no");
            SetOpt("input-vo-keyboard", "no");

            int err = mpv_initialize(_ctx);
            if (err < 0)
            {
                mpv_terminate_destroy(_ctx);
                _ctx = IntPtr.Zero;
                throw new InvalidOperationException($"mpv_initialize failed ({err})");
            }

            mpv_observe_property(_ctx, 1, "pause", MPV_FORMAT_FLAG);
            mpv_observe_property(_ctx, 2, "seeking", MPV_FORMAT_FLAG);
            mpv_observe_property(_ctx, 3, "time-pos", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 4, "duration", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 5, "volume", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 6, "mute", MPV_FORMAT_FLAG);
            mpv_observe_property(_ctx, 7, "speed", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 8, "eof-reached", MPV_FORMAT_FLAG);
            mpv_observe_property(_ctx, 9, "video-params/aspect", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 10, "video-out-params/aspect", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 11, "video-params/w", MPV_FORMAT_INT64);
            mpv_observe_property(_ctx, 12, "video-params/h", MPV_FORMAT_INT64);
            mpv_observe_property(_ctx, 13, "track-list", MPV_FORMAT_NONE);
            mpv_observe_property(_ctx, 14, "aid", MPV_FORMAT_STRING);
            mpv_observe_property(_ctx, 15, "sid", MPV_FORMAT_STRING);
            mpv_observe_property(_ctx, 16, "audio-delay", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 17, "sub-delay", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 18, "sub-pos", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 19, "sub-scale", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 20, "container-fps", MPV_FORMAT_DOUBLE);
            mpv_observe_property(_ctx, 21, "estimated-frame-count", MPV_FORMAT_INT64);
            mpv_observe_property(_ctx, 22, "estimated-frame-number", MPV_FORMAT_INT64);
            mpv_observe_property(_ctx, 23, "display-swapchain", MPV_FORMAT_INT64);

            StartEventLoop("libmpv-main");

            if (GetPropertyLong("display-swapchain") is long initialSc && initialSc != 0)
            {
                SwapChainChanged?.Invoke(new IntPtr(initialSc));
            }
        }
    }

    public void SetCompositionSize(int width, int height)
    {
        int w = Math.Max(64, width);
        int h = Math.Max(64, height);
        if (w == _lastCompW && h == _lastCompH) return;
        _lastCompW = w;
        _lastCompH = h;
        CommandAsync("set", "d3d11-composition-size", $"{w}x{h}");
    }

    public void InitializeThumbnail(IntPtr thumbHwnd, double bottomMarginRatio)
    {
        lock (_lock)
        {
            if (_ctx != IntPtr.Zero) return;
            _ctx = mpv_create();
            if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create (thumb) failed");

            long wid = thumbHwnd.ToInt64();
            mpv_set_option(_ctx, "wid", MPV_FORMAT_INT64, ref wid);
            SetOpt("config", "no");
            SetOpt("idle", "yes");
            SetOpt("keep-open", "yes");
            SetOpt("osc", "no");
            SetOpt("osd-bar", "no");
            SetOpt("vo", "gpu-next");
            SetOpt("gpu-context", "d3d11");
            SetOpt("hwdec", "auto");
            SetOpt("ao", "null");
            SetOpt("volume", "0");
            SetOpt("pause", "yes");
            SetOpt("aid", "no");
            SetOpt("sid", "no");
            SetOpt("sub-auto", "no");
            SetOpt("force-seekable", "yes");
            SetOpt("hr-seek", "no");
            SetOpt("cache", "no");
            SetOpt("demuxer-max-bytes", "16MiB");
            SetOpt("demuxer-max-back-bytes", "4MiB");
            SetOpt("demuxer-readahead-secs", "0");
            SetOpt("demuxer-lavf-buffersize", "131072");
            SetOpt("keepaspect-window", "no");
            SetOpt("keepaspect", "yes");
            SetOpt("video-margin-ratio-bottom", bottomMarginRatio.ToString("F4", CultureInfo.InvariantCulture));
            SetOpt("background", "color");
            SetOpt("background-color", "#FF161618");
            SetOpt("osd-level", "1");
            SetOpt("osd-scale-by-window", "no");
            SetOpt("osd-font", "Segoe UI Semibold");
            SetOpt("osd-font-size", "18");
            SetOpt("osd-spacing", "0.5");
            SetOpt("osd-bold", "no");
            SetOpt("osd-color", "#FFE2E2E6");
            SetOpt("osd-outline-size", "0");
            SetOpt("osd-shadow-offset", "0");
            SetOpt("osd-back-color", "#00000000");
            SetOpt("osd-align-x", "center");
            SetOpt("osd-align-y", "bottom");
            SetOpt("osd-margin-y", "5");
            SetOpt("input-cursor", "no");
            SetOpt("input-default-bindings", "no");
            SetOpt("input-vo-keyboard", "no");

            int err = mpv_initialize(_ctx);
            if (err < 0)
            {
                mpv_terminate_destroy(_ctx);
                _ctx = IntPtr.Zero;
                throw new InvalidOperationException($"mpv_initialize (thumb) failed ({err})");
            }

            StartEventLoop("libmpv-thumb");
        }
    }

    private void StartEventLoop(string threadName)
    {
        _running = true;
        _eventThread = new Thread(EventLoop)
        {
            IsBackground = true,
            Name = threadName
        };
        _eventThread.Start();
    }

    private void SetOpt(string name, string val)
    {
        if (_ctx != IntPtr.Zero) mpv_set_option_string(_ctx, name, val);
    }

    public int Command(params string[] args)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero || args.Length == 0) return -1;
        var ptrs = AllocArgs(args);
        try { return mpv_command(ctx, ptrs); }
        finally { FreeArgs(ptrs, args.Length); }
    }

    public void CommandAsync(params string[] args)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero || args.Length == 0) return;
        var ptrs = AllocArgs(args);
        try { mpv_command_async(ctx, 0, ptrs); }
        finally { FreeArgs(ptrs, args.Length); }
    }

    public void SetPropertyString(string name, string value)
    {
        IntPtr ctx = _ctx;
        if (ctx != IntPtr.Zero) mpv_set_property_string(ctx, name, value);
    }

    public void SetPropertyFlag(string name, bool value)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        int flag = value ? 1 : 0;
        mpv_set_property(ctx, name, MPV_FORMAT_FLAG, ref flag);
    }

    public void SetPropertyDouble(string name, double value)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        mpv_set_property(ctx, name, MPV_FORMAT_DOUBLE, ref value);
    }

    public void SetPropertyLong(string name, long value)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        mpv_set_property(ctx, name, MPV_FORMAT_INT64, ref value);
    }

    public string? GetPropertyString(string name)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return null;
        IntPtr ptr = mpv_get_property_string(ctx, name);
        if (ptr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(ptr); }
        finally { mpv_free(ptr); }
    }

    public double? GetPropertyDouble(string name)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return null;
        return mpv_get_property(ctx, name, MPV_FORMAT_DOUBLE, out double val) >= 0 && double.IsFinite(val) ? val : null;
    }

    public bool? GetPropertyFlag(string name)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return null;
        return mpv_get_property(ctx, name, MPV_FORMAT_FLAG, out int val) >= 0 ? val != 0 : null;
    }

    public long? GetPropertyLong(string name)
    {
        IntPtr ctx = _ctx;
        if (ctx == IntPtr.Zero) return null;
        return mpv_get_property(ctx, name, MPV_FORMAT_INT64, out long val) >= 0 ? val : null;
    }

    public List<TrackInfo> ReadTrackList()
    {
        var list = new List<TrackInfo>();
        long count = GetPropertyLong("track-list/count") ?? 0;
        for (int i = 0; i < count && i < 128; i++)
        {
            string p = $"track-list/{i}/";
            string? type = GetPropertyString(p + "type");
            if (type is not ("audio" or "sub" or "video")) continue;
            long id = GetPropertyLong(p + "id") ?? 0;
            if (id <= 0) continue;

            list.Add(new TrackInfo
            {
                Id = (int)id,
                Type = type,
                Title = GetPropertyString(p + "title"),
                Lang = GetPropertyString(p + "lang"),
                Codec = GetPropertyString(p + "codec"),
                Selected = GetPropertyFlag(p + "selected") ?? false,
                External = GetPropertyFlag(p + "external") ?? false,
                Default = GetPropertyFlag(p + "default") ?? false,
                Channels = GetPropertyLong(p + "demux-channel-count") is long ch ? (int)ch : null
            });
        }
        return list;
    }

    private static IntPtr[] AllocArgs(string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        for (int i = 0; i < args.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(args[i] + "\0");
            ptrs[i] = Marshal.AllocHGlobal(utf8.Length);
            Marshal.Copy(utf8, 0, ptrs[i], utf8.Length);
        }
        ptrs[args.Length] = IntPtr.Zero;
        return ptrs;
    }

    private static void FreeArgs(IntPtr[] ptrs, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
        }
    }

    private void EventLoop()
    {
        while (_running)
        {
            IntPtr ctx = _ctx;
            if (ctx == IntPtr.Zero) break;

            IntPtr evPtr = mpv_wait_event(ctx, 0.2);
            if (evPtr == IntPtr.Zero) continue;

            var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
            switch (ev.EventId)
            {
                case MPV_EVENT_NONE:
                    continue;
                case MPV_EVENT_SHUTDOWN:
                    return;
                case MPV_EVENT_FILE_LOADED:
                    FileLoaded?.Invoke();
                    break;
                case MPV_EVENT_VIDEO_RECONFIG:
                    VideoReconfig?.Invoke();
                    break;
                case MPV_EVENT_PLAYBACK_RESTART:
                    PlaybackRestart?.Invoke();
                    break;
                case MPV_EVENT_PROPERTY_CHANGE when ev.Data != IntPtr.Zero:
                    HandlePropertyEvent(ev.ReplyUserdata, Marshal.PtrToStructure<MpvEventProperty>(ev.Data));
                    break;
            }
        }
    }

    private void HandlePropertyEvent(ulong id, MpvEventProperty prop)
    {
        if (id == 13)
        {
            TrackListChanged?.Invoke();
            return;
        }
        if (prop.Data == IntPtr.Zero)
        {
            if (id == 14) AidChanged?.Invoke(null);
            else if (id == 15) SidChanged?.Invoke(null);
            return;
        }

        switch (id)
        {
            case 1 when prop.Format == MPV_FORMAT_FLAG:
                PauseChanged?.Invoke(Marshal.ReadInt32(prop.Data) != 0);
                break;
            case 2 when prop.Format == MPV_FORMAT_FLAG:
                SeekingChanged?.Invoke(Marshal.ReadInt32(prop.Data) != 0);
                break;
            case 3 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) TimePosChanged?.Invoke(v);
                    break;
                }
            case 4 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v) && v > 0) DurationChanged?.Invoke(v);
                    break;
                }
            case 5 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) VolumeChanged?.Invoke(v);
                    break;
                }
            case 6 when prop.Format == MPV_FORMAT_FLAG:
                MuteChanged?.Invoke(Marshal.ReadInt32(prop.Data) != 0);
                break;
            case 7 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) SpeedChanged?.Invoke(v);
                    break;
                }
            case 8 when prop.Format == MPV_FORMAT_FLAG:
                EofReachedChanged?.Invoke(Marshal.ReadInt32(prop.Data) != 0);
                break;
            case 9 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v) && v > 0) VideoAspectChanged?.Invoke(v);
                    break;
                }
            case 10 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v) && v > 0) VideoOutAspectChanged?.Invoke(v);
                    break;
                }
            case 11 when prop.Format == MPV_FORMAT_INT64:
                VideoWidthChanged?.Invoke(Marshal.ReadInt64(prop.Data));
                break;
            case 12 when prop.Format == MPV_FORMAT_INT64:
                VideoHeightChanged?.Invoke(Marshal.ReadInt64(prop.Data));
                break;
            case 14 when prop.Format == MPV_FORMAT_STRING:
                {
                    string? s = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.Data));
                    AidChanged?.Invoke(int.TryParse(s, out int n) ? n : null);
                    break;
                }
            case 15 when prop.Format == MPV_FORMAT_STRING:
                {
                    string? s = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.Data));
                    SidChanged?.Invoke(int.TryParse(s, out int n) ? n : null);
                    break;
                }
            case 16 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) AudioDelayChanged?.Invoke(v);
                    break;
                }
            case 17 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) SubDelayChanged?.Invoke(v);
                    break;
                }
            case 18 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) SubPosChanged?.Invoke(v);
                    break;
                }
            case 19 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v)) SubScaleChanged?.Invoke(v);
                    break;
                }
            case 20 when prop.Format == MPV_FORMAT_DOUBLE:
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(v) && v > 0) FpsChanged?.Invoke(v);
                    break;
                }
            case 21 when prop.Format == MPV_FORMAT_INT64:
                {
                    long v = Marshal.ReadInt64(prop.Data);
                    if (v > 0) FrameCountChanged?.Invoke(v);
                    break;
                }
            case 22 when prop.Format == MPV_FORMAT_INT64:
                FrameNumberChanged?.Invoke(Marshal.ReadInt64(prop.Data));
                break;
            case 23 when prop.Format == MPV_FORMAT_INT64:
                {
                    long ptr = Marshal.ReadInt64(prop.Data);
                    if (ptr != 0) SwapChainChanged?.Invoke(new IntPtr(ptr));
                    break;
                }
        }
    }

    public void Dispose()
    {
        IntPtr ctx;
        lock (_lock)
        {
            _running = false;
            ctx = _ctx;
            _ctx = IntPtr.Zero;
        }
        if (ctx != IntPtr.Zero)
        {
            mpv_terminate_destroy(ctx);
        }
        _eventThread?.Join(150);
        _eventThread = null;
    }
}
