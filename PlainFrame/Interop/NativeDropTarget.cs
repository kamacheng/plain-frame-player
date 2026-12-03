using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace PlainFrame.Interop;

/// <summary>
/// Native OLE IDropTarget registered directly on the top-level Win32 HWND.
/// Enables drag-and-drop across 100% of the window (Home background, TitleBar,
/// and playing video canvas) even while full-canvas native Win11 DWM dragging
/// (NonClientRegionKind.Caption) is active.
/// </summary>
public sealed class NativeDropTarget : NativeDropTarget.IOleDropTarget, IDisposable
{
    private const uint DROPEFFECT_NONE = 0;
    private const uint DROPEFFECT_COPY = 1;
    private const uint DROPEFFECT_MOVE = 2;
    private const uint DROPEFFECT_LINK = 4;
    private const short CF_HDROP = 15;
    private const int DRAGDROP_E_ALREADYREGISTERED = unchecked((int)0x80040101);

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
        int hr = RegisterDragDrop(hwnd, this);
        if (hr == DRAGDROP_E_ALREADYREGISTERED)
        {
            _ = RevokeDragDrop(hwnd);
            hr = RegisterDragDrop(hwnd, this);
        }
        _registered = hr == 0;
        return _registered;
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
        dwAspect = DVASPECT.DVASPECT_CONTENT,
        lindex = -1,
        tymed = TYMED.TYMED_HGLOBAL
    };

    private static bool ContainsHDrop(IDataObject? dataObj)
    {
        if (dataObj is null) return false;
        try
        {
            var fmt = CreateHDropFormat();
            return dataObj.QueryGetData(ref fmt) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string[] ExtractFiles(IDataObject? dataObj)
    {
        if (dataObj is null) return [];
        try
        {
            var fmt = CreateHDropFormat();
            dataObj.GetData(ref fmt, out STGMEDIUM medium);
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

    int IOleDropTarget.DragEnter(IDataObject pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect)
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

    int IOleDropTarget.Drop(IDataObject pDataObj, uint grfKeyState, POINTL pt, ref uint pdwEffect)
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

    [ComImport]
    [Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOleDropTarget
    {
        [PreserveSig]
        int DragEnter(
            [In, MarshalAs(UnmanagedType.Interface)] IDataObject pDataObj,
            [In] uint grfKeyState,
            [In] POINTL pt,
            [In, Out] ref uint pdwEffect);

        [PreserveSig]
        int DragOver(
            [In] uint grfKeyState,
            [In] POINTL pt,
            [In, Out] ref uint pdwEffect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int Drop(
            [In, MarshalAs(UnmanagedType.Interface)] IDataObject pDataObj,
            [In] uint grfKeyState,
            [In] POINTL pt,
            [In, Out] ref uint pdwEffect);
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(
        IntPtr hwnd,
        [MarshalAs(UnmanagedType.Interface)] IOleDropTarget pDropTarget);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr hwnd);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);
}
