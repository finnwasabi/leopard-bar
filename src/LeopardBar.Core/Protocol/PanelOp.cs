namespace LeopardBar.Core.Protocol;

/// <summary>
/// The only control opcodes this app may ever send to the panel.
/// Restart (0x01), OTA (0x0C), 0x20, 0x23, file writes and every other flash-writing opcode are
/// deliberately absent: adding one here needs a very good reason and a review: a bad write can brick the panel.
/// </summary>
public enum PanelOp : byte
{
    Brightness = 0x03,
    GetInfo = 0x06,
    Live = 0x11,
}
