using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LeopardBar.Sources.Video;

/// <summary>
/// One-time scaled copies of oversized theme videos. Some vendor backgrounds are wider than the GPU's H.264 decoder
/// accepts (4488x1080 against a 4096 limit), so Media Foundation quietly decodes them on the CPU: about 7 % of the
/// machine and 550 MB for theme BkuN even after scaling the output. A copy encoded at the drawn size plays on the GPU's
/// video engine like any other theme video. Copies live in <see cref="CacheDirectory"/>, keyed by the source file, its
/// size and write time, and the target size, so editing the theme or replacing the file makes a new one.
/// <para>
/// Only files above the hardware limit are copied: re-encoding costs some detail (SSIM 0.973 against the direct path for
/// theme Xp8G, which the GPU decodes fine), while for BkuN the copy scores 0.983 and saves the CPU decode.
/// </para>
/// </summary>
public sealed unsafe partial class VideoPlayer
{
    /// <summary>A copy is made when the file has at least this many times the pixels of the drawn size.</summary>
    private const double CopyAreaRatio = 1.5;

    /// <summary>
    /// Largest H.264 frame GPU decoders commonly accept (level 5.1: 4096x2304). Larger files are decoded on the CPU by
    /// Media Foundation without any error, which is why this is a size rule rather than a check of the decoder in use.
    /// </summary>
    private const int HardwareMaxWidth = 4096, HardwareMaxHeight = 2304;

    /// <summary>The drawn size must stay the same this long (the editor resizes layers live) before a copy is made.</summary>
    private static readonly TimeSpan CopyAfterStable = TimeSpan.FromSeconds(3);

    private static readonly Guid MtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MtAvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MtInterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    /// <summary>
    /// Color description copied from the source to the copy. Without it the copy is read back as BT.601 (Media Foundation's
    /// guess below 720 lines) while the vendor files are BT.709: theme BkuN came out 6 levels darker.
    /// </summary>
    private static readonly (Guid Key, uint Default)[] ColorKeys =
    [
        (new("3e23d450-2c75-4d25-a00e-b91670d12327"), 1), // MF_MT_YUV_MATRIX: BT.709
        (new("c21b8ee5-b956-4071-8daf-325edf5cab11"), 2), // MF_MT_VIDEO_NOMINAL_RANGE: 16..235
        (new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), 2), // MF_MT_VIDEO_PRIMARIES: BT.709
        (new("5fb0fce9-be5c-4935-a811-ec838f8eed93"), 5), // MF_MT_TRANSFER_FUNCTION: BT.709
    ];

    private static readonly Guid CodecRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static readonly Guid CodecQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");

    /// <summary>Encoder quality, 0 to 100 (CODECAPI_AVEncCommonQuality).</summary>
    public static uint CopyQuality { get; set; } = 100;

    private static readonly Guid VideoFormatNv12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private static readonly Guid VideoFormatH264 = new("34363248-0000-0010-8000-00AA00389B71");

    /// <summary>Folder for scaled copies; null (the default) turns copies off.</summary>
    public static string? CacheDirectory { get; set; }

    /// <summary>The cached copy's path for <paramref name="source"/> at <paramref name="width"/> by <paramref name="height"/>.</summary>
    public static string CopyPath(string cacheDirectory, string source, int width, int height, int maxFps)
    {
        var info = new FileInfo(source);
        string key = FormattableString.Invariant($"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{width}x{height}@{maxFps}");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        return Path.Combine(cacheDirectory, $"{Path.GetFileNameWithoutExtension(source)}-{width}x{height}-{hash}.mp4");
    }

    /// <summary>
    /// Writes <paramref name="source"/> scaled to <paramref name="width"/> by <paramref name="height"/> (even numbers), at most
    /// <paramref name="maxFps"/> frames per second, as H.264 MP4 to <paramref name="destination"/>. Media Foundation's own
    /// decoder, scaler and encoder, no audio. The file appears only when complete.
    /// </summary>
    public static bool Transcode(string source, string destination, int width, int height, int maxFps, Func<bool> cancelled, out string? error)
    {
        ArgumentNullException.ThrowIfNull(cancelled);
        error = null;
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $"{Path.GetFileNameWithoutExtension(destination)}.{Environment.ProcessId}.tmp.mp4");
        IntPtr attrs = 0, reader = 0, writer = 0, outType = 0, inType = 0, encoding = 0;
        bool written = false;
        try
        {
            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                Check(MFStartup(MfVersion, 1), "MFStartup");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Check(MFCreateAttributes(out attrs, 1), "MFCreateAttributes");
            SetUInt32(attrs, ReaderAdvancedVideoProcessing, 1);
            Check(MFCreateSourceReaderFromURL(Path.GetFullPath(source), attrs, out reader), "MFCreateSourceReaderFromURL");
            Fn<uint, int, int>(reader, 4)(reader, AllStreams, 0);
            Fn<uint, int, int>(reader, 4)(reader, FirstVideoStream, 1);
            (uint rateNum, uint rateDen, uint[] color) = NativeFormat(reader);
            if (!SetOutputType(reader, width, height, VideoFormatNv12, color))
            {
                error = $"the decoder cannot output NV12 at {width}x{height}";
                return false;
            }

            double sourceFps = rateDen == 0 ? 30 : (double)rateNum / rateDen;
            int fps = (int)Math.Round(Math.Min(sourceFps, Math.Clamp(maxFps, 1, 60)));
            long minTicks = TimeSpan.TicksPerSecond / fps;

            Check(MFCreateSinkWriterFromURL(temp, 0, 0, out writer), "MFCreateSinkWriterFromURL");
            Check(MFCreateMediaType(out outType), "MFCreateMediaType");
            SetGuid(outType, MtMajorType, MediaTypeVideo);
            SetGuid(outType, MtSubtype, VideoFormatH264);
            // The encoder needs a bitrate on its output type; in quality mode (below) it is only a hint.
            SetUInt32(outType, MtAvgBitrate, (uint)Math.Clamp(width * (long)height * fps * 3 / 5, 1_000_000, 40_000_000));
            SetVideoBasics(outType, width, height, fps);
            SetColor(outType, color);
            uint stream;
            Check(Fn<IntPtr, nint, int>(writer, 3)(writer, outType, (nint)(&stream)), "AddStream");

            Check(MFCreateMediaType(out inType), "MFCreateMediaType");
            SetGuid(inType, MtMajorType, MediaTypeVideo);
            SetGuid(inType, MtSubtype, VideoFormatNv12);
            SetVideoBasics(inType, width, height, fps);
            SetColor(inType, color);

            // Encoder settings (ICodecAPI keys): constant quality instead of the default bitrate mode, which left fine
            // detail visibly softer (eyelashes in theme Xp8G) at any bitrate tried.
            Check(MFCreateAttributes(out encoding, 2), "MFCreateAttributes");
            SetUInt32(encoding, CodecRateControlMode, 3 /* eAVEncCommonRateControlMode_Quality */);
            SetUInt32(encoding, CodecQuality, CopyQuality);
            Check(Fn<uint, IntPtr, IntPtr, int>(writer, 4)(writer, stream, inType, encoding), "SetInputMediaType");
            Check(Fn<int>(writer, 5)(writer), "BeginWriting");

            long first = -1, last = long.MinValue;
            int frames = 0;
            while (!cancelled())
            {
                uint index, flags;
                long ts;
                IntPtr sample = 0;
                Check(Fn<uint, uint, nint, nint, nint, nint, int>(reader, 9)(reader, FirstVideoStream, 0, (nint)(&index), (nint)(&flags), (nint)(&ts), (nint)(&sample)), "ReadSample");
                try
                {
                    if ((flags & StreamError) != 0)
                    {
                        error = "the file has a decoding error";
                        return false;
                    }

                    if ((flags & EndOfStream) != 0)
                    {
                        break;
                    }

                    if (sample == 0 || (last != long.MinValue && ts - last < minTicks - (TimeSpan.TicksPerMillisecond * 2)))
                    {
                        continue;
                    }

                    first = first < 0 ? ts : first;
                    last = ts;
                    Check(Fn<long, int>(sample, 36)(sample, ts - first), "SetSampleTime");
                    Check(Fn<long, int>(sample, 38)(sample, minTicks), "SetSampleDuration");
                    Check(Fn<uint, IntPtr, int>(writer, 6)(writer, stream, sample), "WriteSample");
                    frames++;
                }
                finally
                {
                    Release(sample);
                }
            }

            if (cancelled() || frames == 0)
            {
                error = frames == 0 ? "no frames" : "cancelled";
                return false;
            }

            Check(Fn<int>(writer, 11)(writer), "Finalize");
            Release(writer);
            writer = 0;
            File.Move(temp, destination, overwrite: true);
            written = true;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            Release(encoding);
            Release(inType);
            Release(outType);
            Release(writer);
            Release(reader);
            Release(attrs);
            if (!written)
            {
                try
                {
                    File.Delete(temp);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static void SetVideoBasics(IntPtr type, int width, int height, int fps)
    {
        SetUInt32(type, MtInterlaceMode, 2 /* progressive */);
        SetUInt64(type, MtFrameSize, ((ulong)(uint)width << 32) | (uint)height);
        SetUInt64(type, MtFrameRate, ((ulong)(uint)fps << 32) | 1);
        SetUInt64(type, MtPixelAspectRatio, (1UL << 32) | 1);
    }

    internal static void SetColor(IntPtr type, uint[] color)
    {
        for (int i = 0; i < ColorKeys.Length; i++)
        {
            SetUInt32(type, ColorKeys[i].Key, color[i]);
        }
    }

    /// <summary>Frame rate and color description of the file's video stream (defaults where the file says nothing).</summary>
    private static (uint Num, uint Den, uint[] Color) NativeFormat(IntPtr reader)
    {
        IntPtr type = 0;
        uint[] color = [.. ColorKeys.Select(c => c.Default)];
        try
        {
            if (Fn<uint, uint, nint, int>(reader, 5)(reader, FirstVideoStream, 0, (nint)(&type)) < 0 || type == 0)
            {
                return (30, 1, color);
            }

            for (int i = 0; i < ColorKeys.Length; i++)
            {
                uint v;
                Guid key = ColorKeys[i].Key;
                if (Fn<nint, nint, int>(type, 7)(type, (nint)(&key), (nint)(&v)) >= 0 && v != 0)
                {
                    color[i] = v;
                }
            }

            ulong rate;
            Guid rateKey = MtFrameRate;
            return Fn<nint, nint, int>(type, 8)(type, (nint)(&rateKey), (nint)(&rate)) < 0 ? (30, 1, color) : ((uint)(rate >> 32), (uint)rate, color);
        }
        finally
        {
            Release(type);
        }
    }

    /// <summary>
    /// Decode thread: starts a copy once the drawn size has been steady for a while and the file is much larger, and
    /// switches the reader to the copy when it is ready. Returns true when the reader changed (the timeline restarts).
    /// </summary>
    private bool UpdateCopy(ref IntPtr reader, IntPtr manager)
    {
        if (CacheDirectory is not { } dir || _step is not null || _copyFailed)
        {
            return false;
        }

        long requested = Interlocked.Read(ref _requested);
        (int w, int h) = OutputSize((int)(requested >> 32), (int)(requested & 0xFFFFFFFF), _nativeWidth, _nativeHeight);
        if (_copyPath is not null)
        {
            if (w == _fileWidth && h == _fileHeight)
            {
                return false;
            }

            // The drawn size changed (editor): back to the original file; a new copy follows once it is steady again.
            return SwitchFile(ref reader, manager, _path, copy: null);
        }

        if (requested == 0 || (_nativeWidth <= HardwareMaxWidth && _nativeHeight <= HardwareMaxHeight)
            || (double)_nativeWidth * _nativeHeight < CopyAreaRatio * w * h)
        {
            return false;
        }

        string path = CopyPath(dir, _path, w, h, _maxFps);
        if (path != _copyChecked)
        {
            // One file check per size, then the copy is opened before the first frame is decoded.
            _copyChecked = path;
            if (File.Exists(path))
            {
                return SwitchFile(ref reader, manager, path, copy: path);
            }
        }

        if (_copyThread is { IsAlive: true } || _requestSince.Elapsed < CopyAfterStable)
        {
            return false;
        }

        if (_copyFor == path && _copyThread is not null && File.Exists(path))
        {
            // The copy thread finished.
            return SwitchFile(ref reader, manager, path, copy: path);
        }

        if (_copyFor != path)
        {
            _copyFor = path;
            string source = _path;
            int fps = _maxFps;
            _copyThread = new Thread(() =>
            {
                var clock = Stopwatch.StartNew();
                if (Transcode(source, path, w, h, fps, () => _stop, out string? error))
                {
                    Log?.Invoke($"video: made a {w}x{h} copy of {Path.GetFileName(source)} in {clock.Elapsed.TotalSeconds:F1} s");
                }
                else if (!_stop)
                {
                    _copyFailed = true;
                    Log?.Invoke($"video: cannot make a {w}x{h} copy of {Path.GetFileName(source)}: {error}");
                }
            })
            { IsBackground = true, Name = "video-copy", Priority = ThreadPriority.Lowest };
            _copyThread.Start();
        }

        return false;
    }

    /// <summary>Opens <paramref name="path"/> in place of the current reader. Keeps the current one when it cannot.</summary>
    private bool SwitchFile(ref IntPtr reader, IntPtr manager, string path, string? copy)
    {
        IntPtr next = TryOpen(path, manager);
        if (next == 0)
        {
            if (copy is not null)
            {
                _copyFailed = true;
                Log?.Invoke($"video: cannot open the copy {Path.GetFileName(copy)}; playing the original");
            }

            return false;
        }

        Release(reader);
        reader = next;
        _copyPath = copy;
        _applied = -1;
        return true;
    }

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);
}
