using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class SafeYamlEventReader
{
    private const int MaxNestingDepth = 64;
    private readonly Parser _parser;

    public SafeYamlEventReader(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _parser = new Parser(new Scanner(reader, skipComments: true));
    }

    public ParsingEvent? Current => _parser.Current;

    public bool MoveNext()
    {
        bool moved;
        try
        {
            moved = _parser.MoveNext();
        }
        catch (YamlException ex)
        {
            throw new InvalidDataException(
                $"Invalid sessions.yaml syntax at line {ex.Start.Line}, column {ex.Start.Column}: {ex.Message}",
                ex);
        }

        if (moved && _parser.Current is not null)
        {
            ValidateNoAnchorOrAlias(_parser.Current);
        }

        return moved;
    }

    public Scalar ReadScalar(string context)
    {
        if (_parser.Current is not Scalar scalar)
        {
            throw new InvalidDataException($"Expected YAML scalar for {context}.");
        }

        MoveNext();
        return scalar;
    }

    public bool TryConsumeNullScalar()
    {
        if (_parser.Current is Scalar scalar && SessionYamlScalarParser.IsNull(scalar))
        {
            MoveNext();
            return true;
        }

        return false;
    }

    public void Expect<TEvent>(string context)
        where TEvent : ParsingEvent
    {
        if (_parser.Current is not TEvent)
        {
            throw new InvalidDataException($"Expected YAML {typeof(TEvent).Name} for {context}.");
        }

        MoveNext();
    }

    public void SkipValue()
    {
        if (_parser.Current is null)
        {
            return;
        }

        int depth = 0;
        do
        {
            ParsingEvent current = _parser.Current;
            if (current is MappingStart or SequenceStart)
            {
                depth++;
                if (depth > MaxNestingDepth)
                {
                    throw new InvalidDataException(
                        $"YAML nesting depth exceeds maximum allowed limit of {MaxNestingDepth}.");
                }
            }
            else if (current is MappingEnd or SequenceEnd)
            {
                depth--;
            }

            if (!MoveNext() && depth > 0)
            {
                throw new InvalidDataException("Unexpected end of YAML stream while skipping nested node.");
            }
        }
        while (depth > 0);
    }

    private static void ValidateNoAnchorOrAlias(ParsingEvent parsingEvent)
    {
        if (parsingEvent is AnchorAlias alias)
        {
            throw new InvalidDataException(
                $"YAML alias '*{alias.Value}' is forbidden in sessions.yaml (anchors and aliases are disabled).");
        }

        if (parsingEvent is NodeEvent nodeEvent && !nodeEvent.Anchor.IsEmpty)
        {
            throw new InvalidDataException(
                $"YAML anchor '&{nodeEvent.Anchor}' is forbidden in sessions.yaml (anchors and aliases are disabled).");
        }
    }
}
