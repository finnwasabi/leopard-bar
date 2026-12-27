using LeopardBar.Sources.Audio;

namespace LeopardBar.Sources.Tests;

public class AudioFormatTests
{
    [Fact]
    public void ParseFormat_Extensible_UsesValidBits()
    {
        // WAVEFORMATEXTENSIBLE: tag FFFE, 2 ch, 48000 Hz, container 32 bit, 24 valid bits.
        byte[] wfx = new byte[40];
        BitConverter.GetBytes((ushort)0xFFFE).CopyTo(wfx, 0);
        BitConverter.GetBytes((ushort)2).CopyTo(wfx, 2);
        BitConverter.GetBytes(48000).CopyTo(wfx, 4);
        BitConverter.GetBytes((ushort)32).CopyTo(wfx, 14);
        BitConverter.GetBytes((ushort)22).CopyTo(wfx, 16);
        BitConverter.GetBytes((ushort)24).CopyTo(wfx, 18);

        Assert.Equal((48000, 24, 2), AudioOutputReader.ParseFormat(wfx));
    }

    [Fact]
    public void ParseFormat_PlainPcm_UsesBitsPerSample()
    {
        byte[] wfx = new byte[18];
        BitConverter.GetBytes((ushort)1).CopyTo(wfx, 0);
        BitConverter.GetBytes((ushort)2).CopyTo(wfx, 2);
        BitConverter.GetBytes(44100).CopyTo(wfx, 4);
        BitConverter.GetBytes((ushort)16).CopyTo(wfx, 14);

        Assert.Equal((44100, 16, 2), AudioOutputReader.ParseFormat(wfx));
        Assert.Equal((null, null, null), AudioOutputReader.ParseFormat(null));
    }
}
