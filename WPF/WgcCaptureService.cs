using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Storage.Streams;
using WinRT;
using WinRT.Interop;
using Lvhang.WindowsCapture;

namespace MultiPointAutoClicker;

/// <summary>
/// WGC implementation using CreateFreeThreaded so frame callbacks never run
/// on the WPF dispatcher. The Direct3D frame remains alive until its surface
/// has been copied into an owned SoftwareBitmap.
/// </summary>
public sealed class WgcCaptureService : IDisposable
{
    private readonly IDirect3DDevice _device;
    private readonly Window _owner;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private readonly object _sync = new();
    private Bitmap? _latestFrame;
    private int _processing;
    private volatile bool _disposed;

    public event Action<byte[]>? FrameUpdated;

    public WgcCaptureService(Window owner)
    {
        _owner = owner;
        _device = Direct3D11Helper.CreateDevice();
    }

    public async void StartSelection()
    {
        if (_disposed) return;

        try
        {
            var picker = new GraphicsCapturePicker();
            InitializeWithWindow.Initialize(picker, new WindowInteropHelper(_owner).Handle);
            _item = await picker.PickSingleItemAsync();
            if (_item is null || _disposed) return;

            StopSession();

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                _item.Size);

            _framePool.FrameArrived += OnFrameArrived;
            _session = _framePool.CreateCaptureSession(_item);
            _session.StartCapture();
        }
        catch (Exception ex)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
                MessageBox.Show(_owner, $"Не удалось выбрать окно игры для захвата: {ex.Message}",
                    "Захват игры", MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    public Bitmap? GetLatestFrame()
    {
        lock (_sync)
            return _latestFrame is null ? null : new Bitmap(_latestFrame);
    }

    private async void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || Interlocked.Exchange(ref _processing, 1) != 0)
            return;

        SoftwareBitmap? ownedFrame = null;
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null) return;

            // CreateFreeThreaded dispatches this callback away from the UI thread.
            // Await the copy while the frame is still alive; never block synchronously.
            ownedFrame = await SoftwareBitmap.CreateCopyFromSurfaceAsync(
                frame.Surface, BitmapAlphaMode.Premultiplied);
        }
        catch
        {
            ownedFrame?.Dispose();
            Interlocked.Exchange(ref _processing, 0);
            return;
        }

        _ = Task.Run(() => ProcessOwnedFrame(ownedFrame));
    }

    private void ProcessOwnedFrame(SoftwareBitmap softwareBitmap)
    {
        try
        {
            if (_disposed) return;

            using (softwareBitmap)
            using (var randomAccessStream = new InMemoryRandomAccessStream())
            {
                var encoder = BitmapEncoder.CreateAsync(
                    BitmapEncoder.PngEncoderId, randomAccessStream).AsTask().GetAwaiter().GetResult();
                encoder.SetSoftwareBitmap(softwareBitmap);
                encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

                using var managedStream = randomAccessStream.AsStream();
                managedStream.Position = 0;
                using var decoded = new Bitmap(managedStream);
                using var owned = new Bitmap(decoded);

                byte[] png;
                using (var stream = new MemoryStream())
                {
                    owned.Save(stream, ImageFormat.Png);
                    png = stream.ToArray();
                }

                lock (_sync)
                {
                    if (_disposed) return;
                    _latestFrame?.Dispose();
                    _latestFrame = new Bitmap(owned);
                }

                if (!_disposed)
                    FrameUpdated?.Invoke(png);
            }
        }
        catch
        {
            // A transient frame conversion failure should not stop future frames.
        }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    private void StopSession()
    {
        if (_framePool is not null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
            _framePool.Dispose();
            _framePool = null;
        }
        _session?.Dispose();
        _session = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopSession();
        _device.Dispose();

        lock (_sync)
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
        }
    }
}
