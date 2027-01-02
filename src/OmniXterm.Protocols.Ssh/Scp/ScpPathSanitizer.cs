using System.Globalization;
using OmniXterm.Contracts.Protocols;
using Renci.SshNet;

namespace OmniXterm.Protocols.Ssh.Scp;

public static class ScpPathSanitizer
{
    private static readonly IRemotePathTransformation Transformation = RemotePathTransformation.ShellQuote;

    public static IRemotePathTransformation RequiredTransformation => Transformation;

    public static string QuoteRemotePath(string remotePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        if (remotePath.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("SCP remote path must not contain null characters.", nameof(remotePath));
        }

        return Transformation.Transform(remotePath);
    }

    public static string ValidateRawRemotePath(string remotePath)
    {
        string validated = ValidateControlCharacters(remotePath);
        return validated.StartsWith('-') ? "./" + validated : validated;
    }

    public static string SanitizeDirectScpSourcePath(string sourcePath)
    {
        string safe = ValidateRawRemotePath(sourcePath);
        if (!safe.StartsWith('/'))
        {
            int colonIndex = safe.IndexOf(':');
            int slashIndex = safe.IndexOf('/');
            if (colonIndex >= 0 && (slashIndex < 0 || colonIndex < slashIndex))
            {
                safe = "./" + safe;
            }
        }

        return safe;
    }

    public static string BuildDirectHostToHostScpCommand(
        string sourcePath,
        RemoteHostEndpoint destinationEndpoint,
        string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(destinationEndpoint);
        string safeSource = SanitizeDirectScpSourcePath(sourcePath);
        string safeDestination = ValidateRawRemotePath(destinationPath);
        ValidateHost(destinationEndpoint.Host);
        ValidateUsername(destinationEndpoint.Username);

        if (destinationEndpoint.Port is < 1 or > 65_535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(destinationEndpoint),
                destinationEndpoint.Port,
                "Destination SSH port must be between 1 and 65535.");
        }

        string quotedSource = QuoteRemotePath(safeSource);
        string hostToken = destinationEndpoint.Host.Contains(':', StringComparison.Ordinal)
            && !destinationEndpoint.Host.StartsWith('[')
            ? $"[{destinationEndpoint.Host}]"
            : destinationEndpoint.Host;

        string targetSpec = $"{destinationEndpoint.Username}@{hostToken}:{safeDestination}";
        string quotedTarget = QuoteRemotePath(targetSpec);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"scp -o BatchMode=yes -P {destinationEndpoint.Port} -- {quotedSource} {quotedTarget}");
    }

    private static string ValidateControlCharacters(string remotePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        if (remotePath.IndexOf('\0') >= 0
            || remotePath.IndexOf('\r') >= 0
            || remotePath.IndexOf('\n') >= 0)
        {
            throw new ArgumentException(
                "SCP remote path must not contain null or newline characters.",
                nameof(remotePath));
        }

        return remotePath;
    }

    private static void ValidateHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (host.StartsWith('-'))
        {
            throw new ArgumentException("Destination host must not begin with '-'.", nameof(host));
        }

        foreach (char c in host)
        {
            bool valid = char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':' or '[' or ']';
            if (!valid)
            {
                throw new ArgumentException(
                    $"Destination host contains disallowed character '{c}'.",
                    nameof(host));
            }
        }
    }

    private static void ValidateUsername(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (username.StartsWith('-'))
        {
            throw new ArgumentException("Destination username must not begin with '-'.", nameof(username));
        }

        foreach (char c in username)
        {
            bool valid = char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+' or '@';
            if (!valid)
            {
                throw new ArgumentException(
                    $"Destination username contains disallowed character '{c}'.",
                    nameof(username));
            }
        }
    }
}
