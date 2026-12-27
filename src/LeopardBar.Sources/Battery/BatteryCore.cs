using System.Runtime.InteropServices;
using System.Text;

namespace LeopardBar.Sources.Battery;

/// <summary>
/// P/Invoke to <c>battery-core.dll</c> (BatteryHub's device layer, see <c>native/battery-core/README.md</c>).
/// Keep one instance for the life of the process and call <see cref="PollJson"/> from one thread: some drivers keep HID
/// handles open between polls. A poll can block for a few seconds.
/// </summary>
public static unsafe partial class BatteryCore
{
    private const string Lib = "battery-core";

    public static int AbiVersion => bh_abi_version();

    /// <summary>Returns BatteryHub's <c>--json</c> array for one poll of every device.</summary>
    public static string PollJson()
    {
        int capacity = 16 * 1024;
        while (true)
        {
            byte[] buffer = new byte[capacity];
            int n;
            fixed (byte* p = buffer)
            {
                n = bh_poll_json(p, buffer.Length);
            }

            if (n >= 0)
            {
                return Encoding.UTF8.GetString(buffer, 0, n);
            }

            if (n == -1 || -n <= capacity)
            {
                throw new InvalidOperationException("battery-core failed to poll devices.");
            }

            capacity = -n;
        }
    }

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int bh_abi_version();

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int bh_poll_json(byte* buffer, int capacity);
}
