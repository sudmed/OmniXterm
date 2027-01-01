using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace OmniXterm.Core.Security;

internal static class Kdbx4XmlParser
{
    public static List<KeePassEntryRecord> ParseEntries(
        ReadOnlySpan<byte> xmlBytes,
        KdbxInnerStreamKind streamKind,
        ReadOnlySpan<byte> streamKey,
        Kdbx4Limits limits)
    {
        var xmlCopy = xmlBytes.ToArray();
        using var cipher = Kdbx4InnerStreamFactory.Create(streamKind, streamKey);
        var entries = new List<KeePassEntryRecord>();
        try
        {
            using var ms = new MemoryStream(xmlCopy, writable: false);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = limits.MaxXmlCharacters,
                MaxCharactersFromEntities = 0,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            };

            using var reader = XmlReader.Create(ms, settings);
            ParseDocument(reader, cipher, [], entries);
            return entries;
        }
        catch
        {
            foreach (var entry in entries)
            {
                entry.Dispose();
            }

            entries.Clear();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(xmlCopy);
        }
    }

    private static void ParseDocument(XmlReader reader, IKeystreamCipher? cipher, List<string> groupPath, List<KeePassEntryRecord> entries)
    {
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.Name == "Meta")
            {
                Kdbx4DpapiDetector.ValidateXmlMetaElement(reader);
            }
            else if (reader.Name == "Root")
            {
                ParseRootChildren(reader, cipher, groupPath, entries);
            }
        }
    }

    private static void ParseRootChildren(XmlReader reader, IKeystreamCipher? cipher, List<string> groupPath, List<KeePassEntryRecord> entries)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "Root")
            {
                return;
            }

            if (reader.NodeType == XmlNodeType.Element && reader.Name == "Group")
            {
                ParseGroup(reader, cipher, groupPath, entries);
            }
        }
    }

    private static void ParseGroup(XmlReader reader, IKeystreamCipher? cipher, List<string> groupPath, List<KeePassEntryRecord> entries)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var pathIndex = groupPath.Count;
        groupPath.Add(string.Empty);
        var moveNext = true;
        try
        {
            while (!moveNext || reader.Read())
            {
                moveNext = true;
                if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "Group")
                {
                    return;
                }

                if (reader.NodeType == XmlNodeType.Element)
                {
                    moveNext = ProcessGroupElement(reader, cipher, groupPath, pathIndex, entries);
                }
            }
        }
        finally
        {
            groupPath.RemoveAt(pathIndex);
        }
    }

    private static bool ProcessGroupElement(
        XmlReader reader, IKeystreamCipher? cipher, List<string> groupPath, int pathIndex, List<KeePassEntryRecord> entries)
    {
        if (reader.Name == "Name")
        {
            groupPath[pathIndex] = reader.ReadElementContentAsString().Trim();
            return false;
        }

        if (reader.Name == "Group")
        {
            ParseGroup(reader, cipher, groupPath, entries);
        }
        else if (reader.Name == "Entry")
        {
            var entry = ParseEntry(reader, cipher, groupPath, ignoreResult: false);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return true;
    }

    private static KeePassEntryRecord? ParseEntry(XmlReader reader, IKeystreamCipher? cipher, List<string> groupPath, bool ignoreResult)
    {
        if (reader.IsEmptyElement)
        {
            return null;
        }

        var state = new EntryParseState();
        var moveNext = true;
        try
        {
            while (!moveNext || reader.Read())
            {
                moveNext = true;
                if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "Entry")
                {
                    break;
                }

                if (reader.NodeType == XmlNodeType.Element)
                {
                    moveNext = ProcessEntryElement(reader, cipher, ignoreResult, ref state);
                }
            }

            return ignoreResult ? null : state.TakeRecord(groupPath);
        }
        finally
        {
            state.ZeroPassword();
        }
    }

    private static bool ProcessEntryElement(XmlReader reader, IKeystreamCipher? cipher, bool ignoreResult, ref EntryParseState state)
    {
        if (reader.Name == "UUID")
        {
            state.UuidHex = DecodeUuidHex(reader.ReadElementContentAsString());
            return false;
        }

        if (reader.Name == "History")
        {
            ConsumeHistory(reader, cipher);
        }
        else if (reader.Name == "String")
        {
            ParseStringField(reader, cipher, ignoreResult, ref state);
        }

        return true;
    }

    private static void ConsumeHistory(XmlReader reader, IKeystreamCipher? cipher)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "History")
            {
                return;
            }

            if (reader.NodeType == XmlNodeType.Element && reader.Name == "Entry")
            {
                ParseEntry(reader, cipher, [], ignoreResult: true);
            }
        }
    }

    private static void ParseStringField(XmlReader reader, IKeystreamCipher? cipher, bool ignoreResult, ref EntryParseState state)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var fieldKey = string.Empty;
        var moveNext = true;
        while (!moveNext || reader.Read())
        {
            moveNext = true;
            if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "String")
            {
                return;
            }

            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.Name == "Key")
            {
                fieldKey = reader.ReadElementContentAsString();
                moveNext = false;
            }
            else if (reader.Name == "Value")
            {
                var isProtected = string.Equals(reader.GetAttribute("Protected"), "True", StringComparison.OrdinalIgnoreCase);
                var valueBytes = DecodeFieldValue(reader.ReadElementContentAsString(), isProtected, cipher);
                state.ApplyField(fieldKey, valueBytes, ignoreResult);
                moveNext = false;
            }
        }
    }

    private static byte[] DecodeFieldValue(string rawValue, bool isProtected, IKeystreamCipher? cipher)
    {
        if (!isProtected)
        {
            return Encoding.UTF8.GetBytes(rawValue);
        }

        if (string.IsNullOrEmpty(rawValue))
        {
            return Array.Empty<byte>();
        }

        var decoded = Convert.FromBase64String(rawValue.Trim());
        cipher?.XorKeystream(decoded);
        return decoded;
    }

    private static string DecodeUuidHex(string base64Uuid) =>
        string.IsNullOrWhiteSpace(base64Uuid)
            ? string.Empty
            : Convert.ToHexString(Convert.FromBase64String(base64Uuid.Trim())).ToLowerInvariant();

    private struct EntryParseState
    {
        public string? UuidHex;
        private string? _title;
        private string? _username;
        private byte[]? _passwordBytes;

        public void ApplyField(string fieldKey, byte[] valueBytes, bool ignoreResult)
        {
            if (ignoreResult)
            {
                CryptographicOperations.ZeroMemory(valueBytes);
                return;
            }

            if (fieldKey == "Password")
            {
                ZeroPassword();
                _passwordBytes = valueBytes;
                return;
            }

            try
            {
                if (fieldKey == "Title")
                {
                    _title = Encoding.UTF8.GetString(valueBytes);
                }
                else if (fieldKey == "UserName")
                {
                    _username = Encoding.UTF8.GetString(valueBytes);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(valueBytes);
            }
        }

        public KeePassEntryRecord? TakeRecord(List<string> groupPath)
        {
            if (_passwordBytes is null)
            {
                return null;
            }

            var title = _title ?? string.Empty;
            var prefix = string.Join('/', groupPath.Where(static g => !string.IsNullOrEmpty(g)));
            var fullPath = string.IsNullOrEmpty(prefix) ? title : $"{prefix}/{title}";
            var record = new KeePassEntryRecord(UuidHex ?? string.Empty, fullPath, title, _username, _passwordBytes);
            _passwordBytes = null;
            return record;
        }

        public void ZeroPassword()
        {
            if (_passwordBytes is not null)
            {
                CryptographicOperations.ZeroMemory(_passwordBytes);
                _passwordBytes = null;
            }
        }
    }
}
