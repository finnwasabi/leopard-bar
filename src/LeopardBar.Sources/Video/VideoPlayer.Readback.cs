using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Video;

/// <summary>
/// Reading GPU frames back with one staging texture of our own.
/// <para>
/// Locking a GPU sample through <c>IMF2DBuffer</c> makes Media Foundation copy it into a system memory surface that it
/// keeps with that sample, so every sample in the reader's pool ends up with its own CPU copy of a full frame. Measured
/// on theme Xp8G (drawn 1920x824): about 27 MB of shared GPU memory and a working set over the 140 MB budget. Copying the
/// decoded texture into a single staging texture and mapping that keeps one copy, whatever the pool size.
/// </para>
/// Falls back to the <c>IMF2DBuffer</c> path (logged once) when the sample is not a D3D11 texture or a call fails.
/// </summary>
public sealed unsafe partial class VideoPlayer
{
    private static readonly Guid IidDxgiBuffer = new("e7174cfa-1c9e-48b1-8866-626226bfc258");
    private static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    // Decode thread only.
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _staging;
    private int _stagingWidth;
    private int _stagingHeight;
    private uint _stagingFormat;
    private bool _readbackFailed;

    /// <summary>Use the own staging texture (default). False keeps Media Foundation's copy; for comparisons only.</summary>
    public bool OwnReadback { get; set; } = true;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public uint Left;
        public uint Top;
        public uint Front;
        public uint Right;
        public uint Bottom;
        public uint Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public byte* Data;
        public uint RowPitch;
        public uint DepthPitch;
    }

    /// <summary>
    /// Copies a GPU sample's <paramref name="w"/> by <paramref name="h"/> BGRA pixels into <paramref name="dst"/> through
    /// the shared staging texture. Returns false (nothing written) when the buffer is not a D3D11 texture or a step fails.
    /// </summary>
    private bool TryReadBack(IntPtr buffer, int w, int h, byte* dst)
    {
        if (_readbackFailed || !OwnReadback)
        {
            return false;
        }

        IntPtr dxgi = 0, texture = 0;
        try
        {
            Guid iid = IidDxgiBuffer;
            if (Fn<nint, nint, int>(buffer, 0)(buffer, (nint)(&iid), (nint)(&dxgi)) < 0 || dxgi == 0)
            {
                return false; // a system memory sample (software decoding): the 2D buffer path is the right one
            }

            Guid texIid = IidTexture2D;
            uint subresource;
            if (Fn<nint, nint, int>(dxgi, 3)(dxgi, (nint)(&texIid), (nint)(&texture)) < 0 || texture == 0
                || Fn<nint, int>(dxgi, 4)(dxgi, (nint)(&subresource)) < 0)
            {
                return Fail("the sample has no D3D11 texture");
            }

            TextureDesc desc;
            ((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, void>)Slot(texture, 10))(texture, &desc); // GetDesc
            if (desc.Width < w || desc.Height < h)
            {
                return false; // a frame from before a size change; the caller drops it
            }

            if (_d3dContext == 0)
            {
                IntPtr device = 0, context = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(texture, 3))(texture, &device); // GetDevice
                if (device == 0)
                {
                    return Fail("the texture has no device");
                }

                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(device, 40))(device, &context); // GetImmediateContext
                if (context == 0)
                {
                    Release(device);
                    return Fail("no immediate context");
                }

                _d3dDevice = device;
                _d3dContext = context;
            }

            if (_staging == 0 || _stagingWidth != w || _stagingHeight != h || _stagingFormat != desc.Format)
            {
                Release(_staging);
                _staging = 0;
                var staging = new TextureDesc
                {
                    Width = (uint)w,
                    Height = (uint)h,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = desc.Format,
                    SampleCount = 1,
                    Usage = 3, // D3D11_USAGE_STAGING
                    CpuAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
                };
                IntPtr created = 0;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Slot(_d3dDevice, 5))(_d3dDevice, &staging, 0, &created);
                if (hr < 0 || created == 0)
                {
                    return Fail($"CreateTexture2D 0x{hr:X8}");
                }

                _staging = created;
                _stagingWidth = w;
                _stagingHeight = h;
                _stagingFormat = desc.Format;
            }

            // CopySubresourceRegion(dst, dstSub, x, y, z, src, srcSub, box): only the visible part, not the decoder's padding.
            var box = new Box { Right = (uint)w, Bottom = (uint)h, Back = 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Slot(_d3dContext, 46))(
                _d3dContext, _staging, 0, 0, 0, 0, texture, subresource, &box);

            MappedSubresource mapped;
            int mapHr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MappedSubresource*, int>)Slot(_d3dContext, 14))(
                _d3dContext, _staging, 0, 1 /* D3D11_MAP_READ */, 0, &mapped);
            if (mapHr < 0 || mapped.Data == null)
            {
                return Fail($"Map 0x{mapHr:X8}");
            }

            try
            {
                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    Buffer.MemoryCopy(mapped.Data + ((long)y * mapped.RowPitch), dst + ((long)y * rowBytes), rowBytes, rowBytes);
                }
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(_d3dContext, 15))(_d3dContext, _staging, 0); // Unmap
            }

            return true;
        }
        finally
        {
            Release(texture);
            Release(dxgi);
        }
    }

    private bool Fail(string why)
    {
        _readbackFailed = true;
        Log?.Invoke($"video: {Path.GetFileName(_path)}: own GPU read back off ({why}); using Media Foundation's copy");
        return false;
    }

    /// <summary>Releases the staging texture and the device references (decode thread, when it ends).</summary>
    private void ReleaseReadback()
    {
        Release(_staging);
        Release(_d3dContext);
        Release(_d3dDevice);
        _staging = _d3dContext = _d3dDevice = 0;
    }
}
