using System.Text;

namespace LeopardBar.Agent;

/// <summary>
/// Reads newline terminated lines like <see cref="StreamReader.ReadLineAsync(CancellationToken)"/>, but stops a line at
/// <c>maxChars</c>: a client that never sends a newline cannot grow the agent's memory without bound.
/// </summary>
internal sealed class BoundedLineReader(TextReader reader, int maxChars)
{
    private readonly char[] _buffer = new char[4096];
    private readonly StringBuilder _line = new();
    private int _pos;
    private int _len;

    /// <summary>The next line without its line break, or null at the end of the stream.</summary>
    /// <exception cref="IOException">The line is longer than the limit.</exception>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        _line.Clear();
        while (true)
        {
            if (_pos == _len)
            {
                _len = await reader.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                _pos = 0;
                if (_len == 0)
                {
                    return _line.Length > 0 ? _line.ToString() : null;
                }
            }

            int newline = Array.IndexOf(_buffer, '\n', _pos, _len - _pos);
            int end = newline < 0 ? _len : newline;
            _line.Append(_buffer, _pos, end - _pos);
            _pos = newline < 0 ? _len : newline + 1;
            if (_line.Length > maxChars)
            {
                throw new IOException($"IPC line longer than {maxChars} characters.");
            }

            if (newline >= 0)
            {
                if (_line.Length > 0 && _line[^1] == '\r')
                {
                    _line.Length--;
                }

                return _line.ToString();
            }
        }
    }
}
