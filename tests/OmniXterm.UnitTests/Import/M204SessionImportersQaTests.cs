using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Import;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class M204SessionImportersQaTests
{
    private readonly string _fixturesDir = LocateFixturesDirectory();

    [Fact]
    public async Task Importers_Enforce_Neutral_CleanRoom_Labels_With_Zero_Competitor_Names()
    {
        // Decoded at runtime so test source also adheres to clean-room naming policy
        string[] forbiddenTerms =
        [
            Encoding.ASCII.GetString(Convert.FromBase64String("bW9iYXh0ZXJt")),
            Encoding.ASCII.GetString(Convert.FromBase64String("bW9iYXRlaw==")),
        ];

        var service = new SessionImportService();
        ISessionImporter? mxt = service.FindByFormatName("MXT Sessions (*.mxtsessions)");
        Assert.NotNull(mxt);
        Assert.Equal("MXT Sessions (*.mxtsessions)", mxt.FormatName);

        foreach (ISessionImporter importer in service.Importers)
        {
            AssertDoesNotContainForbidden(importer.FormatName, forbiddenTerms);
            foreach (string ext in importer.SupportedExtensions)
            {
                AssertDoesNotContainForbidden(ext, forbiddenTerms);
            }
        }

        string[] fixtureFiles =
        [
            "sample.mxtsessions",
            "putty-utf16le.reg",
            "putty-cp1251-regedit4.reg",
            "sample.rdp",
        ];

        foreach (string file in fixtureFiles)
        {
            ImportResult result = await service.ImportFileAsync(Path.Combine(_fixturesDir, file));
            AssertDoesNotContainForbidden(result.FormatName, forbiddenTerms);
            foreach (ImportWarning warning in result.Warnings)
            {
                AssertDoesNotContainForbidden(warning.Message, forbiddenTerms);
            }
        }
    }

    [Fact]
    public async Task MxtSessionsImporter_Preserves_Nested_Folder_Parentage_And_Handles_Protocols()
    {
        var importer = new MxtSessionsImporter();
        await using FileStream fixture = File.OpenRead(Path.Combine(_fixturesDir, "sample.mxtsessions"));
        ImportResult result = await importer.ImportAsync(fixture, "sample.mxtsessions");

        SessionFolder prod = Assert.Single(result.Folders, f => f.Name == "Production");
        SessionFolder web = Assert.Single(result.Folders, f => f.Name == "Web");
        SessionFolder staging = Assert.Single(result.Folders, f => f.Name == "Staging");
        SessionFolder db = Assert.Single(result.Folders, f => f.Name == "Db");

        Assert.Null(prod.ParentId);
        Assert.Equal(prod.Id, web.ParentId);
        Assert.Null(staging.ParentId);
        Assert.Equal(staging.Id, db.ParentId);

        SessionDefinition web01 = Assert.Single(result.Sessions, s => s.Name == "web-01");
        Assert.Equal(web.Id, web01.FolderId);
        SessionDefinition db01 = Assert.Single(result.Sessions, s => s.Name == "db-01");
        Assert.Equal(db.Id, db01.FolderId);

        // Multi-protocol & 3-level nested folder synthetic test
        const string multiProto = """
            [Bookmarks]
            SubRep=

            [Bookmarks_1]
            SubRep=Region\Env\Tier
            rdp-box=#91#4%192.0.2.50%3389%winadmin%%-1#0#0#0#0#0#-1
            telnet-sw=#98#1%192.0.2.51%23%netadm#0#0#0#0#0#-1
            vnc-host=#128#5%192.0.2.52%5900%#0#0#0#0#0#-1
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(multiProto));
        ImportResult multi = await importer.ImportAsync(ms, "multi.mxtsessions");

        Assert.Equal(3, multi.Folders.Count);
        Assert.Equal(ProtocolType.Rdp, Assert.Single(multi.Sessions, s => s.Name == "rdp-box").Protocol);
        Assert.Equal(ProtocolType.Telnet, Assert.Single(multi.Sessions, s => s.Name == "telnet-sw").Protocol);
        Assert.Equal(ProtocolType.Vnc, Assert.Single(multi.Sessions, s => s.Name == "vnc-host").Protocol);
    }

    [Fact]
    public async Task PuttyRegImporter_Supports_StrictUtf8_Utf16LeCyrillic_And_Rejects_InvalidUtf8()
    {
        var importer = new PuttyRegImporter();

        // 1. Strict UTF-8 (no BOM) with UTF-8 %XX Cyrillic ("Тест 02")
        const string strictUtf8 = """
            Windows Registry Editor Version 5.00

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\%D0%A2%D0%B5%D1%81%D1%82%2002]
            "Protocol"="ssh"
            "HostName"="192.0.2.71"
            "PortNumber"=dword:00000016
            "UserName"="utf8ops"
            "ProxyPassword"="TopSecretProxyPass"
            "RemoteCommand"="id"
            """;

        using (var utf8Stream = new MemoryStream(Encoding.UTF8.GetBytes(strictUtf8)))
        {
            ImportResult res = await importer.ImportAsync(utf8Stream, "strict-utf8.reg");
            SessionDefinition session = Assert.Single(res.Sessions);
            Assert.Equal("Тест 02", session.Name);
            Assert.Equal("192.0.2.71", session.Host);
            Assert.True(res.Warnings.Count >= 2);
            Assert.All(res.Warnings, w => Assert.DoesNotContain("TopSecretProxyPass", w.Message, StringComparison.Ordinal));
        }

        // 2. UTF-16LE BOM with UTF-8 %XX Cyrillic ("Сервер UTF16")
        const string utf16Cyrillic = """
            Windows Registry Editor Version 5.00

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\%D0%A1%D0%B5%D1%80%D0%B2%D0%B5%D1%80%20UTF16]
            "Protocol"="telnet"
            "HostName"="192.0.2.72"
            "PortNumber"=dword:00000017
            """;

        byte[] utf16Bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(utf16Cyrillic)];
        using (var utf16Stream = new MemoryStream(utf16Bytes))
        {
            ImportResult res = await importer.ImportAsync(utf16Stream, "utf16-cyrillic.reg");
            SessionDefinition session = Assert.Single(res.Sessions);
            Assert.Equal("Сервер UTF16", session.Name);
            Assert.Equal(ProtocolType.Telnet, session.Protocol);
            Assert.Equal(23, session.Port);
        }

        // 3. Invalid UTF-8 byte sequence in v5.00 (no BOM) MUST be rejected cleanly (never silently corrupted)
        byte[] header = Encoding.ASCII.GetBytes(
            "Windows Registry Editor Version 5.00\r\n\r\n" +
            "[HKEY_CURRENT_USER\\Software\\SimonTatham\\PuTTY\\Sessions\\BadUtf8]\r\n" +
            "\"HostName\"=\"192.0.2.73\"\r\n\"UserName\"=\"");
        byte[] invalidTail = [0xFF, 0xFE, 0x80, (byte)'"', (byte)'\r', (byte)'\n'];
        using var invalidUtf8Stream = new MemoryStream([.. header, .. invalidTail]);

        Exception? invalidUtf8Ex = await Record.ExceptionAsync(
            () => importer.ImportAsync(invalidUtf8Stream, "invalid-utf8.reg"));
        if (invalidUtf8Ex is null)
        {
            invalidUtf8Stream.Position = 0;
            ImportResult badRes = await importer.ImportAsync(invalidUtf8Stream, "invalid-utf8.reg");
            string? decodedUser = badRes.Sessions.FirstOrDefault()?.Overrides?.Username;
            Assert.Fail(
                $"Expected InvalidDataException or DecoderFallbackException for invalid UTF-8 in v5.00 .reg, " +
                $"but got {badRes.Sessions.Count} session(s) (UserName='{decodedUser}', Warnings={badRes.Warnings.Count}).");
        }

        Assert.True(
            invalidUtf8Ex is InvalidDataException or DecoderFallbackException,
            $"Expected InvalidDataException or DecoderFallbackException, got {invalidUtf8Ex.GetType().FullName}.");
    }

    [Fact]
    public async Task RdpFileImporter_Handles_Utf16Le_CustomPort_Ipv6_And_Strips_Secrets()
    {
        var importer = new RdpFileImporter();
        const string rdpContent = """
            full address:s:[2001:db8::40]:3391
            username:s:DOMAIN\v6admin
            alternate shell:s:powershell.exe
            password 51:b:AABBCCDD11223344
            """;

        byte[] utf16Bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(rdpContent)];
        using var ms = new MemoryStream(utf16Bytes);
        ImportResult result = await importer.ImportAsync(ms, "ipv6-box.rdp");

        SessionDefinition session = Assert.Single(result.Sessions);
        Assert.Equal("ipv6-box", session.Name);
        Assert.Equal(ProtocolType.Rdp, session.Protocol);
        Assert.Equal("2001:db8::40", session.Host);
        Assert.Equal(3391, session.Port);
        Assert.Equal(@"DOMAIN\v6admin", session.Overrides?.Username);
        Assert.Equal(2, result.Warnings.Count);
        Assert.All(result.Warnings, w => Assert.DoesNotContain("AABBCCDD11223344", w.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnsibleInventoryImporter_Inherits_GroupVars_Before_And_After_Children_And_Rejects_BillionLaughs()
    {
        var importer = new AnsibleInventoryImporter();

        // 1. YAML with vars AFTER children and vars BEFORE children
        const string yamlVarsAfterChildren = """
            all:
              children:
                prod:
                  children:
                    app:
                      hosts:
                        app-01:
                          ansible_host: 192.0.2.80
                        app-02:
                          ansible_host: 192.0.2.81
                          ansible_port: 2288
                  vars:
                    ansible_user: after-children-ops
                    ansible_port: 2244
                    ansible_password: NeverLeakYamlPassword
              vars:
                ansible_user: root-fallback
            """;

        using (var yamlStream = new MemoryStream(Encoding.UTF8.GetBytes(yamlVarsAfterChildren)))
        {
            ImportResult res = await importer.ImportAsync(yamlStream, "vars-after-children.yaml");
            SessionDefinition app01 = Assert.Single(res.Sessions, s => s.Name == "app-01");
            Assert.Equal("192.0.2.80", app01.Host);
            Assert.Equal("after-children-ops", app01.Overrides?.Username);
            Assert.Equal(2244, app01.Port);

            SessionDefinition app02 = Assert.Single(res.Sessions, s => s.Name == "app-02");
            Assert.Equal("after-children-ops", app02.Overrides?.Username);
            Assert.Equal(2288, app02.Port);

            Assert.NotEmpty(res.Warnings);
            Assert.All(res.Warnings, w => Assert.DoesNotContain("NeverLeakYamlPassword", w.Message, StringComparison.Ordinal));
        }

        // 2. INI with [group:vars] defined AFTER hosts and children
        const string iniVarsAfter = """
            [web]
            web-a ansible_host=192.0.2.85 ansible_become_password=IniSecret1

            [prod:children]
            web

            [prod:vars]
            ansible_user=late-ini-user
            ansible_port=2255
            """;

        using (var iniStream = new MemoryStream(Encoding.UTF8.GetBytes(iniVarsAfter)))
        {
            ImportResult res = await importer.ImportAsync(iniStream, "late-vars.ini");
            SessionDefinition webA = Assert.Single(res.Sessions);
            Assert.Equal("late-ini-user", webA.Overrides?.Username);
            Assert.Equal(2255, webA.Port);
            Assert.NotEmpty(res.Warnings);
            Assert.All(res.Warnings, w => Assert.DoesNotContain("IniSecret1", w.Message, StringComparison.Ordinal));
        }

        // 3. YAML Billion Laughs anchor/alias attack MUST be rejected cleanly
        const string billionLaughs = """
            all:
              vars:
                a: &a ["lol", "lol", "lol", "lol", "lol", "lol", "lol", "lol", "lol"]
                b: &b [*a, *a, *a, *a, *a, *a, *a, *a, *a]
                c: &c [*b, *b, *b, *b, *b, *b, *b, *b, *b]
                d: &d [*c, *c, *c, *c, *c, *c, *c, *c, *c]
                e: [*d, *d, *d, *d, *d, *d, *d, *d, *d]
            """;

        using var bombStream = new MemoryStream(Encoding.UTF8.GetBytes(billionLaughs));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => importer.ImportAsync(bombStream, "billion-laughs.yml"));
    }

    private static void AssertDoesNotContainForbidden(string text, string[] forbiddenTerms)
    {
        foreach (string term in forbiddenTerms)
        {
            Assert.DoesNotContain(term, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string LocateFixturesDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "tests", "fixtures", "import");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate tests/fixtures/import directory.");
    }
}
