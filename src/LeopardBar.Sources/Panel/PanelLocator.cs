using Microsoft.Win32;

namespace LeopardBar.Sources.Panel;

/// <summary>
/// Finds the panel's COM port without WMI (WMI's COM interop does not work under NativeAOT).
/// <c>HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_33C3&amp;PID_xxxx&amp;MI_00\*\Device Parameters\PortName</c> maps the
/// device to its port name, and <c>HKLM\HARDWARE\DEVICEMAP\SERIALCOMM</c> lists the ports that exist right now.
/// Both keys are readable without administrator rights. A lookup costs a few registry reads.
/// </summary>
public static class PanelLocator
{
    public static string? FindPortName()
    {
        HashSet<string> present = PresentPorts();
        if (present.Count == 0)
        {
            return null;
        }

        foreach (ushort pid in PanelUsbIds.ProductIds)
        {
            string path = $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{PanelUsbIds.VendorId:X4}&PID_{pid:X4}&MI_00";
            using RegistryKey? device = Registry.LocalMachine.OpenSubKey(path);
            if (device is null)
            {
                continue;
            }

            foreach (string instance in device.GetSubKeyNames())
            {
                using RegistryKey? parameters = device.OpenSubKey(instance + @"\Device Parameters");
                if (parameters?.GetValue("PortName") is string port && present.Contains(port))
                {
                    return port;
                }
            }
        }

        return null;
    }

    private static HashSet<string> PresentPorts()
    {
        var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using RegistryKey? map = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (map is null)
        {
            return ports;
        }

        foreach (string name in map.GetValueNames())
        {
            if (map.GetValue(name) is string port)
            {
                ports.Add(port);
            }
        }

        return ports;
    }
}
