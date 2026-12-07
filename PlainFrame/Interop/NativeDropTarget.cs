using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace PlainFrame.Interop;

/// <summary>
/// Trim-safe &amp; AOT-safe native OLE IDropTarget registered directly on the top-level Win32 HWND
/// using .NET source-generated COM ([GeneratedComInterface] / [GeneratedComClass]).
/// Enables drag-and-drop across 100% of the window (Home background, TitleBar,
/// and playing video canvas) even while full-canvas native Win11 DWM dragging
/// (NonClientRegionKind.Caption) is active.
/// </summary>
[GeneratedComClass]
public sealed unsafe partial class NativeDropTarget : NativeDropTarget.IOleDropTarget, IDisposable
{
    private const uint DROPEFFECT_NONE = 0;
    private const uint DROPEFFECT_COPY = 1;
    private const uint DROPEFFECT_MOVE = 2;
    private const uint DROPEFFECT_LINK = 4;
    private const ushort CF_HDROP = 15;
    private const uint DVASPECT_CONTENT = 1;
    private const uint TYMED_HGLOBAL = 1;
    private const int DRAGDROP_E_ALREADYREGISTERED = unchecked((int)0x80040101);

    private static readonly Guid IidIDropTarget = new("00000122-0000-0000-C000-000000000046");
    private static readonly StrategyBasedComWrappers ComWrappersImpl = new();

    private readonly Action<bool, int, int> _onDragStateChanged;
    private readonly Action<string[], int, int> _onDropFiles;
    private IntPtr _hwnd;
    private bool _hasFiles;
    private bool _registered;

    public NativeDropTarget(Action<bool, int, int> onDragStateChanged, Action<string[], int, int> onDropFiles)
    {
        _onDragStateChanged = onDragStateChanged;
        _onDropFiles = onDropFiles;
    }

    public bool Attach(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _registered) return _registered;
        _hwnd = hwnd;

        // Ensure OLE is initialized on the STA UI thread before RegisterDragDrop
        _ = OleInitialize(IntPtr.Zero);
        IntPtr unkPtr = ComWrappersImpl.GetOrCreateComInterfaceForObject(this, CreateComInterfaceFlags.None);
        try
        {
            Guid iid = IidIDropTarget;
            if (Marshal.QueryInterface(unkPtr, in iid, out IntPtr dropTargetPtr) != 0 || dropTargetPtr == IntPtr.Zero)
                return false;
            try
            {
                int hr = RegisterDragDrop(hwnd, dropTargetPtr);
                if (hr == DRAGDROP_E_ALREADYREGISTERED)
                {
                    _ = RevokeDragDrop(hwnd);
                    hr = RegisterDragDrop(hwnd, dropTargetPtr);
                }
                _registered = hr == 0;
                return _registered;
            }
            finally
            {
                Marshal.Release(dropTargetPtr);
            }
        }
        finally
        {
            Marshal.Release(unkPtr);
        }
    }

    public void Dispose()
    {
        if (_registered && _hwnd != IntPtr.Zero)
        {
            _registered = false;
            try { _ = RevokeDragDrop(_hwnd); } catch { }
        }
        _hwnd = IntPtr.Zero;
    }

    private static uint ChooseEffect(uint allowed)
    {
        if ((allowed & DROPEFFECT_COPY) != 0) return DROPEFFECT_COPY;
        if ((allowed & DROPEFFECT_LINK) != 0) return DROPEFFECT_LINK;
        if ((allowed & DROPEFFECT_MOVE) != 0) return DROPEFFECT_MOVE;
        return DROPEFFECT_COPY;
    }

    private static FORMATETC CreateHDropFormat() => new()
    {
        cfFormat = CF_HDROP,
        ptd = IntPtr.Zero,
        dwAspect = DVASPECT_CONTENT,
        lindex = -1,
        tymed = TYMED_HGLOBAL
    };

    private static bool ContainsHDrop(IntPtr pDataObj)
    {
        if (pDataObj == IntPtr.Zero) return false;
        try
        {
            var fmt = CreateHDropFormat();
            // IDataObject::QueryGetData = vtable slot 5 (0:QI, 1:AddRef, 2:Release, 3:GetData, 4:GetDataHere, 5:QueryGetData)
            void** vtbl = *(void***)pDataObj;
            var queryGetData = (delegate* unmanaged[Stdcall]<IntPtr, FORMATETC*, int>)vtbl[5];
            return queryGetData(pDataObj, &fmt) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string[] ExtractFiles(IntPtr pDataObj)
    {
        if (pDataObj == IntPtr.Zero) return [];
        try
        {
            var fmt = CreateHDropFormat();
            STGMEDIUM medium = default;
            // IDataObject::GetData = vtable slot 3
            void** vtbl = *(void***)pDataObj;
            var getData = (delegate* unmanaged[Stdcall]<IntPtr, FORMATETC*, STGMEDIUM*, int>)vtbl[3];
            if (getData(pDataObj, &fmt, &medium) != 0) return [];
            try
            {
                if (medium.unionmember == IntPtr.Zero) return [];
                uint count = DragQueryFileW(medium.unionmember, 0xFFFFFFFF, null, 0);
                if (count == 0) return [];

                var result = new List<string>((int)count);
                for (uint i = 0; i < count; i++)
                {
                    uint len = DragQueryFileW(medium.unionmember, i, null, 0);
                    if (len == 0) continue;
                    char[] buf = new char[len + 1];
                    uint copied = DragQueryFileW(medium.unionmember, i, buf, len + 1);
                    if (copied > 0) result.Add(new string(buf, 0, (int)copied));
                }
                return result.ToArray();
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }
        }
        catch
        {
            return [];
        }
    }

    int IOleDropTarget.DragEnter(IntPtr pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect)
    {
        _hasFiles = ContainsHDrop(pDataObj);
        pdwEffect = _hasFiles ? ChooseEffect(pdwEffect) : DROPEFFECT_NONE;
        if (_hasFiles) _onDragStateChanged(true, pt.X, pt.Y);
        return 0;
    }

    int IOleDropTarget.DragOver(uint grfKeyState, POINTL pt, ref uint pdwEffect)
    {
        pdwEffect = _hasFiles ? ChooseEffect(pdwEffect) : DROPEFFECT_NONE;
        if (_hasFiles) _onDragStateChanged(true, pt.X, pt.Y);
        return 0;
    }

    int IOleDropTarget.DragLeave()
    {
        bool had = _hasFiles;
        _hasFiles = false;
        if (had) _onDragStateChanged(false, 0, 0);
        return 0;
    }

    int IOleDropTarget.Drop(IntPtr pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect)
    {
        bool had = _hasFiles;
        _hasFiles = false;
        if (had) _onDragStateChanged(false, 0, 0);

        string[] files = ExtractFiles(pDataObj);
        if (files.Length > 0)
        {
            pdwEffect = ChooseEffect(pdwEffect);
            _onDropFiles(files, pt.X, pt.Y);
        }
        else
        {
            pdwEffect = DROPEFFECT_NONE;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTL
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FORMATETC
    {
        public ushort cfFormat;
        public IntPtr ptd;
        public uint dwAspect;
        public int lindex;
        public uint tymed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STGMEDIUM
    {
        public uint tymed;
        public IntPtr unionmember;
        public IntPtr pUnkForRelease;
    }

    [GeneratedComInterface]
    [Guid("00000122-0000-0000-C000-000000000046")]
    public partial interface IOleDropTarget
    {
        [PreserveSig]
        int DragEnter(IntPtr pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect);

        [PreserveSig]
        int DragOver(uint grfKeyState, POINTL pt, ref uint pdwEffect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int Drop(IntPtr pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect);
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(IntPtr hwnd, IntPtr pDropTarget);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr hwnd);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);
}
