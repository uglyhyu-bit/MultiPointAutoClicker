using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using Lvhang.WindowsCapture;

namespace MultiPointAutoClicker;

/// <summary>
/// WGC capture selected through the native Windows picker.
/// Frames are copied into owned bitmaps so OCR never holds a Direct3D frame.
/// </summary>
public sealed class WgcCaptureService : IDisposable
{
    private readonly WindowsCaptureSession _session;
    private readonly object _sync = new();
    private Bitmap? _latestFrame;
    private bool _disposed;

    public event Action<byte[]>? FrameUpdated;

    public WgcCaptureService(Window owner)
    {
        _session = new WindowsCaptureSession(owner, new WindowsCaptureSessionOptions
        {
            MinFrameInterval = 100,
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
        try
        {
            using var softwareBitmap = frame.ToSoftwareBitmapAsync().GetAwaiter().GetResult();
            using var converted = softwareBitmap.ToBitmapAsync().GetAwaiter().GetResult();
            using var owned = new Bitmap(converted);

            byte[] png;
            using (var stream = new MemoryStream())
            {
                owned.Save(stream, ImageFormat.Png);
                png = stream.ToArray();
            }

            lock (_sync)
            {
                _latestFrame?.Dispose();
                _latestFrame = new Bitmap(owned);
            }

            FrameUpdated?.Invoke(png);
        }
        catch
        {
            // A transient frame conversion failure should not terminate the capture loop.
        }
        finally
        {
            nextFrame();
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
