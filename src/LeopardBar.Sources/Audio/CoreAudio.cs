using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Audio;

/// <summary>
/// Reads render endpoints through Windows Core Audio (IMMDeviceEnumerator, IMMDevice, IPropertyStore) with raw vtable
/// calls. NativeAOT-safe: no COM interop marshalling and no WinRT collections (CsWinRT could not pass a string list to
/// <c>DeviceInformation.CreateFromIdAsync</c> under NativeAOT).
/// Endpoint ids look like <c>{0.0.0.00000000}.{guid}</c>, the same ids SteelSeries Sonar reports.
/// </summary>
public static unsafe partial class CoreAudio
{
    private const int ClsctxAll = 0x17;
    private const uint CoinitMultithreaded = 0x0;
    private const ushort VtLpwstr = 31;
    private const ushort VtBlob = 65;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");

    // PKEY_Device_FriendlyName and PKEY_AudioEngine_DeviceFormat (shared-mode WAVEFORMATEX).
    private static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly PropertyKey DeviceFormat = new(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);

    public sealed record Endpoint(string Id, string Name, byte[]? Format);

    /// <summary>The default multimedia render endpoint, or null when there is none.</summary>
    public static Endpoint? DefaultRender() => WithEnumerator(e =>
    {
        nint device;
        // GetDefaultAudioEndpoint(eRender = 0, eMultimedia = 1, out device)
        int hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(e, 4))(e, 0, 1, &device);
        return hr < 0 ? null : ReadAndRelease(device);
    });

    /// <summary>The endpoint with this id, or null when it does not exist.</summary>
    public static Endpoint? Get(string id) => WithEnumerator(e =>
    {
        nint device;
        int hr;
        fixed (char* pId = id)
        {
            // GetDevice(id, out device)
            hr = ((delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(e, 5))(e, pId, &device);
        }

        return hr < 0 ? null : ReadAndRelease(device);
    });

    private static Endpoint? WithEnumerator(Func<nint, Endpoint?> body)
    {
        int init = CoInitializeEx(0, CoinitMultithreaded);
        nint enumerator = 0;
        try
        {
            Guid clsid = ClsidMMDeviceEnumerator;
            Guid iid = IidIMMDeviceEnumerator;
            int hr = CoCreateInstance(&clsid, 0, ClsctxAll, &iid, &enumerator);
            return hr < 0 ? null : body(enumerator);
        }
        finally
        {
            if (enumerator != 0)
            {
                Release(enumerator);
            }

            // S_OK (0) or S_FALSE (1): this call initialized COM on the thread and must balance it.
            if (init is 0 or 1)
            {
                CoUninitialize();
            }
        }
    }

    private static Endpoint? ReadAndRelease(nint device)
    {
        nint store = 0;
        try
        {
            char* rawId;
            // IMMDevice::GetId
            if (((delegate* unmanaged[Stdcall]<nint, char**, int>)Slot(device, 5))(device, &rawId) < 0)
            {
                return null;
            }

            string id = new(rawId);
            CoTaskMemFree(rawId);

            // IMMDevice::OpenPropertyStore(STGM_READ = 0)
            if (((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Slot(device, 4))(device, 0, &store) < 0)
            {
                return new Endpoint(id, id, null);
            }

            string name = ReadString(store, FriendlyName) ?? id;
            byte[]? format = ReadBlob(store, DeviceFormat);
            return new Endpoint(id, name, format);
        }
        finally
        {
            if (store != 0)
            {
                Release(store);
            }

            Release(device);
        }
    }

    private static string? ReadString(nint store, PropertyKey key)
    {
        PropVariant v = default;
        try
        {
            return GetValue(store, key, &v) && v.Type == VtLpwstr && v.Pointer != 0 ? new string((char*)v.Pointer) : null;
        }
        finally
        {
            _ = PropVariantClear(&v);
        }
    }

    private static byte[]? ReadBlob(nint store, PropertyKey key)
    {
        PropVariant v = default;
        try
        {
            if (!GetValue(store, key, &v) || v.Type != VtBlob)
            {
                return null;
            }

            // VT_BLOB: ULONG cbSize at offset 8, BYTE* pBlobData at offset 16 (x64).
            uint size = (uint)(v.Pointer & 0xFFFFFFFF);
            return size is 0 or > 4096 || v.Pointer2 == 0 ? null : new ReadOnlySpan<byte>((void*)v.Pointer2, (int)size).ToArray();
        }
        finally
        {
            _ = PropVariantClear(&v);
        }
    }

    private static bool GetValue(nint store, PropertyKey key, PropVariant* value) =>
        // IPropertyStore::GetValue(key, out value)
        ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)Slot(store, 5))(store, &key, value) >= 0;

    private static nint Slot(nint comObject, int index) => (*(nint**)comObject)[index];

    private static void Release(nint comObject) => ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(comObject, 2))(comObject);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        public readonly Guid FormatId = formatId;
        public readonly uint PropertyId = propertyId;
    }

    /// <summary>PROPVARIANT on x64: VARTYPE + 3 reserved WORDs, then a 16-byte union.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Pointer;
        public nint Pointer2;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, int context, Guid* iid, nint* instance);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(void* memory);

    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(PropVariant* value);
}
