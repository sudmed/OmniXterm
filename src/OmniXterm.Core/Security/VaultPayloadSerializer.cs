using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

internal sealed record StoredVaultEntry(
    string Id,
    string Name,
    SecretKind Kind,
    string? Username,
    byte[] SecretBytes,
    DateTimeOffset UpdatedAtUtc);

internal static class VaultPayloadSerializer
{
    private const int PayloadVersion = 1;

    public static void Serialize(IEnumerable<StoredVaultEntry> entries, IBufferWriter<byte> destination)
    {
        using var writer = new Utf8JsonWriter(destination);
        writer.WriteStartObject();
        writer.WriteNumber("version", PayloadVersion);
        writer.WriteStartArray("entries");

        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("id", entry.Id);
            writer.WriteString("name", entry.Name);
            writer.WriteNumber("kind", (int)entry.Kind);
            if (entry.Username is not null)
            {
                writer.WriteString("username", entry.Username);
            }
            else
            {
                writer.WriteNull("username");
            }

            writer.WriteBase64String("secretBase64", entry.SecretBytes);
            writer.WriteString("updatedAtUtc", entry.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    public static Dictionary<string, StoredVaultEntry> Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        var entries = new Dictionary<string, StoredVaultEntry>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(utf8Json);
            ReadRootObject(ref reader, entries);
            return entries;
        }
        catch
        {
            foreach (var entry in entries.Values)
            {
                CryptographicOperations.ZeroMemory(entry.SecretBytes);
            }

            entries.Clear();
            throw;
        }
    }

    private static void ReadRootObject(ref Utf8JsonReader reader, Dictionary<string, StoredVaultEntry> entries)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new CryptographicException("Vault payload structure is invalid.");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new CryptographicException("Vault payload property expected.");
            }

            if (reader.ValueTextEquals("entries"u8))
            {
                ReadEntriesArray(ref reader, entries);
            }
            else
            {
                reader.Skip();
            }
        }
    }

    private static void ReadEntriesArray(ref Utf8JsonReader reader, Dictionary<string, StoredVaultEntry> entries)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            throw new CryptographicException("Vault entries array expected.");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return;
            }

            var entry = ReadEntryObject(ref reader);
            if (entries.Remove(entry.Id, out var oldEntry))
            {
                CryptographicOperations.ZeroMemory(oldEntry.SecretBytes);
            }

            entries[entry.Id] = entry;
        }
    }

    private static StoredVaultEntry ReadEntryObject(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new CryptographicException("Vault entry object expected.");
        }

        string? id = null;
        string? name = null;
        var kind = SecretKind.Password;
        string? username = null;
        byte[]? secretBytes = null;
        var updatedAt = DateTimeOffset.UtcNow;

        try
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new CryptographicException("Vault entry property expected.");
                }

                ReadEntryProperty(ref reader, ref id, ref name, ref kind, ref username, ref secretBytes, ref updatedAt);
            }
        }
        catch
        {
            if (secretBytes is not null)
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }

            throw;
        }

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || secretBytes is null)
        {
            if (secretBytes is not null)
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }

            throw new CryptographicException("Vault entry is missing required fields.");
        }

        return new StoredVaultEntry(id, name, kind, username, secretBytes, updatedAt);
    }

    private static void ReadEntryProperty(
        ref Utf8JsonReader reader,
        ref string? id,
        ref string? name,
        ref SecretKind kind,
        ref string? username,
        ref byte[]? secretBytes,
        ref DateTimeOffset updatedAt)
    {
        if (reader.ValueTextEquals("id"u8) && reader.Read())
        {
            id = reader.GetString();
        }
        else if (reader.ValueTextEquals("name"u8) && reader.Read())
        {
            name = reader.GetString();
        }
        else if (reader.ValueTextEquals("kind"u8) && reader.Read())
        {
            kind = (SecretKind)reader.GetInt32();
        }
        else if (reader.ValueTextEquals("username"u8) && reader.Read())
        {
            username = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
        }
        else if (reader.ValueTextEquals("secretBase64"u8) && reader.Read())
        {
            secretBytes = reader.GetBytesFromBase64();
        }
        else if (reader.ValueTextEquals("updatedAtUtc"u8) && reader.Read())
        {
            updatedAt = reader.GetDateTimeOffset();
        }
        else
        {
            reader.Skip();
        }
    }
}
