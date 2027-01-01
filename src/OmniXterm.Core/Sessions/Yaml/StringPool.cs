namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class StringPool
{
    private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _spanLookup;

    public StringPool()
    {
        _spanLookup = _strings.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public string Intern(string value)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        if (_strings.Count >= 4096)
        {
            return _strings.TryGetValue(value, out string? existing) ? existing : value;
        }

        if (_strings.TryGetValue(value, out string? cached))
        {
            return cached;
        }

        _strings[value] = value;
        return value;
    }

    public string Intern(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        if (_spanLookup.TryGetValue(span, out string? cached))
        {
            return cached;
        }

        string created = span.ToString();
        if (_strings.Count < 4096)
        {
            _strings[created] = created;
        }

        return created;
    }
}
