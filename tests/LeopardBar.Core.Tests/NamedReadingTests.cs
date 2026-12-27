using System.Buffers.Binary;
using System.Text;
using LeopardBar.Core.Sensors;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Tests;

public class NamedReadingTests
{
    private const int SensorSize = 264 + 128, ReadingSize = 316 + 144;

    private static byte[] HwInfoBlock((uint Kind, uint Sensor, string Label, string Unit, double Value)[] readings, params string[] sensors)
    {
        var block = new byte[48 + (SensorSize * sensors.Length) + (ReadingSize * readings.Length)];
        void U(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(at), v);
        U(0, 0x53695748);
        U(20, 48);
        U(24, SensorSize);
        U(28, (uint)sensors.Length);
        U(32, (uint)(48 + (SensorSize * sensors.Length)));
        U(36, ReadingSize);
        U(40, (uint)readings.Length);
        for (int i = 0; i < sensors.Length; i++)
        {
            Encoding.Latin1.GetBytes(sensors[i], block.AsSpan(48 + (i * SensorSize) + 8));
        }

        for (int i = 0; i < readings.Length; i++)
        {
            int at = 48 + (SensorSize * sensors.Length) + (i * ReadingSize);
            U(at, readings[i].Kind);
            U(at + 4, readings[i].Sensor);
            Encoding.Latin1.GetBytes(readings[i].Label, block.AsSpan(at + 12));
            Encoding.Latin1.GetBytes(readings[i].Unit, block.AsSpan(at + 268));
            BinaryPrimitives.WriteDoubleLittleEndian(block.AsSpan(at + 284), readings[i].Value);
        }

        return block;
    }

    [Fact]
    public void ReadsHwInfo()
    {
        byte[] block = HwInfoBlock(
            [(1, 0, "Core Temperatures", "°C", 40), (1, 0, "CPU (Tctl/Tdie)", "°C", 61.5), (5, 0, "CPU Package Power", "W", 88), (1, 1, "GPU Temperature", "°F", 122), (3, 1, "GPU Fan", "RPM", 0)],
            "CPU [#0]: AMD Ryzen 7 5700G with Radeon Graphics", "GPU [#0]: NVIDIA GeForce RTX 4070");
        SystemSnapshot s = NamedReadingMapper.Map("HWiNFO", HwInfoParser.Parse(block));
        Assert.Equal(61.5, s.CpuTempC);
        Assert.Equal(88, s.CpuPowerW);
        Assert.Equal(50, s.GpuTempC!.Value, 6);
        Assert.Equal(0, s.GpuFanRpm);
        Assert.Null(s.GpuHotspotC);
    }

    [Fact]
    public void BrokenHwInfoBlocksGiveNothing()
    {
        byte[] block = HwInfoBlock([(1, 9, "CPU", "°C", 40)], "CPU");
        Assert.Empty(HwInfoParser.Parse(block)); // the reading names a sensor that is not there
        for (int length = 0; length < block.Length; length += 7)
        {
            Assert.Empty(HwInfoParser.Parse(block.AsSpan(0, length)));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(40), uint.MaxValue);
        Assert.Empty(HwInfoParser.Parse(block));
        BinaryPrimitives.WriteUInt32LittleEndian(block, 0x44414544); // "DEAD": HWiNFO closed
        Assert.Empty(HwInfoParser.Parse(block));
    }

    [Fact]
    public void ReadsLibreHardwareMonitor()
    {
        const string Json = """
            {"id":0,"Text":"Sensor","Children":[{"id":1,"Text":"MY-PC","Children":[
              {"id":2,"Text":"AMD Ryzen 7 5700G with Radeon Graphics","Children":[
                {"id":3,"Text":"Temperatures","Children":[{"id":4,"Text":"Core (Tctl/Tdie)","Value":"61,5 °C","SensorId":"/amdcpu/0/temperature/2","Type":"Temperature","Children":[]}]}]},
              {"id":5,"Text":"NVIDIA GeForce RTX 4070","Children":[
                {"id":6,"Text":"Load","Children":[{"id":7,"Text":"GPU Core","Value":"37.0 %","SensorId":"/gpu/0/load/0","Type":"Load","Children":[]}]},
                {"id":8,"Text":"Temperatures","Children":[{"id":9,"Text":"GPU Hot Spot","Value":"64.2 °C","SensorId":"/gpu/0/temperature/2","Type":"Temperature","Children":[]},
                  {"id":10,"Text":"GPU Core","Value":"-","SensorId":"/gpu/0/temperature/0","Type":"Temperature","Children":[]}]}]}]}]}
            """;
        SystemSnapshot s = NamedReadingMapper.Map("LibreHardwareMonitor", LibreHardwareParser.Parse(Json));
        Assert.Equal(61.5, s.CpuTempC);
        Assert.Equal(37, s.GpuPercent);
        Assert.Equal(64.2, s.GpuHotspotC);
        Assert.Null(s.GpuTempC);
    }
}
