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
        // The capture library disposes the Direct3D frame as soon as this callback returns.
        // Wait for the copy to finish so no asynchronous continuation touches a disposed frame.
        ProcessFrameAsync(frame, nextFrame).ConfigureAwait(false).GetAwaiter().GetResult();
    }

    private async Task ProcessFrameAsync(Windows.Graphics.Capture.Direct3D11CaptureFrame frame, Action nextFrame)
    {
        try
        {
            using var softwareBitmap = await frame.ToSoftwareBitmapAsync().ConfigureAwait(false);
            using var randomAccessStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomAccessStream).AsTask().ConfigureAwait(false);
            encoder.SetSoftwareBitmap(softwareBitmap);
            await encoder.FlushAsync().AsTask().ConfigureAwait(false);

            using var managedStream = randomAccessStream.AsStream();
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
