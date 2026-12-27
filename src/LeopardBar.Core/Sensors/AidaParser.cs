namespace LeopardBar.Core.Sensors;

/// <summary>One reading from AIDA64 shared memory.</summary>
/// <param name="Group">Element name in the shared memory text: sys, temp, fan, duty, volt, curr, pwr.</param>
public sealed record AidaReading(string Group, string Id, string Label, string Value);

/// <summary>
/// Parses the text in the <c>AIDA64_SensorValues</c> shared memory block:
/// a sequence of <c>&lt;group&gt;&lt;id&gt;..&lt;/id&gt;&lt;label&gt;..&lt;/label&gt;&lt;value&gt;..&lt;/value&gt;&lt;/group&gt;</c>
/// elements with no root element. Parsed by hand because the text is not a valid XML document.
/// </summary>
public static class AidaParser
{
    public static List<AidaReading> Parse(ReadOnlySpan<char> text)
    {
        var readings = new List<AidaReading>();
        int pos = 0;
        while (pos < text.Length)
        {
            int open = text[pos..].IndexOf('<');
            if (open < 0)
            {
                break;
            }

            open += pos;
            int close = text[open..].IndexOf('>');
            if (close < 0)
            {
                break;
            }

            close += open;
            string group = text[(open + 1)..close].ToString();
            string endTag = "</" + group + ">";
            int end = text[close..].IndexOf(endTag.AsSpan(), StringComparison.Ordinal);
            if (group.Length == 0 || group[0] == '/' || end < 0)
            {
                pos = close + 1;
                continue;
            }

            end += close;
            ReadOnlySpan<char> body = text[(close + 1)..end];
            readings.Add(new AidaReading(group, Inner(body, "id"), Inner(body, "label"), Inner(body, "value")));
            pos = end + endTag.Length;
        }

        return readings;
    }

    private static string Inner(ReadOnlySpan<char> body, string tag)
    {
        string open = "<" + tag + ">";
        int start = body.IndexOf(open.AsSpan(), StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        start += open.Length;
        int end = body[start..].IndexOf(("</" + tag + ">").AsSpan(), StringComparison.Ordinal);
        return end < 0 ? string.Empty : body.Slice(start, end).ToString();
    }
}
