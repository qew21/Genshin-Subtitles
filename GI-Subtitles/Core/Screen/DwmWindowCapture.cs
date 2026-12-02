using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace GI_Subtitles.Core.Screen
{
    /// <summary>Experimental DWM window capture. No WGC session, indicator, input injection or desktop fallback.</summary>
    public sealed class DwmWindowCapture : IDisposable
    {
        private readonly object _sync = new object();
        private GameWindowInfo _window;
        private uint _pid;
        private string _game;
        private Device _device;
        private DeviceContext _context;
        private Texture2D _staging;
        private long _adapterLuid;
        private bool _disposed;
        private int _resetRequested;
        private volatile string _lastError;
        public string LastError => _lastError;

        public Rectangle GetClientBounds(string game, IntPtr? requiredWindow = null)
        {
            lock (_sync)
            {
                try { EnsureWindow(game, requiredWindow); return _window.ClientBounds; }
                catch (Exception ex) { _lastError = ex.Message; throw; }
            }
        }

        public Bitmap Capture(string game, Rectangle requested, int maxSide = 0, IntPtr? requiredWindow = null)
        {
            lock (_sync)
            {
                try
                {
                    EnsureWindow(game, requiredWindow);
                    if (requested.Width <= 0 || requested.Height <= 0 || maxSide < 0)
                        throw new ArgumentOutOfRangeException(nameof(requested));
                    if (!DwmGetDxSharedSurface(_window.Handle, out IntPtr shared, out long luid, out _, out _, out _) || shared == IntPtr.Zero)
                        throw new InvalidOperationException("DWM 没有提供游戏窗口画面，请尝试窗口化或无边框窗口模式。");
                    EnsureDevice(luid);
                    // This is a legacy shared-resource handle borrowed from DWM, not an owned NT handle.
                    using (Texture2D surface = _device.OpenSharedResource<Texture2D>(shared))
                    {
                        Texture2DDescription description = surface.Description;
                        bool rgba = IsRgba(description.Format);
                        if (description.SampleDescription.Count != 1)
                            throw new NotSupportedException("DWM 纹理使用了不支持的多重采样格式。");
                        NativeRect native;
                        Rectangle extended = DwmGetWindowAttribute(_window.Handle, 9, out native, Marshal.SizeOf(typeof(NativeRect))) == 0
                            ? Rectangle.FromLTRB(native.Left, native.Top, native.Right, native.Bottom) : Rectangle.Empty;
                        if (!TryMap(requested, _window.ClientBounds, _window.WindowBounds, extended,
                            new Size(description.Width, description.Height), out Rectangle source, out Rectangle destination))
                            throw new InvalidOperationException($"DWM 纹理与识别区域不匹配：纹理 {description.Width}×{description.Height}，客户区 {_window.ClientBounds}，窗口 {_window.WindowBounds}，识别区 {requested}。");
                        EnsureStaging(source.Size, description.Format);
                        var region = new ResourceRegion(source.Left, source.Top, 0, source.Right, source.Bottom, 1);
                        _context.CopySubresourceRegion(surface, 0, region, _staging, 0);
                        var mapped = _context.MapSubresource(_staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        Bitmap crop;
                        try { crop = CopyPixels(mapped.DataPointer, mapped.RowPitch, source.Width, source.Height, rgba); }
                        finally { _context.UnmapSubresource(_staging, 0); }
                        Bitmap result = crop;
                        try
                        {
                            if (destination.X != 0 || destination.Y != 0 || crop.Size != requested.Size)
                            {
                                result = new Bitmap(requested.Width, requested.Height, PixelFormat.Format24bppRgb);
                                using (Graphics g = Graphics.FromImage(result)) { g.Clear(Color.Black); g.DrawImageUnscaled(crop, destination.Location); }
                                crop.Dispose();
                            }
                            if (maxSide > 0 && Math.Max(result.Width, result.Height) > maxSide)
                            {
                                double scale = maxSide / (double)Math.Max(result.Width, result.Height);
                                var scaled = new Bitmap(result, Math.Max(1, (int)Math.Round(result.Width * scale)), Math.Max(1, (int)Math.Round(result.Height * scale)));
                                result.Dispose(); result = scaled;
                            }
                            _lastError = null;
                            return result;
                        }
                        catch { result.Dispose(); if (!ReferenceEquals(result, crop)) crop.Dispose(); throw; }
                    }
                }
                catch (Exception ex)
                {
                    if (ex is SharpDX.SharpDXException) ReleaseDevice();
                    _lastError = "DWM 采集失败：" + ex.Message;
                    throw new InvalidOperationException(_lastError, ex);
                }
            }
        }

        private static bool IsRgba(Format format)
        {
            switch (format)
            {
                case Format.B8G8R8A8_UNorm: case Format.B8G8R8A8_UNorm_SRgb:
                case Format.B8G8R8X8_UNorm: case Format.B8G8R8X8_UNorm_SRgb: return false;
                case Format.R8G8B8A8_UNorm: case Format.R8G8B8A8_UNorm_SRgb: return true;
                default: throw new NotSupportedException("DWM 纹理格式不受支持：" + format + "。HDR 画面请先切换为 SDR 后测试。");
            }
        }

        private void EnsureWindow(string game, IntPtr? requiredWindow)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DwmWindowCapture));
            ApplyPendingReset();
            if (requiredWindow.HasValue && !GameWindowLocator.IsForegroundGameWindow(requiredWindow.Value))
                throw new InvalidOperationException("自动识别确认的游戏窗口已离开前台，请切回游戏。");
            bool valid = false;
            if (_window != null && game == _game && (!requiredWindow.HasValue || _window.Handle == requiredWindow.Value))
            {
                GetWindowThreadProcessId(_window.Handle, out uint pid);
                if (pid == _pid && GameWindowLocator.TryRefresh(_window, out GameWindowInfo updated))
                { valid = true; _window = updated; }
            }
            if (valid) return;
            ReleaseDevice(); _window = null;
            if (!GameWindowLocator.TryFind(game, out _window, true, requiredWindow))
                throw new InvalidOperationException("找不到可采集的游戏窗口（" + game + "），请先打开游戏并取消最小化。");
            _game = game;
            GetWindowThreadProcessId(_window.Handle, out _pid);
        }

        private void EnsureDevice(long luid)
        {
            if (_device != null && _adapterLuid == luid) return;
            ReleaseDevice();
            using (var factory = new Factory1())
            {
                Adapter1[] adapters = factory.Adapters1;
                try
                {
                    foreach (Adapter1 adapter in adapters)
                    {
                        if (adapter.Description1.Luid != luid) continue;
                        _device = new Device(adapter, DeviceCreationFlags.BgraSupport);
                        _context = _device.ImmediateContext;
                        _adapterLuid = luid;
                        return;
                    }
                }
                finally { foreach (Adapter1 adapter in adapters) adapter.Dispose(); }
            }
            throw new InvalidOperationException("找不到 DWM 纹理所在的显卡，无法创建采集设备。");
        }

        private void EnsureStaging(Size size, Format format)
        {
            if (_staging != null && _staging.Description.Width == size.Width && _staging.Description.Height == size.Height && _staging.Description.Format == format) return;
            _staging?.Dispose(); _staging = null;
            _staging = new Texture2D(_device, new Texture2DDescription
            {
                Width = size.Width, Height = size.Height, MipLevels = 1, ArraySize = 1, Format = format,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
                CpuAccessFlags = CpuAccessFlags.Read, BindFlags = BindFlags.None, OptionFlags = ResourceOptionFlags.None
            });
        }

        internal static bool TryMap(Rectangle requested, Rectangle client, Rectangle window, Rectangle extended,
            Size texture, out Rectangle source, out Rectangle destination)
        {
            source = destination = Rectangle.Empty;
            if (requested.Width <= 0 || requested.Height <= 0) return false;
            Rectangle visible = Rectangle.Intersect(requested, client);
            if (visible.Width <= 0 || visible.Height <= 0) return false;
            Point origin;
            if (texture == client.Size) origin = client.Location;
            else if (texture == window.Size) origin = window.Location;
            else if (!extended.IsEmpty && texture == extended.Size) origin = extended.Location;
            else return false;
            source = new Rectangle(visible.Left - origin.X, visible.Top - origin.Y, visible.Width, visible.Height);
            destination = new Rectangle(visible.Left - requested.Left, visible.Top - requested.Top, visible.Width, visible.Height);
            return new Rectangle(Point.Empty, texture).Contains(source);
        }

        internal static unsafe Bitmap CopyPixels(IntPtr data, int pitch, int width, int height, bool rgba)
        {
            if (data == IntPtr.Zero || width <= 0 || height <= 0 || pitch < (long)width * 4) throw new ArgumentOutOfRangeException(nameof(data));
            var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            BitmapData bits = null;
            bool success = false;
            try
            {
                bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                for (int y = 0; y < height; y++)
                {
                    byte* row = (byte*)data + (long)y * pitch;
                    byte* output = (byte*)bits.Scan0 + (long)y * bits.Stride;
                    for (int x = 0; x < width; x++)
                    {
                        output[x * 3] = row[x * 4 + (rgba ? 2 : 0)];
                        output[x * 3 + 1] = row[x * 4 + 1];
                        output[x * 3 + 2] = row[x * 4 + (rgba ? 0 : 2)];
                    }
                }
                success = true; return bitmap;
            }
            finally { if (bits != null) bitmap.UnlockBits(bits); if (!success) bitmap.Dispose(); }
        }

        private void ReleaseDevice() { _staging?.Dispose(); _staging = null; _context?.Dispose(); _context = null; _device?.Dispose(); _device = null; }
        internal void RequestReset()
        {
            if (Interlocked.Exchange(ref _resetRequested, 1) != 0) return;
            _ = Task.Run(() => { lock (_sync) ApplyPendingReset(); });
        }

        // A new capture may reach the lock before the cleanup task.
        private void ApplyPendingReset()
        {
            if (Interlocked.Exchange(ref _resetRequested, 0) == 0) return;
            ResetCaptureState();
        }

        private void ResetCaptureState()
        {
            ReleaseDevice();
            _window = null;
            _lastError = null;
        }

        public void Reset()
        {
            lock (_sync)
            {
                Interlocked.Exchange(ref _resetRequested, 0);
                ResetCaptureState();
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                ResetCaptureState();
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DwmGetDxSharedSurface(IntPtr window, out IntPtr surface, out long luid, out long format, out long flags, out long updateId);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    }
}
