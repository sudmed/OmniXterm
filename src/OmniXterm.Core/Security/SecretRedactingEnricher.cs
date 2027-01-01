using OmniXterm.Contracts.Security;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace OmniXterm.Core.Security;

public sealed class SecretRedactingEnricher : ILogEventEnricher
{
    private readonly ISecretRedactor _redactor;

    public SecretRedactingEnricher(ISecretRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        _redactor = redactor;
    }

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        foreach (var kvp in logEvent.Properties.ToArray())
        {
            var redacted = RedactValue(kvp.Value, _redactor);
            if (!ReferenceEquals(redacted, kvp.Value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(kvp.Key, redacted));
            }
        }
    }

    internal static LogEventPropertyValue RedactValue(LogEventPropertyValue value, ISecretRedactor redactor) => value switch
    {
        ScalarValue scalar => RedactScalar(scalar, redactor),
        SequenceValue seq => RedactSequence(seq, redactor),
        StructureValue structure => RedactStructure(structure, redactor),
        DictionaryValue dict => RedactDictionary(dict, redactor),
        _ => value,
    };

    private static ScalarValue RedactScalar(ScalarValue scalar, ISecretRedactor redactor)
    {
        if (scalar.Value is null)
        {
            return scalar;
        }

        if (scalar.Value is string text)
        {
            return RedactScalarString(scalar, text, redactor);
        }

        if (scalar.Value.GetType().IsPrimitive || scalar.Value is decimal)
        {
            return scalar;
        }

        var rendered = scalar.Value.ToString();
        if (string.IsNullOrEmpty(rendered))
        {
            return scalar;
        }

        return RedactScalarString(scalar, rendered, redactor);
    }

    private static ScalarValue RedactScalarString(
        ScalarValue original,
        string text,
        ISecretRedactor redactor)
    {
        var sanitized = redactor.Redact(text);
        return string.Equals(sanitized, text, StringComparison.Ordinal)
            ? original
            : new ScalarValue(sanitized);
    }

    private static SequenceValue RedactSequence(SequenceValue sequence, ISecretRedactor redactor)
    {
        var changed = false;
        var elements = new LogEventPropertyValue[sequence.Elements.Count];
        for (var i = 0; i < elements.Length; i++)
        {
            var orig = sequence.Elements[i];
            var next = RedactValue(orig, redactor);
            elements[i] = next;
            changed |= !ReferenceEquals(orig, next);
        }

        return changed ? new SequenceValue(elements) : sequence;
    }

    private static StructureValue RedactStructure(StructureValue structure, ISecretRedactor redactor)
    {
        var changed = false;
        var props = new LogEventProperty[structure.Properties.Count];
        for (var i = 0; i < props.Length; i++)
        {
            var orig = structure.Properties[i];
            var next = RedactValue(orig.Value, redactor);
            if (!ReferenceEquals(orig.Value, next))
            {
                props[i] = new LogEventProperty(orig.Name, next);
                changed = true;
            }
            else
            {
                props[i] = orig;
            }
        }

        return changed ? new StructureValue(props, structure.TypeTag) : structure;
    }

    private static DictionaryValue RedactDictionary(DictionaryValue dictionary, ISecretRedactor redactor)
    {
        var changed = false;
        var entries = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dictionary.Elements.Count);
        foreach (var kvp in dictionary.Elements)
        {
            var nextKey = RedactScalar(kvp.Key, redactor);
            var nextVal = RedactValue(kvp.Value, redactor);
            changed |= !ReferenceEquals(kvp.Key, nextKey) || !ReferenceEquals(kvp.Value, nextVal);
            entries.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(nextKey, nextVal));
        }

        return changed ? new DictionaryValue(entries) : dictionary;
    }
}

public sealed class SecretRedactingSink : ILogEventSink, IDisposable
{
    private readonly ILogEventSink _innerSink;
    private readonly ISecretRedactor _redactor;

    public SecretRedactingSink(ILogEventSink innerSink, ISecretRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(innerSink);
        ArgumentNullException.ThrowIfNull(redactor);
        _innerSink = innerSink;
        _redactor = redactor;
    }

    public void Dispose() => (_innerSink as IDisposable)?.Dispose();

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var template = RedactTemplate(logEvent.MessageTemplate, _redactor);
        var properties = logEvent.Properties
            .Select(kvp => new LogEventProperty(kvp.Key, SecretRedactingEnricher.RedactValue(kvp.Value, _redactor)))
            .ToArray();
        var exception = RedactException(logEvent.Exception, _redactor);

        var sanitized = new LogEvent(logEvent.Timestamp, logEvent.Level, exception, template, properties);
        _innerSink.Emit(sanitized);
    }

    private static MessageTemplate RedactTemplate(MessageTemplate template, ISecretRedactor redactor)
    {
        var changed = false;
        var tokens = new List<MessageTemplateToken>();
        foreach (var token in template.Tokens)
        {
            if (token is TextToken textToken)
            {
                var redacted = redactor.Redact(textToken.Text);
                if (!string.Equals(redacted, textToken.Text, StringComparison.Ordinal))
                {
                    tokens.Add(new TextToken(redacted));
                    changed = true;
                    continue;
                }
            }

            tokens.Add(token);
        }

        return changed ? new MessageTemplate(redactor.Redact(template.Text), tokens) : template;
    }

    private static Exception? RedactException(Exception? exception, ISecretRedactor redactor)
    {
        if (exception is null)
        {
            return null;
        }

        var message = redactor.Redact(exception.Message);
        var details = redactor.Redact(exception.ToString());
        if (string.Equals(message, exception.Message, StringComparison.Ordinal) &&
            string.Equals(details, exception.ToString(), StringComparison.Ordinal))
        {
            return exception;
        }

        return new RedactedLogException(message, details);
    }

    private sealed class RedactedLogException(string message, string redactedToString) : Exception(message)
    {
        public override string ToString() => redactedToString;
    }
}
