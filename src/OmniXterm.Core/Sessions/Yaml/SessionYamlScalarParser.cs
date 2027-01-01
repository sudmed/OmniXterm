using System.Globalization;
using OmniXterm.Contracts.Sessions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class SessionYamlScalarParser
{
    public static bool IsNull(Scalar scalar)
    {
        if (scalar.Style != ScalarStyle.Plain)
        {
            return !scalar.Tag.IsEmpty &&
                   !scalar.Tag.IsNonSpecific &&
                   scalar.Tag.Value.Equals("tag:yaml.org,2002:null", StringComparison.Ordinal);
        }

        string value = scalar.Value;
        if (value.Length == 0 ||
            value.Equals("~", StringComparison.Ordinal) ||
            value.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !scalar.Tag.IsEmpty &&
               !scalar.Tag.IsNonSpecific &&
               scalar.Tag.Value.Equals("tag:yaml.org,2002:null", StringComparison.Ordinal);
    }

    public static string ParseString(Scalar scalar, StringPool? pool = null) =>
        pool is not null ? pool.Intern(scalar.Value) : scalar.Value;

    public static string? ParseNullableString(Scalar scalar, StringPool? pool = null) =>
        IsNull(scalar) ? null : ParseString(scalar, pool);

    public static string? ParseNotes(Scalar scalar)
    {
        if (IsNull(scalar))
        {
            return null;
        }

        string value = scalar.Value;
        if (scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded)
        {
            if (value.EndsWith("\r\n", StringComparison.Ordinal))
            {
                return value[..^2];
            }

            if (value.EndsWith('\n'))
            {
                return value[..^1];
            }
        }

        return value;
    }

    public static bool ParseBool(Scalar scalar)
    {
        string value = scalar.Value;
        if (value.Equals("true", StringComparison.Ordinal))
        {
            return true;
        }

        if (value.Equals("false", StringComparison.Ordinal))
        {
            return false;
        }

        if (bool.TryParse(value, out bool parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML boolean value '{value}'.");
    }

    public static bool? ParseNullableBool(Scalar scalar) =>
        IsNull(scalar) ? null : ParseBool(scalar);

    public static int ParseInt(Scalar scalar)
    {
        if (int.TryParse(scalar.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML integer value '{scalar.Value}'.");
    }

    public static int? ParseNullableInt(Scalar scalar) =>
        IsNull(scalar) ? null : ParseInt(scalar);

    public static double? ParseNullableDouble(Scalar scalar)
    {
        if (IsNull(scalar))
        {
            return null;
        }

        if (double.TryParse(scalar.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML floating-point value '{scalar.Value}'.");
    }

    public static ProtocolType ParseProtocol(Scalar scalar)
    {
        string value = scalar.Value;
        return value switch
        {
            "Ssh" => ProtocolType.Ssh,
            "Sftp" => ProtocolType.Sftp,
            "Ftp" => ProtocolType.Ftp,
            "Ftps" => ProtocolType.Ftps,
            "Telnet" => ProtocolType.Telnet,
            "Rdp" => ProtocolType.Rdp,
            "Vnc" => ProtocolType.Vnc,
            "Serial" => ProtocolType.Serial,
            "Wsl" => ProtocolType.Wsl,
            "LocalShell" => ProtocolType.LocalShell,
            "DockerExec" => ProtocolType.DockerExec,
            "KubernetesExec" => ProtocolType.KubernetesExec,
            "Mosh" => ProtocolType.Mosh,
            "Xdmcp" => ProtocolType.Xdmcp,
            "Rsh" => ProtocolType.Rsh,
            _ => ParseProtocolFallback(value),
        };
    }

    public static DateTimeOffset ParseTimestamp(Scalar scalar)
    {
        if (DateTimeOffset.TryParse(
                scalar.Value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid ISO-8601 timestamp '{scalar.Value}' in recent_sessions.");
    }

    private static ProtocolType ParseProtocolFallback(string value)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
            Enum.TryParse(value, ignoreCase: true, out ProtocolType protocol) &&
            Enum.IsDefined(protocol))
        {
            return protocol;
        }

        throw new InvalidDataException($"Unsupported protocol value '{value}'.");
    }
}
