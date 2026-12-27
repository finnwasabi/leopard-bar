using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Platform;

/// <summary>
/// Raises <see cref="Arrived"/> when a HID interface whose path contains <c>vendorId</c> appears (a pad turned on over
/// Bluetooth or plugged in, or the virtual pad DSX creates for it), through <c>CM_Register_Notification</c> with a callback,
/// so no window and no polling are needed. The callback runs on a system thread pool thread: handlers must only signal and
/// return. Read only: it never opens the device.
/// </summary>
public sealed unsafe partial class DeviceArrivals : IDisposable
{
    /// <summary>GUID_DEVINTERFACE_HID.</summary>
    private static readonly Guid HidInterface = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private const uint FilterTypeDeviceInterface = 0;
    private const uint ActionDeviceInterfaceArrival = 0;

    private readonly GCHandle _self;
    private readonly nint _registration;
    private readonly string _vendorId;

    /// <param name="vendorId">Four hex digits of the USB vendor id, for example "054C" for Sony.</param>
    public DeviceArrivals(string vendorId)
    {
        _vendorId = vendorId;
        _self = GCHandle.Alloc(this);
        var filter = new NotifyFilter
        {
            Size = (uint)sizeof(NotifyFilter),
            FilterType = FilterTypeDeviceInterface,
            ClassGuid = HidInterface,
        };
        uint result = CM_Register_Notification(&filter, GCHandle.ToIntPtr(_self), &OnNotify, out _registration);
        if (result != 0)
        {
            _self.Free();
            throw new InvalidOperationException($"CM_Register_Notification failed with CONFIGRET {result}.");
        }
    }

    /// <summary>A matching HID interface arrived; the argument is its interface path.</summary>
    public event Action<string>? Arrived;

    public void Dispose()
    {
        // Waits for callbacks in flight, so the handle below is no longer used afterwards.
        _ = CM_Unregister_Notification(_registration);
        _self.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnNotify(nint notification, nint context, uint action, NotifyEventData* data, uint size)
    {
        try
        {
            if (action == ActionDeviceInterfaceArrival && data is not null && size > (uint)sizeof(NotifyEventData)
                && GCHandle.FromIntPtr(context).Target is DeviceArrivals self)
            {
                string path = new((char*)((byte*)data + sizeof(NotifyEventData)));
                if (path.Contains(self._vendorId, StringComparison.OrdinalIgnoreCase))
                {
                    self.Arrived?.Invoke(path);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An exception must not leave an UnmanagedCallersOnly method: that is a fail fast.
        }

        return 0;
    }

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Register_Notification(NotifyFilter* filter, nint context,
        delegate* unmanaged[Stdcall]<nint, nint, uint, NotifyEventData*, uint, uint> callback, out nint notification);

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Unregister_Notification(nint notification);

    /// <summary>CM_NOTIFY_FILTER: 16 bytes of header, then a 400 byte union (the largest member is a 200 WCHAR instance id).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct NotifyFilter
    {
        [FieldOffset(0)]
        public uint Size;

        [FieldOffset(4)]
        public uint Flags;

        [FieldOffset(8)]
        public uint FilterType;

        [FieldOffset(12)]
        public uint Reserved;

        [FieldOffset(16)]
        public Guid ClassGuid;
    }

    /// <summary>CM_NOTIFY_EVENT_DATA up to the interface path, which follows as a null terminated string.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyEventData
    {
        public uint FilterType;
        public uint Reserved;
        public Guid ClassGuid;
    }
}
