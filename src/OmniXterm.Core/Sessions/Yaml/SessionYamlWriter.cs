using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class SessionYamlWriter
{
    public static void Write(TextWriter writer, SessionTreeSnapshot snapshot)
    {
        writer.Write("schema_version: ");
        writer.WriteLine(snapshot.SchemaVersion.ToString(CultureInfo.InvariantCulture));

        WriteFolders(writer, snapshot.Folders);
        WriteSessions(writer, snapshot.Sessions);

        if (snapshot.RecentSessions is { Count: > 0 })
        {
            WriteRecentSessions(writer, snapshot.RecentSessions);
        }
    }

    private static void WriteFolders(TextWriter writer, IReadOnlyList<SessionFolder> folders)
    {
        if (folders.Count == 0)
        {
            writer.WriteLine("folders: []");
            return;
        }

        writer.WriteLine("folders:");
        for (int i = 0; i < folders.Count; i++)
        {
            WriteFolder(writer, folders[i]);
        }
    }

    private static void WriteFolder(TextWriter writer, SessionFolder folder)
    {
        writer.Write("  - id: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, folder.Id);
        writer.WriteLine();

        YamlScalarWriter.WriteNullableStringProp(writer, "    parent_id: ", folder.ParentId);

        writer.Write("    name: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, folder.Name);
        writer.WriteLine();

        YamlScalarWriter.WriteOptionalString(writer, "    ", "color_hex", folder.ColorHex);

        if (folder.IsReadOnly)
        {
            writer.WriteLine("    is_read_only: true");
        }

        if (folder.Overrides is not null && HasAnyOverrides(folder.Overrides))
        {
            writer.WriteLine("    overrides:");
            WriteOverrides(writer, folder.Overrides, "      ");
        }
    }

    private static void WriteSessions(TextWriter writer, IReadOnlyList<SessionDefinition> sessions)
    {
        if (sessions.Count == 0)
        {
            writer.WriteLine("sessions: []");
            return;
        }

        writer.WriteLine("sessions:");
        for (int i = 0; i < sessions.Count; i++)
        {
            WriteSession(writer, sessions[i]);
        }
    }

    private static void WriteSession(TextWriter writer, SessionDefinition session)
    {
        writer.Write("  - id: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, session.Id);
        writer.WriteLine();

        YamlScalarWriter.WriteNullableStringProp(writer, "    folder_id: ", session.FolderId);

        writer.Write("    name: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, session.Name);
        writer.WriteLine();

        writer.Write("    protocol: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, session.Protocol.ToString());
        writer.WriteLine();

        writer.Write("    host: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, session.Host);
        writer.WriteLine();

        writer.Write("    port: ");
        writer.WriteLine(session.Port.ToString(CultureInfo.InvariantCulture));

        if (session.IsFavorite)
        {
            writer.WriteLine("    is_favorite: true");
        }

        if (session.IsReadOnly)
        {
            writer.WriteLine("    is_read_only: true");
        }

        YamlScalarWriter.WriteOptionalString(writer, "    ", "notes", session.Notes);

        if (session.Overrides is not null && HasAnyOverrides(session.Overrides))
        {
            writer.WriteLine("    overrides:");
            WriteOverrides(writer, session.Overrides, "      ");
        }

        if (session.ProtocolOptions is { Count: > 0 })
        {
            writer.WriteLine("    protocol_options:");
            YamlScalarWriter.WriteStringMap(writer, session.ProtocolOptions, "      ");
        }
    }

    private static void WriteRecentSessions(TextWriter writer, IReadOnlyList<RecentSessionEntry> recent)
    {
        writer.WriteLine("recent_sessions:");
        for (int i = 0; i < recent.Count; i++)
        {
            RecentSessionEntry entry = recent[i];
            writer.Write("  - session_id: ");
            YamlScalarWriter.WriteDoubleQuoted(writer, entry.SessionId);
            writer.WriteLine();
            writer.Write("    last_used_utc: ");
            YamlScalarWriter.WriteDoubleQuoted(
                writer,
                entry.LastUsedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteLine();
        }
    }

    private static void WriteOverrides(TextWriter writer, SessionOverrides overrides, string indent)
    {
        YamlScalarWriter.WriteOptionalString(writer, indent, "username", overrides.Username);
        YamlScalarWriter.WriteOptionalString(writer, indent, "credential_ref", overrides.CredentialRef);

        if (overrides.Proxy is not null)
        {
            writer.Write(indent);
            writer.WriteLine("proxy:");
            WriteProxy(writer, overrides.Proxy, indent + "  ");
        }

        YamlScalarWriter.WriteOptionalString(writer, indent, "theme_name", overrides.ThemeName);
        YamlScalarWriter.WriteOptionalString(writer, indent, "font_family", overrides.FontFamily);

        if (overrides.FontSize is not null)
        {
            writer.Write(indent);
            writer.Write("font_size: ");
            writer.WriteLine(overrides.FontSize.Value.ToString("G", CultureInfo.InvariantCulture));
        }

        YamlScalarWriter.WriteOptionalBool(writer, indent, "sftp_auto_open", overrides.SftpAutoOpen);
        YamlScalarWriter.WriteOptionalBool(writer, indent, "x11_forwarding", overrides.X11Forwarding);

        if (overrides.KeepAliveSeconds is not null)
        {
            writer.Write(indent);
            writer.Write("keep_alive_seconds: ");
            writer.WriteLine(overrides.KeepAliveSeconds.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (overrides.Tags is { Count: > 0 })
        {
            YamlScalarWriter.WriteStringSequence(writer, indent, "tags", overrides.Tags);
        }

        if (overrides.EnvironmentVariables is { Count: > 0 })
        {
            writer.Write(indent);
            writer.WriteLine("environment_variables:");
            YamlScalarWriter.WriteStringMap(writer, overrides.EnvironmentVariables, indent + "  ");
        }
    }

    private static void WriteProxy(TextWriter writer, ProxyConfig proxy, string indent)
    {
        writer.Write(indent);
        writer.Write("type: ");
        YamlScalarWriter.WriteDoubleQuoted(writer, proxy.Type);
        writer.WriteLine();

        YamlScalarWriter.WriteOptionalString(writer, indent, "host", proxy.Host);

        if (proxy.Port != 0)
        {
            writer.Write(indent);
            writer.Write("port: ");
            writer.WriteLine(proxy.Port.ToString(CultureInfo.InvariantCulture));
        }

        YamlScalarWriter.WriteOptionalString(writer, indent, "credential_ref", proxy.CredentialRef);
        YamlScalarWriter.WriteOptionalString(writer, indent, "jump_session_id", proxy.JumpSessionId);
    }

    private static bool HasAnyOverrides(SessionOverrides o) =>
        o.Username is not null ||
        o.CredentialRef is not null ||
        o.Proxy is not null ||
        o.ThemeName is not null ||
        o.FontFamily is not null ||
        o.FontSize is not null ||
        o.SftpAutoOpen is not null ||
        o.X11Forwarding is not null ||
        o.KeepAliveSeconds is not null ||
        o.Tags is { Count: > 0 } ||
        o.EnvironmentVariables is { Count: > 0 };
}
