using System.Text;
using LeopardBar.Core.Audio;
using LeopardBar.Core.Devices;
using LeopardBar.Core.Protocol;
using LeopardBar.Core.Sensors;

namespace LeopardBar.Core.Tests;

public class AidaParserTests
{
    [Fact]
    public void Parse_RealSnapshot_ReadsEveryReading()
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "aida-sensorvalues.txt"));

        List<AidaReading> readings = AidaParser.Parse(text);

        Assert.Equal(63, readings.Count);
        Assert.Contains(readings, r => r is { Group: "sys", Id: "SCPUUTI", Label: "CPU Utilization" });
        Assert.Contains(readings, r => r is { Group: "temp", Id: "TGPU1HOT", Label: "GPU Hotspot" });
        Assert.Contains(readings, r => r is { Group: "pwr", Id: "PGPU1" });
        Assert.All(readings, r => Assert.False(string.IsNullOrEmpty(r.Value)));
    }

    [Fact]
    public void Parse_IgnoresTruncatedTail()
    {
        List<AidaReading> readings = AidaParser.Parse("<sys><id>SCPUUTI</id><label>CPU Utilization</label><value>8</value></sys><temp><id>TC");

        AidaReading only = Assert.Single(readings);
        Assert.Equal("8", only.Value);
    }
}

public class SonarParserTests
{
    private const string Redirections = """
        [{"id":"aux","deviceId":"{0.0.0.00000000}.{aaaa}","isRunning":true},
         {"id":"chat","deviceId":"{0.0.0.00000000}.{bbbb}","isRunning":true},
         {"id":"game","deviceId":"{0.0.0.00000000}.{bbbb}","isRunning":true},
         {"id":"media","deviceId":"{0.0.0.00000000}.{BBBB}","isRunning":true},
         {"id":"mic","deviceId":"{0.0.1.00000000}.{cccc}","isRunning":true}]
        """;

    private const string Devices = """
        [{"id":"{0.0.0.00000000}.{aaaa}","friendlyName":"Speakers (Realtek High Definition Audio)","dataFlow":"render","role":"none"},
         {"id":"{0.0.0.00000000}.{bbbb}","friendlyName":"Speakers (Headset 3)","dataFlow":"render","role":"none"},
         {"id":"{0.0.1.00000000}.{cccc}","friendlyName":"Microphone (HyperX SoloCast 2)","dataFlow":"capture","role":"none"}]
        """;

    [Fact]
    public void ActiveOutput_FollowsMediaChannel_CaseInsensitiveIds()
    {
        SonarDevice? output = SonarParser.ActiveOutput(SonarParser.ParseRedirections(Redirections), SonarParser.ParseDevices(Devices));

        Assert.Equal("Speakers (Headset 3)", output?.FriendlyName);
    }

    [Fact]
    public void ParseWebServerAddress_ReadsNestedValue()
    {
        const string subApps = """{"subApps":{"sonar":{"isEnabled":true,"metadata":{"webServerAddress":"http://127.0.0.1:54962"}}}}""";

        Assert.Equal("http://127.0.0.1:54962", SonarParser.ParseWebServerAddress(subApps));
    }
}

public class DsxParserTests
{
    [Fact]
    public void ParseListDevices_SplitsSevenFields_AliasMayContainSeparator()
    {
        const string text = "00:11:22:33:44:55 - Profile A - Discharging - 80% - BLUETOOTH - DUALSENSE - Player - One\n";

        DsxDevice d = Assert.Single(DsxParser.ParseListDevices(text));

        Assert.Equal("00:11:22:33:44:55", d.Mac);
        Assert.Equal(80, d.BatteryPercent);
        Assert.Equal("Player - One", d.Name);
    }

    [Fact]
    public void ParseListDevices_RealShape_ReadsBothControllers()
    {
        const string text = "00:11:22:33:44:55 - Player One - Discharging - 40 - BLUETOOTH - DUALSENSE - Pad One\r\n"
            + "66:77:88:99:AA:BB - Player Two - Discharging - 60 - BLUETOOTH - DUALSENSE - Pad Two";

        List<DsxDevice> devices = DsxParser.ParseListDevices(text);

        Assert.Equal([40, 60], devices.Select(d => d.BatteryPercent ?? -1));
        Assert.Equal("Pad One", devices[0].Name);
        Assert.Equal("DUALSENSE", devices[1].DeviceType);
    }

    [Fact]
    public void ParseListDevices_NoDevicesMessage_IsEmpty()
    {
        Assert.Empty(DsxParser.ParseListDevices("No devices connected."));
    }
}

public class PanelReplyTests
{
    private static byte[] Reply(byte op, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        int len = body.Length + 7;
        var frame = new List<byte> { 0x55, 0xAA, (byte)len, (byte)(len >> 8), op };
        frame.AddRange(body);
        ushort sum = Checksum.Sum16(frame.ToArray());
        frame.Add((byte)sum);
        frame.Add((byte)(sum >> 8));
        return [.. frame];
    }

    [Fact]
    public void TryTake_SkipsGarbage_ThenParsesInfo()
    {
        byte[] buffer = [0x00, 0x13, .. Reply(0x06, """{"data":{"width":462,"height":1920,"angle":270,"version":"3.2","model":"x","brightness":80}}""")];

        Assert.True(PanelReply.TryTake(buffer, out int consumed, out byte op, out string json));
        Assert.Equal(buffer.Length, consumed);
        Assert.Equal(0x06, op);
        PanelInfo? info = PanelReply.ParseInfo(json);
        Assert.NotNull(info);
        Assert.Equal((462, 1920, 270), (info.Width, info.Height, info.Angle));
        Assert.True(info.UsesLengthHeader);
    }

    [Fact]
    public void TryTake_IncompleteFrame_WaitsForMore()
    {
        byte[] full = Reply(0x11, "{}");

        Assert.False(PanelReply.TryTake(full.AsSpan(0, full.Length - 1), out int consumed, out _, out _));
        Assert.Equal(0, consumed);
    }
}

public class ImageFrameTests
{
    [Fact]
    public void Wrap_PrefixesLengthAndAppendsSum()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

        byte[] frame = ImageFrame.Wrap(jpeg);

        Assert.Equal(new byte[] { 4, 0, 0, 0, 0xFF, 0xD8, 0xFF, 0xD9 }, frame[..8]);
        Assert.Equal(Checksum.Sum16(frame.AsSpan(0, 8)), (ushort)(frame[8] | (frame[9] << 8)));
    }
}

public class JpegSanitizerTests
{
    private static byte[] Segment(byte marker, int payload) =>
        [0xFF, marker, (byte)((payload + 2) >> 8), (byte)(payload + 2), .. new byte[payload]];

    [Fact]
    public void Strip_DropsMetadataSegments_KeepsDecoderSegments()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xE0, 14), .. Segment(0xE1, 30), .. Segment(0xE2, 20), .. Segment(0xDB, 67),
            .. Segment(0xC0, 15), .. Segment(0xC4, 31), .. Segment(0xED, 10), .. Segment(0xDA, 10), 0x12, 0x34, 0xFF, 0xD9];

        byte[] clean = JpegSanitizer.Strip(jpeg);

        Assert.Equal(new byte[] { 0xE0, 0xDB, 0xC0, 0xC4, 0xDA }, JpegSanitizer.Markers(clean).ToArray());
        Assert.Equal(new byte[] { 0x12, 0x34, 0xFF, 0xD9 }, clean[^4..]);
    }

    [Fact]
    public void Strip_RejectsProgressive()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xC2, 15), .. Segment(0xDA, 10), 0xFF, 0xD9];

        Assert.Throws<FormatException>(() => JpegSanitizer.Strip(jpeg));
    }
}
