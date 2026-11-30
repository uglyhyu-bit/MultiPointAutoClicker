using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Lvhang.WindowsCapture;

namespace MultiPointAutoClicker;

/// <summary>
/// WGC capture selected through the native Windows picker.
/// The Direct3D frame is copied to an owned SoftwareBitmap in the callback;
/// expensive PNG encoding and WPF notification run on a worker thread.
/// </summary>
public sealed class WgcCaptureService : IDisposable
{
    private readonly WindowsCaptureSession _session;
    private readonly object _sync = new();
    private Bitmap? _latestFrame;
    private int _processing;
    private volatile bool _disposed;

    public event Action<byte[]>? FrameUpdated;

    public WgcCaptureService(Window owner)
    {
        _session = new WindowsCaptureSession(owner, new WindowsCaptureSessionOptions
        {
            // Keep the UI responsive: capture at a modest rate suitable for OCR preview.
            MinFrameInterval = 250,
            IsManual = false
        });
        _session.OnFrameArrived += OnFrameArrived;
    }

    public void StartSelection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _session.PickAndCapture();
    }

    public Bitmap? GetLatestFrame()
    {
        lock (_sync)
        {
            return _latestFrame is null ? null : new Bitmap(_latestFrame);
        }
    }

    private void OnFrameArrived(Windows.Graphics.Capture.Direct3D11CaptureFrame frame, Action nextFrame)
    {
        if (_disposed || Interlocked.Exchange(ref _processing, 1) != 0)
            return;

        SoftwareBitmap? ownedFrame = null;
        try
        {
            // This is the only operation allowed to touch the Direct3D frame.
            // Finish the GPU-to-system-memory copy before the library disposes the frame.
            ownedFrame = frame.ToSoftwareBitmapAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            Interlocked.Exchange(ref _processing, 0);
            return;
        }

        // Do not encode PNG or create System.Drawing bitmaps on the WPF/UI callback thread.
        var captured = ownedFrame;
        _ = Task.Run(() => ProcessOwnedFrame(captured));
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
            // Ignore a transient conversion/encoding error and keep the capture loop alive.
        }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _session.OnFrameArrived -= OnFrameArrived; } catch { }
        try { _session.StopCapture(); } catch { }

        lock (_sync)
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
        }
    }
}
