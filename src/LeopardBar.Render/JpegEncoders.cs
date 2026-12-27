using System.Runtime.InteropServices;
using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>Encodes a BGRA bitmap to a baseline 4:2:0 JPEG. The returned span is valid until the next call.</summary>
public interface IJpegEncoder : IDisposable
{
    string Name { get; }

    ReadOnlySpan<byte> Encode(SKBitmap bitmap, int quality);
}

/// <summary>
/// libjpeg-turbo's TurboJPEG 3 API (<c>turbojpeg.dll</c> from the official 3.2.1 release). Writes plain JFIF (APP0 only,
/// no EXIF or ICC), which the panel firmware accepts. Uses one preallocated output buffer, so encoding allocates nothing.
/// </summary>
public sealed unsafe partial class TurboJpegEncoder : IJpegEncoder
{
    private const string Lib = "turbojpeg";
    private const int InitCompress = 0;
    private const int ParamNoRealloc = 2;
    private const int ParamQuality = 3;
    private const int ParamSubsamp = 4;
    private const int Samp420 = 2;
    private const int PixelFormatBgrx = 3;

    private readonly nint _handle;
    private byte* _buffer;
    private nuint _capacity;

    public TurboJpegEncoder()
    {
        _handle = tj3Init(InitCompress);
        if (_handle == 0)
        {
            throw new InvalidOperationException("tj3Init failed.");
        }

        Check(tj3Set(_handle, ParamSubsamp, Samp420));
        Check(tj3Set(_handle, ParamNoRealloc, 1));
    }

    public string Name => "turbojpeg";

    public ReadOnlySpan<byte> Encode(SKBitmap bitmap, int quality)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            throw new ArgumentException("Expected a BGRA8888 bitmap.", nameof(bitmap));
        }

        nuint need = tj3JPEGBufSize(bitmap.Width, bitmap.Height, Samp420);
        if (need > _capacity)
        {
            tj3Free(_buffer);
            _buffer = (byte*)tj3Alloc(need);
            if (_buffer == null)
            {
                throw new InvalidOperationException("tj3Alloc failed.");
            }

            _capacity = need;
        }

        Check(tj3Set(_handle, ParamQuality, Math.Clamp(quality, 1, 100)));
        byte* output = _buffer;
        nuint size = _capacity;
        Check(tj3Compress8(_handle, (byte*)bitmap.GetPixels(), bitmap.Width, bitmap.RowBytes, bitmap.Height, PixelFormatBgrx, &output, &size));
        return new ReadOnlySpan<byte>(output, checked((int)size));
    }

    public void Dispose()
    {
        if (_buffer != null)
        {
            tj3Free(_buffer);
            _buffer = null;
        }

        if (_handle != 0)
        {
            tj3Destroy(_handle);
        }
    }

    private void Check(int result)
    {
        if (result != 0)
        {
            string message = Marshal.PtrToStringUTF8((nint)tj3GetErrorStr(_handle)) ?? "unknown error";
            throw new InvalidOperationException($"TurboJPEG: {message}");
        }
    }

    [LibraryImport(Lib)]
    private static partial nint tj3Init(int initType);

    [LibraryImport(Lib)]
    private static partial void tj3Destroy(nint handle);

    [LibraryImport(Lib)]
    private static partial byte* tj3GetErrorStr(nint handle);

    [LibraryImport(Lib)]
    private static partial int tj3Set(nint handle, int param, int value);

    [LibraryImport(Lib)]
    private static partial void* tj3Alloc(nuint bytes);

    [LibraryImport(Lib)]
    private static partial void tj3Free(void* buffer);

    [LibraryImport(Lib)]
    private static partial nuint tj3JPEGBufSize(int width, int height, int jpegSubsamp);

    [LibraryImport(Lib)]
    private static partial int tj3Compress8(nint handle, byte* srcBuf, int width, int pitch, int height, int pixelFormat, byte** jpegBuf, nuint* jpegSize);
}

/// <summary>Skia's built-in JPEG encoder (also libjpeg-turbo inside). Allocates per frame; kept as a fallback and for comparison.</summary>
public sealed class SkiaJpegEncoder : IJpegEncoder
{
    private byte[] _last = [];

    public string Name => "skia";

    public ReadOnlySpan<byte> Encode(SKBitmap bitmap, int quality)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
        _last = data.ToArray();
        return _last;
    }

    public void Dispose()
    {
    }
}
