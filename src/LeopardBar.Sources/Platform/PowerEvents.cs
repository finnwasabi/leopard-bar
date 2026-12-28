using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Platform;

/// <summary>
/// Suspend and resume notifications through <c>PowerRegisterSuspendResumeNotification</c>, and the state of the displays
/// through <c>PowerSettingRegisterNotification</c>, both with a callback, so no window is needed. The callback runs on a
/// system thread: handlers must only signal and return.
/// </summary>
public sealed unsafe partial class PowerEvents : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint PbtApmSuspend = 0x4;
    private const uint PbtApmResumeSuspend = 0x7;
    private const uint PbtApmResumeAutomatic = 0x12;
    private const uint PbtPowerSettingChange = 0x8013;

    /// <summary>GUID_CONSOLE_DISPLAY_STATE: 0 off, 1 on, 2 dimmed.</summary>
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    private readonly GCHandle _self;
    private readonly nint _registration;
    private readonly nint _parameters;
    private readonly nint _displayRegistration;
    private volatile bool _displaysOff;

    public PowerEvents()
    {
        _self = GCHandle.Alloc(this);
        _parameters = Marshal.AllocHGlobal(sizeof(DeviceNotifySubscribeParameters));
        var p = (DeviceNotifySubscribeParameters*)_parameters;
        p->Callback = &OnPowerEvent;
        p->Context = GCHandle.ToIntPtr(_self);
        uint result = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, _parameters, out _registration);
        if (result != 0)
        {
            Marshal.FreeHGlobal(_parameters);
            _self.Free();
            throw new InvalidOperationException($"PowerRegisterSuspendResumeNotification failed with {result}.");
        }

        // Windows answers with the current state at once. Without this registration the panel just stays on.
        if (PowerSettingRegisterNotification(ConsoleDisplayState, DeviceNotifyCallback, _parameters, out _displayRegistration) != 0)
        {
            _displayRegistration = 0;
        }
    }

    public event Action? Suspending;

    public event Action? Resumed;

    /// <summary>Raised when Windows turns the displays off (true) or on (false).</summary>
    public event Action<bool>? DisplaysOffChanged;

    /// <summary>Whether Windows has the displays turned off now. Dimmed counts as on.</summary>
    public bool DisplaysOff => _displaysOff;

    /// <summary>False when Windows refused to report the state of the displays.</summary>
    public bool ReportsDisplays => _displayRegistration != 0;

    public void Dispose()
    {
        if (_displayRegistration != 0)
        {
            _ = PowerSettingUnregisterNotification(_displayRegistration);
        }

        _ = PowerUnregisterSuspendResumeNotification(_registration);
        Marshal.FreeHGlobal(_parameters);
        _self.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnPowerEvent(nint context, uint type, nint setting)
    {
        if (GCHandle.FromIntPtr(context).Target is PowerEvents self)
        {
            if (type == PbtApmSuspend)
            {
                self.Suspending?.Invoke();
            }
            else if (type is PbtApmResumeAutomatic or PbtApmResumeSuspend)
            {
                self.Resumed?.Invoke();
            }
            else if (type == PbtPowerSettingChange && setting != 0)
            {
                var change = (PowerBroadcastSetting*)setting;
                if (change->PowerSetting == ConsoleDisplayState && change->DataLength >= sizeof(uint))
                {
                    bool off = change->Data == 0;
                    if (off != self._displaysOff)
                    {
                        self._displaysOff = off;
                        self.DisplaysOffChanged?.Invoke(off);
                    }
                }
            }
        }

        return 0;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRegisterSuspendResumeNotification(uint flags, nint recipient, out nint registrationHandle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerUnregisterSuspendResumeNotification(nint registrationHandle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingRegisterNotification(in Guid setting, uint flags, nint recipient, out nint registrationHandle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingUnregisterNotification(nint registrationHandle);

    /// <summary>POWERBROADCAST_SETTING with the 4 byte value that the display state has.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public uint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNotifySubscribeParameters
    {
        public delegate* unmanaged[Stdcall]<nint, uint, nint, uint> Callback;
        public nint Context;
    }
}
