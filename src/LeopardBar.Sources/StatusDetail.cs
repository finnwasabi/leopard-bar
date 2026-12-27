using System.Text;

namespace LeopardBar.Sources;

/// <summary>Helpers for the one-line details sources report on their status.</summary>
public static class StatusDetail
{
    /// <summary>
    /// True when two details say the same thing apart from their numbers ("poll 41 ms" and "poll 38 ms"), so a change worth
    /// a log line ("Windows only" to "AIDA64", "DSX is not running" to "2 controller(s)") is told apart from a new reading.
    /// </summary>
    public static bool SameShape(string a, string b) => string.Equals(Shape(a), Shape(b), StringComparison.Ordinal);

    private static string Shape(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool inNumber = false;
        foreach (char c in text)
        {
            bool digit = char.IsAsciiDigit(c) || (inNumber && c is '.' or ',');
            if (digit)
            {
                if (!inNumber)
                {
                    sb.Append('#');
                }
            }
            else
            {
                sb.Append(c);
            }

            inNumber = digit;
        }

        return sb.ToString();
    }
}
