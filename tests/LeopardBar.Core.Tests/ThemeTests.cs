using LeopardBar.Core.State;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public class ZipCryptoReaderTests
{
    private static byte[] Sample() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample-theme.ht"));

    [Fact]
    public void ReadAll_ZipCryptoPackage_DecryptsAndChecksCrc()
    {
        List<ZipEntryData> outer = ZipCryptoReader.ReadAll(Sample(), "ht");

        ZipEntryData temp = Assert.Single(outer);
        Assert.Equal("temp.zip", temp.Name);
        List<ZipEntryData> inner = ZipCryptoReader.ReadAll(temp.Data);
        Assert.Contains(inner, e => e.Name.EndsWith(".json", StringComparison.Ordinal));
        Assert.Contains(inner, e => e.Name == "bg.png" && e.Data.Length > 8);
    }

    [Fact]
    public void ReadAll_WrongPassword_Throws()
    {
        Assert.Throws<InvalidDataException>(() => ZipCryptoReader.ReadAll(Sample(), "nope"));
    }

    [Fact]
    public void ReadAll_NoPassword_Throws()
    {
        Assert.Throws<InvalidDataException>(() => ZipCryptoReader.ReadAll(Sample()));
    }

    [Fact]
    public void Crc32_KnownValue()
    {
        Assert.Equal(0xCBF43926u, ZipCryptoReader.Crc32("123456789"u8));
    }
}

public class HtImporterTests
{
    private static HtImport Import() =>
        HtImporter.ImportPackage(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample-theme.ht")));

    [Fact]
    public void ImportPackage_PaintOrderIsReversedV8Order()
    {
        // V8 sorts the top level to t1,d1,d2,a1,p1,g1,x1,u1 (checked with node); the first is on top, so paint order is
        // reversed. x1 has an unknown type and is dropped.
        HtImport import = Import();

        Assert.Equal(["u1", "g1", "p1", "a1", "d2", "d1", "t1"], import.Theme.Layers.Select(l => l.Id));
        ThemeLayer group = import.Theme.Layers.Single(l => l.Id == "g1");
        Assert.Equal(["m1", "b1"], group.Children!.Select(l => l.Id));
    }

    [Fact]
    public void ImportPackage_MapsWidgetsAndStyles()
    {
        HtImport import = Import();
        Dictionary<string, ThemeLayer> byId = Flat(import.Theme.Layers).ToDictionary(l => l.Id);

        Assert.Equal(1920, import.Theme.Width);
        Assert.Equal("bg.png", import.Theme.Background.Media);
        Assert.Equal(LayerType.Text, byId["t1"].Type);
        Assert.Equal("Comic Sans MS", byId["t1"].Font!.Family);
        Assert.True(byId["t1"].Font!.Bold && byId["t1"].Font!.Italic);

        ThemeLayer value = byId["d1"];
        Assert.Equal(LayerType.Value, value.Type);
        Assert.Equal("cpu.temp", value.Key);
        Assert.Equal("°C", value.Unit);
        Assert.Equal("right", value.Align);
        Assert.Equal((2f, 1.5f, 10f, -5f), (value.ScaleX, value.ScaleY, value.Tx, value.Ty));
        Assert.Equal("#00FF0080", value.Color);
        Assert.Equal("HH:mm:ss", byId["d2"].Format);

        ThemeLayer ring = byId["a1"];
        Assert.Equal(LayerType.Ring, ring.Type);
        Assert.Equal(75, ring.GapDegree); // Ant Design default for a dashboard without gapDegree
        Assert.Equal(FillKind.Gradient, ring.Fill);
        Assert.Equal((1.5f, 1.5f), (ring.ScaleX, ring.ScaleY));

        Assert.Equal(FillKind.Steps, byId["p1"].Fill);
        Assert.Equal("mem.usage", byId["p1"].Key);
        Assert.Equal(FillKind.Gradient, byId["b1"].Fill);
        Assert.Equal("to right", byId["b1"].GradientDirection);

        // "media" keeps the image aspect ratio: its height is dropped.
        Assert.Null(byId["m1"].Height);
        Assert.Equal("vendor.no_such_key", byId["u1"].Key);
        Assert.Contains(import.Theme.Origin!.Warnings, w => w.Contains("weird", StringComparison.Ordinal));
        Assert.Contains(import.Theme.Origin!.Warnings, w => w.Contains("no_such_key", StringComparison.Ordinal));
        Assert.True(import.Assets.ContainsKey("icon.png"));
        Assert.NotNull(import.Preview);
    }

    [Theory]
    [InlineData("255,128,0,0.5", "#FF800080")]
    [InlineData("0,0,0,1", "#000000FF")]
    [InlineData("rgba(10,20,30,0)", "#0A141E00")]
    [InlineData("12,34", null)]
    [InlineData("", null)]
    public void Color_ConvertsVendorRgba(string input, string? expected)
    {
        Assert.Equal(expected, HtImporter.Color(input));
    }

    [Fact]
    public void V8Sort_MixedIndexes_MatchesNode()
    {
        // From theme 1747035694000_QYbk: 19 elements without index, then indexes 12, 2, 3, 7, 8, 9, 13. Expected order is
        // what Node 20 (V8) returns for (a, b) => a.index - b.index on the same input.
        var items = Enumerable.Range(0, 19).Select(i => ((double?)null, i)).Concat(
            new double?[] { 12, 2, 3, 7, 8, 9, 13 }.Select((v, i) => (v, 19 + i))).ToList();

        HtImporter.V8Sort(items, (a, b) => (a.Item1 ?? double.NaN) - (b.Item1 ?? double.NaN));

        Assert.Equal([.. Enumerable.Range(0, 19), 20, 21, 22, 23, 24, 19, 25], items.Select(x => x.Item2));
    }

    [Fact]
    public void V8Sort_AllIndexed_SortsAscending()
    {
        var items = new List<double> { 5, 1, 4, 2, 3 };
        HtImporter.V8Sort(items, (a, b) => a - b);
        Assert.Equal([1, 2, 3, 4, 5], items);
    }

    private static IEnumerable<ThemeLayer> Flat(IEnumerable<ThemeLayer> layers) =>
        layers.SelectMany(l => l.Children is { } c ? Flat(c).Prepend(l) : [l]);
}

public class DataKeysTests
{
    [Theory]
    [InlineData("YYYY/MM/DD HH:mm:ss", "2026/11/24 09:05:07")]
    [InlineData("HH:mm", "09:05")]
    [InlineData("MM/DD", "11/24")]
    [InlineData("YYYY/MM/DD h:mm:ss A", "2026/11/24 9:05:07 AM")]
    public void MomentToDotNet_FormatsLikeMoment(string moment, string expected)
    {
        var t = new DateTimeOffset(2026, 11, 24, 9, 5, 7, TimeSpan.Zero);
        Assert.Equal(expected, t.ToString(DataKeys.MomentToDotNet(moment), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Resolve_ReadsSystemAndDevices()
    {
        var state = new AppState
        {
            System = new SystemSnapshot { Source = "t", CpuTempC = 51.6, RamUsedMb = 8192, RamTotalMb = 32768, NetDownKBps = 2048 },
            Devices = new([new DeviceBattery { Key = "incott:522C", Name = "Mouse", Kind = PeripheralKind.Mouse, Percent = 12 }]),
        };
        DateTimeOffset now = DateTimeOffset.UnixEpoch;

        Assert.Equal(51.6, DataKeys.Resolve("cpu.temp", state, now).Number);
        Assert.Equal(24, DataKeys.Resolve("mem.free", state, now).Number);
        Assert.Equal(2, DataKeys.Resolve("net.down", state, now).Number);
        Assert.Equal(12, DataKeys.Resolve("device.incott:522C.battery", state, now).Number);
        Assert.Equal(12, DataKeys.Resolve("device.mouse.battery", state, now).Number);
        Assert.False(DataKeys.Resolve("gpu.temp", state, now).HasValue);
        Assert.Equal("52", DataKeys.FormatNumber(51.6, 0));
    }
}
