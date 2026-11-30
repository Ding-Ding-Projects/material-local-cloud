using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// Reads an authenticator QR from a live camera. Frames are decoded in this process with the shared decoder and forgotten: nothing is
/// saved or logged. The camera is released on stop, on success, on failure and when the owner is disposed.
/// </summary>
public sealed class CameraScan : IDisposable
{
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private CameraQrSession? _session;
    private readonly Action<CameraScanStep, WriteableBitmap?> _report;
    private DateTimeOffset _lastPreview = DateTimeOffset.MinValue;
    private WriteableBitmap? _bitmap;
    private int _busy;
    private volatile bool _stopped = true;

    public CameraScan(Action<CameraScanStep, WriteableBitmap?> report) { _report = report; }

    public static async Task<IReadOnlyList<CameraInfo>> ListAsync()
    {
        try
        {
            var found = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return CameraQrRules.Order(found.Select(d => new CameraInfo(d.Id, d.Name)));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException) { return []; }
    }

    public async Task<CameraFailure?> StartAsync(string deviceId)
    {
        Stop();
        try
        {
            var mc = new MediaCapture();
            await mc.InitializeAsync(new MediaCaptureInitializationSettings { VideoDeviceId = deviceId, StreamingCaptureMode = StreamingCaptureMode.Video, SharingMode = MediaCaptureSharingMode.SharedReadOnly, MemoryPreference = MediaCaptureMemoryPreference.Cpu });
            var source = mc.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
            if (source is null) { mc.Dispose(); return CameraFailure.NoCamera; }
            var reader = await mc.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            _session = new CameraQrSession(DateTimeOffset.UtcNow);
            reader.FrameArrived += OnFrame;
            var status = await reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success) { reader.FrameArrived -= OnFrame; mc.Dispose(); return status is MediaFrameReaderStartStatus.DeviceNotAvailable or MediaFrameReaderStartStatus.ExclusiveControlNotAvailable ? CameraFailure.InUse : CameraFailure.Unavailable; }
            _capture = mc; _reader = reader; _stopped = false;
            return null;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException) { return CameraQrRules.Classify(e.HResult); }
    }

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (_stopped || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var sb = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (sb is null) return;
            using var converted = sb.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? SoftwareBitmap.Copy(sb) : SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var w = converted.PixelWidth; var h = converted.PixelHeight;
            var bytes = new byte[w * h * 4];
            converted.CopyToBuffer(bytes.AsBuffer());
            var step = _session!.Offer(bytes, w, h, DateTimeOffset.UtcNow);
            WriteableBitmap? preview = null;
            if (DateTimeOffset.UtcNow - _lastPreview > TimeSpan.FromMilliseconds(150))
            {
                _lastPreview = DateTimeOffset.UtcNow;
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h) _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                    _bitmap.WritePixels(new Int32Rect(0, 0, w, h), bytes, w * 4, 0);
                    preview = _bitmap;
                });
            }
            _report(step, preview);
            if (step.Kind is CameraScanKind.Accepted or CameraScanKind.TimedOut) Application.Current?.Dispatcher.BeginInvoke(Stop);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public void Stop()
    {
        _stopped = true;
        try
        {
            if (_reader is not null) { _reader.FrameArrived -= OnFrame; _ = _reader.StopAsync(); _reader.Dispose(); }
            _capture?.Dispose();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
        _reader = null; _capture = null;
    }

    public void Dispose() => Stop();
}

/// <summary>Decodes a QR from a picture file or the clipboard, in process.</summary>
public static class QrImageImport
{
    public static bool TryFromBitmap(BitmapSource source, out OtpAccount? account, out string error)
    {
        account = null;
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var w = bgra.PixelWidth; var h = bgra.PixelHeight;
        if ((long)w * h > OtpQrImport.MaxPixels) { error = "That picture cannot be read."; return false; }
        var bytes = new byte[w * h * 4];
        bgra.CopyPixels(bytes, w * 4, 0);
        return OtpQrImport.TryFromPixels(bytes, w, h, out account, out error);
    }

    public static bool TryFromFile(string path, out OtpAccount? account, out string error)
    {
        account = null;
        long length = 0; try { length = new FileInfo(path).Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (OtpQrImport.FileProblem(path, length) is { } problem) { error = problem; return false; }
        try
        {
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return TryFromBitmap(decoder.Frames[0], out account, out error);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidOperationException or UriFormatException or FileFormatException) { error = "That picture cannot be read."; return false; }
    }

    public static bool TryFromClipboard(out OtpAccount? account, out string error)
    {
        account = null;
        try
        {
            if (!Clipboard.ContainsImage()) { error = "The clipboard has no picture."; return false; }
            return TryFromBitmap(Clipboard.GetImage()!, out account, out error);
        }
        catch (System.Runtime.InteropServices.COMException) { error = "The clipboard could not be read."; return false; }
    }
}
