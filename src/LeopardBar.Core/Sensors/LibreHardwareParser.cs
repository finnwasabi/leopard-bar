using System.Globalization;
using System.Text.Json;

namespace LeopardBar.Core.Sensors;

/// <summary>
/// Reads the JSON of LibreHardwareMonitor's own web server (Options, Remote Web Server, Run): a tree of computer,
/// hardware, sensor type and sensor. A sensor carries a type and a value with its unit, such as "45.0 °C".
/// </summary>
public static class LibreHardwareParser
{
    public static List<NamedReading> Parse(string json)
    {
        var list = new List<NamedReading>();
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        Walk(doc.RootElement, string.Empty, string.Empty, list);
        return list;
    }

    private static void Walk(JsonElement node, string parent, string grandparent, List<NamedReading> list)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string text = Text(node, "Text");
        if (Text(node, "SensorId").Length > 0 && Number(Text(node, "Value")) is { } value)
        {
            // Sensors sit under a type node ("Temperatures"), which sits under the hardware.
            ReadingKind kind = Text(node, "Type") switch
            {
                "Temperature" => ReadingKind.Temperature,
                "Voltage" => ReadingKind.Voltage,
                "Fan" => ReadingKind.Fan,
                "Power" => ReadingKind.Power,
                "Clock" => ReadingKind.Clock,
                "Load" => ReadingKind.Load,
                "SmallData" => ReadingKind.Memory,
                _ => ReadingKind.Other,
            };
            if (kind != ReadingKind.Other)
            {
                bool fahrenheit = kind == ReadingKind.Temperature && Text(node, "Value").EndsWith('F');
                list.Add(new NamedReading(grandparent, text, kind, fahrenheit ? (value - 32) / 1.8 : value));
            }
        }

        if (node.TryGetProperty("Children", out JsonElement children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                Walk(child, text, parent, list);
            }
        }
    }

    private static string Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;

    /// <summary>"45.0 °C" or "45,0 °C" (the program formats numbers for its own language).</summary>
    private static double? Number(string text)
    {
        int end = text.IndexOf(' ', StringComparison.Ordinal);
        string number = (end < 0 ? text : text[..end]).Replace(',', '.');
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
    }
}
