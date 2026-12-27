using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FlickerGuard;

/// <summary>
/// Reads how bright the picture of the app in front is, straight from Windows (DXGI Desktop Duplication, the
/// interface screen recorders use). It keeps full HDR values, unlike a normal screenshot, and nothing is put into the game.
/// It measures the picture sent to the monitor. The light that leaves the screen can be lower, because OLEDs dim large bright areas.
/// Only numbers are kept, never the picture.
/// </summary>
public sealed class BrightnessReader : IDisposable
{
    readonly object _gate = new();
    ID3D11Device _device;
    ID3D11DeviceContext _context;
    IDXGIOutputDuplication _dup;
    ID3D11Texture2D _copy;
    string _deviceName;
    bool _hdr, _rotated, _haveImage, _disposed;
    double _sdrWhite = 80;
    DateTime _whiteRead = DateTime.MinValue, _retryAt = DateTime.MinValue, _lastRead;
    LightReading _last; Rectangle _lastArea;

    public string Status { get; private set; } = "Off";
    public PanelInfo Panel { get; private set; } = new(false, 0, 0);

    /// <summary>Reads the program in front. Null when there is nothing to read (desktop, other monitor, error: see Status).</summary>
    public LightReading ReadForeground(DisplayInfo display)
    {
        var hwnd = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        string exe = ForegroundApp.Name(hwnd, pid);
        if (exe == null || MetricsEngine.IsDesktop(exe)) return Idle();
        if (!Native.GetClientRect(hwnd, out var c)) return Idle();
        var origin = new Point(0, 0);
        Native.ClientToScreen(hwnd, ref origin);
        var area = Rectangle.Intersect(new Rectangle(origin.X, origin.Y, c.Right, c.Bottom), display.Bounds);
        if (area.Width < 64 || area.Height < 64) return Idle();
        area.Offset(-display.Bounds.X, -display.Bounds.Y);
        var r = Read(display.DeviceName, area, exe);
        // the player switched windows while we were reading: we can't tell whose picture it was
        return Native.GetForegroundWindow() == hwnd ? r : null;
    }

    LightReading Idle()
    {
        lock (_gate)
        {
            if (_dup == null) return null;
            Status = "Waiting for a game or app";
            // nothing to read for a while: give the graphics memory back, it is opened again in a moment when needed
            if ((DateTime.UtcNow - _lastRead).TotalSeconds > 10) Close();
        }
        return null;
    }

    /// <summary>Reads one part of a monitor (coordinates start at the monitor's own top left corner).</summary>
    public LightReading Read(string deviceName, Rectangle area, string app)
    {
        lock (_gate)
        {
            if (_disposed || DateTime.UtcNow < _retryAt) return null;
            try
            {
                if (_dup == null || _deviceName != deviceName) Open(deviceName);
                _lastRead = DateTime.UtcNow;
                bool fresh = Grab();
                if (!_haveImage) { Status = "Waiting for the screen to change"; return null; }
                if (!fresh && _last != null && _last.App == app && _lastArea == area) return _last with { Fresh = false };
                if (_hdr && (DateTime.UtcNow - _whiteRead).TotalSeconds > 10) { _sdrWhite = SdrWhite.Nits(deviceName); _whiteRead = DateTime.UtcNow; }
                _last = Measure(area, app); _lastArea = area;
                Status = "Reading " + app;
                return _last;
            }
            catch (Exception ex)
            {
                // normal when HDR, the resolution or the driver changes: start again
                bool changed = ex is SharpGen.Runtime.SharpGenException s && s.ResultCode == Vortice.DXGI.ResultCode.AccessLost;
                Close();
                _retryAt = DateTime.UtcNow.AddSeconds(changed ? 0.5 : 5);
                if (!changed) AppPaths.Log("Brightness reader: " + ex.Message);
                Status = changed ? "Screen mode changed, starting again" : "Can't read the screen: " + ex.Message;
                return null;
            }
        }
    }

    void Open(string deviceName)
    {
        Close();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    using (output)
                    {
                        if (output.Description.DeviceName != deviceName) continue;
                        _rotated = output.Description.Rotation is ModeRotation.Rotate90 or ModeRotation.Rotate180 or ModeRotation.Rotate270;
                        using (var o6 = output.QueryInterfaceOrNull<IDXGIOutput6>())
                        {
                            _hdr = false; Panel = new(false, 0, 0);
                            if (o6 != null)
                            {
                                var d = o6.Description1;
                                _hdr = d.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020;
                                Panel = new(_hdr, d.MaxLuminance, d.MaxFullFrameLuminance);
                            }
                        }
                        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None, null, out _device, out _context).CheckError();
                        using var o5 = output.QueryInterface<IDXGIOutput5>();
                        // ask for the HDR formats too, otherwise Windows squeezes the picture into SDR
                        _dup = o5.DuplicateOutput1(_device, new[] { Format.R16G16B16A16_Float, Format.R10G10B10A2_UNorm, Format.B8G8R8A8_UNorm });
                        _deviceName = deviceName;
                        return;
                    }
        }
        throw new InvalidOperationException("monitor not found on any graphics card");
    }

    /// <summary>Copies the newest picture. False when nothing changed on screen since last time.</summary>
    bool Grab()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var hr = _dup.AcquireNextFrame(_haveImage ? 20u : 150u, out var info, out var resource);
            if (hr == Vortice.DXGI.ResultCode.WaitTimeout) { if (_haveImage) return false; continue; }
            hr.CheckError();
            try
            {
                using (resource)
                {
                    if (info.LastPresentTime == 0) continue;   // only the mouse moved
                    using var tex = resource.QueryInterface<ID3D11Texture2D>();
                    var d = tex.Description;
                    if (_copy == null || _copy.Description.Width != d.Width || _copy.Description.Height != d.Height || _copy.Description.Format != d.Format)
                    {
                        _copy?.Dispose();
                        _copy = _device.CreateTexture2D(new Texture2DDescription
                        {
                            Width = d.Width, Height = d.Height, Format = d.Format, MipLevels = 1, ArraySize = 1,
                            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read
                        });
                    }
                    _context.CopyResource(_copy, tex);
                    _haveImage = true;
                    return true;
                }
            }
            finally { _dup.ReleaseFrame(); }   // give the picture back right away so games aren't held up
        }
        return false;
    }

    unsafe LightReading Measure(Rectangle area, string app)
    {
        var d = _copy.Description;
        var full = new Rectangle(0, 0, (int)d.Width, (int)d.Height);
        area = _rotated ? full : Rectangle.Intersect(area, full);
        if (area.IsEmpty) area = full;
        int step = Math.Max(1, (int)Math.Sqrt(area.Width * (double)area.Height / 900_000));   // about a million pixels is plenty
        var hist = new LightHistogram();
        var map = _context.Map(_copy, 0, MapMode.Read);
        try
        {
            for (int y = area.Top; y < area.Bottom; y += step)
            {
                byte* row = (byte*)map.DataPointer + (long)y * map.RowPitch;
                switch (d.Format)
                {
                    case Format.R16G16B16A16_Float:
                        var h = (Half*)row;
                        for (int x = area.Left; x < area.Right; x += step)
                        {
                            float nits = LightMath.ScRgb((float)h[x * 4], (float)h[x * 4 + 1], (float)h[x * 4 + 2]);
                            hist.Add(_hdr ? nits : nits / (float)LightMath.ScRgbWhiteNits);   // HDR off: 1.0 = white
                        }
                        break;
                    case Format.R10G10B10A2_UNorm:
                        for (int x = area.Left; x < area.Right; x += step) hist.Add(LightMath.TenBit(((uint*)row)[x], _hdr));
                        break;
                    case Format.B8G8R8A8_UNorm:
                        // an SDR picture on an HDR desktop is shown at Windows' SDR white
                        float scale = _hdr ? (float)_sdrWhite : 1f;
                        for (int x = area.Left; x < area.Right; x += step) hist.Add(scale * LightMath.Sdr(row[x * 4 + 2], row[x * 4 + 1], row[x * 4]));
                        break;
                    default: throw new NotSupportedException("unknown picture format " + d.Format);
                }
            }
        }
        finally { _context.Unmap(_copy, 0); }
        return new LightReading(app, _hdr, hist.Peak, hist.Average, _hdr ? _sdrWhite : 0);
    }

    void Close()
    {
        _dup?.Dispose(); _copy?.Dispose(); _context?.Dispose(); _device?.Dispose();
        _dup = null; _copy = null; _context = null; _device = null; _haveImage = false; _last = null; _whiteRead = DateTime.MinValue;
    }

    public void Stop() { lock (_gate) { Close(); _retryAt = DateTime.MinValue; Status = "Off"; } }
    public void Dispose() { lock (_gate) { _disposed = true; Close(); } }
}

/// <summary>Windows' "SDR content brightness" slider, in nits. It decides how bright normal white is while HDR is on.</summary>
static class SdrWhite
{
    const uint OnlyActivePaths = 2, GetSourceName = 1, GetSdrWhite = 11;

    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct Source { public Luid Adapter; public uint Id, ModeIdx, Status; }
    [StructLayout(LayoutKind.Sequential)] struct Target { public Luid Adapter; public uint Id, ModeIdx, Technology, Rotation, Scaling, RateNum, RateDen, ScanLine; public int Available; public uint Status; }
    [StructLayout(LayoutKind.Sequential)] struct PathInfo { public Source Source; public Target Target; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, Size = 64)] struct ModeInfo { public uint Type; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public uint Type, Size; public Luid Adapter; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SourceName { public Header Header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }
    [StructLayout(LayoutKind.Sequential)] struct WhiteLevel { public Header Header; public uint Value; }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] path, ref uint modes, [Out] ModeInfo[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref WhiteLevel info);

    public static double Nits(string deviceName)
    {
        const double fallback = 80;
        if (GetDisplayConfigBufferSizes(OnlyActivePaths, out var np, out var nm) != 0) return fallback;
        var paths = new PathInfo[np]; var modes = new ModeInfo[nm];
        if (QueryDisplayConfig(OnlyActivePaths, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return fallback;
        foreach (var p in paths.Take((int)np))
        {
            var name = new SourceName { Header = new Header { Type = GetSourceName, Size = (uint)Marshal.SizeOf<SourceName>(), Adapter = p.Source.Adapter, Id = p.Source.Id } };
            if (DisplayConfigGetDeviceInfo(ref name) != 0 || name.Name != deviceName) continue;
            var white = new WhiteLevel { Header = new Header { Type = GetSdrWhite, Size = (uint)Marshal.SizeOf<WhiteLevel>(), Adapter = p.Target.Adapter, Id = p.Target.Id } };
            if (DisplayConfigGetDeviceInfo(ref white) == 0 && white.Value > 0) return white.Value / 1000.0 * 80;
        }
        return fallback;
    }
}
