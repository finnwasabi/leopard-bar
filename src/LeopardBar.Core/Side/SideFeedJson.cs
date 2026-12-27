using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeopardBar.Core.Side;

/// <summary>
/// What a side column command prints: one JSON object. Every part is optional; see docs/SIDE-COLUMN.md for the format.
/// </summary>
public sealed class SideFeedJson
{
    /// <summary>One line at the bottom of the column.</summary>
    public string? Status { get; set; }

    /// <summary>Draws the line red.</summary>
    public bool Alert { get; set; }

    /// <summary>Up to four pictures with a caption, newest first.</summary>
    public List<SideTileJson>? Tiles { get; set; }

    /// <summary>Weather from the command, instead of the forecast the agent can fetch for a location.</summary>
    public WeatherJson? Weather { get; set; }

    public static SideFeedJson? Parse(string json) => JsonSerializer.Deserialize(json, SideJsonContext.Default.SideFeedJson);
}

public sealed class SideTileJson
{
    public string Id { get; set; } = string.Empty;

    public string? Label { get; set; }

    /// <summary>Unix seconds, drawn as a time beside the label.</summary>
    public double? Time { get; set; }

    /// <summary>Base64 JPEG or PNG. Leave it out for an id the command was told is known.</summary>
    public string? Image { get; set; }
}

public sealed class WeatherJson
{
    public double Temp { get; set; }

    /// <summary>WMO weather code.</summary>
    public int Code { get; set; }

    public int IsDay { get; set; } = 1;

    /// <summary>The current hour first, then the next ones.</summary>
    public List<WeatherHourJson> Hours { get; set; } = [];
}

public sealed class WeatherHourJson
{
    /// <summary>Local "HH:mm".</summary>
    public string Time { get; set; } = string.Empty;

    public double Temp { get; set; }

    /// <summary>Chance of rain in percent.</summary>
    public int? Rain { get; set; }

    public int Code { get; set; }

    public int IsDay { get; set; } = 1;
}

/// <summary>The parts of an Open-Meteo forecast the column uses.</summary>
public sealed class OpenMeteoJson
{
    public OpenMeteoCurrent? Current { get; set; }

    public OpenMeteoHourly? Hourly { get; set; }

    public static WeatherJson? Parse(string json)
    {
        OpenMeteoJson? f = JsonSerializer.Deserialize(json, OpenMeteoContext.Default.OpenMeteoJson);
        if (f?.Current is not { } now)
        {
            return null;
        }

        var weather = new WeatherJson { Temp = now.Temperature2m, Code = now.WeatherCode, IsDay = now.IsDay };
        if (f.Hourly is { } h)
        {
            int count = new[] { h.Time.Count, h.Temperature2m.Count, h.WeatherCode.Count, h.IsDay.Count }.Min();
            for (int i = 0; i < count; i++)
            {
                weather.Hours.Add(new WeatherHourJson
                {
                    Time = h.Time[i].Length >= 16 ? h.Time[i][11..16] : h.Time[i],
                    Temp = h.Temperature2m[i],
                    Rain = i < h.PrecipitationProbability.Count ? h.PrecipitationProbability[i] : null,
                    Code = h.WeatherCode[i],
                    IsDay = h.IsDay[i],
                });
            }
        }

        return weather;
    }
}

public sealed class OpenMeteoCurrent
{
    [JsonPropertyName("temperature_2m")]
    public double Temperature2m { get; set; }

    public int WeatherCode { get; set; }

    public int IsDay { get; set; }
}

public sealed class OpenMeteoHourly
{
    public List<string> Time { get; set; } = [];

    [JsonPropertyName("temperature_2m")]
    public List<double> Temperature2m { get; set; } = [];

    public List<int?> PrecipitationProbability { get; set; } = [];

    public List<int> WeatherCode { get; set; } = [];

    public List<int> IsDay { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(SideFeedJson))]
internal sealed partial class SideJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(OpenMeteoJson))]
internal sealed partial class OpenMeteoContext : JsonSerializerContext;
