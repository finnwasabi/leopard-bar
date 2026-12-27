namespace LeopardBar.Sources;

/// <summary>USB identity of the Jungle Leopard 9.16" panel.</summary>
public static class PanelUsbIds
{
    public const ushort VendorId = 0x33C3;

    /// <summary>Jungle Leopard model id, plus the vendor's generic id it may also report.</summary>
    public static readonly IReadOnlyList<ushort> ProductIds = [0x7792, 0x7788];
}
