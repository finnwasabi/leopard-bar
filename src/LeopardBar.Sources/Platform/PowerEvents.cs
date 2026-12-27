using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Platform;

/// <summary>
/// Suspend and resume notifications through <c>PowerRegisterSuspendResumeNotification</c> with a callback, so no window
/// is needed. The callback runs on a system thread: handlers must only signal and return.
/// </summary>
public sealed unsafe partial class PowerEvents : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint PbtApmSuspend = 0x4;
    private const uint PbtApmResumeSuspend = 0x7;
    private const uint PbtApmResumeAutomatic = 0x12;

    private readonly GCHandle _self;
    private readonly nint _registration;
    private readonly nint _parameters;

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
    }

    public event Action? Suspending;

    public event Action? Resumed;

    public void Dispose()
    {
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
        }

        return 0;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRegisterSuspendResumeNotification(uint flags, nint recipient, out nint registrationHandle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerUnregisterSuspendResumeNotification(nint registrationHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNotifySubscribeParameters
    {
        public delegate* unmanaged[Stdcall]<nint, uint, nint, uint> Callback;
        public nint Context;
    }
}
