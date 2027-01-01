using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Import;
using OmniXterm.Core.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class SessionImportersTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _fixturesDir;

    public SessionImportersTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_ImportTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _fixturesDir = LocateFixturesDirectory();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MxtSessionsImporter_Parses_Fixture_And_Strips_StartupCommand()
    {
        var importer = new MxtSessionsImporter();
        Assert.Equal("MXT Sessions (*.mxtsessions)", importer.FormatName);

        await using FileStream stream = File.OpenRead(Path.Combine(_fixturesDir, "sample.mxtsessions"));
        ImportResult result = await importer.ImportAsync(stream, "sample.mxtsessions");

        Assert.Equal("MXT Sessions (*.mxtsessions)", result.FormatName);
        Assert.Equal(4, result.Folders.Count);
        Assert.Equal(2, result.Sessions.Count);

        SessionDefinition web01 = Assert.Single(result.Sessions, s => s.Name == "web-01");
        Assert.Equal(ProtocolType.Ssh, web01.Protocol);
        Assert.Equal("192.0.2.30", web01.Host);
        Assert.Equal(22, web01.Port);
        Assert.Equal("ops", web01.Overrides?.Username);
        Assert.NotNull(web01.FolderId);

        SessionDefinition db01 = Assert.Single(result.Sessions, s => s.Name == "db-01");
        Assert.Equal("192.0.2.31", db01.Host);
        Assert.Equal(2222, db01.Port);
        Assert.Equal("dba", db01.Overrides?.Username);

        ImportWarning warning = Assert.Single(result.Warnings);
        Assert.Contains("web-01", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("uptime", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PuttyRegImporter_Parses_Utf16Le_And_Cp1251_Regedit4_Fixtures_With_Cyrillic_Percent_Decoding()
    {
        var importer = new PuttyRegImporter();

        // 1. UTF-16LE BOM fixture
        await using (FileStream utf16Stream = File.OpenRead(Path.Combine(_fixturesDir, "putty-utf16le.reg")))
        {
            ImportResult utf16Result = await importer.ImportAsync(utf16Stream, "putty-utf16le.reg");
            Assert.Equal(2, utf16Result.Sessions.Count);

            SessionDefinition prodWeb = Assert.Single(utf16Result.Sessions, s => s.Name == "Prod Web 01");
            Assert.Equal("192.0.2.10", prodWeb.Host);
            Assert.Equal(22, prodWeb.Port);
            Assert.Equal("ops", prodWeb.Overrides?.Username);

            SessionDefinition bastion = Assert.Single(utf16Result.Sessions, s => s.Name == "Bastion Edge");
            Assert.Equal("192.0.2.11", bastion.Host);
            Assert.Equal(2222, bastion.Port);
            Assert.Equal("jump", bastion.Overrides?.Username);

            ImportWarning warn = Assert.Single(utf16Result.Warnings);
            Assert.Contains("RemoteCommand", warn.Message, StringComparison.Ordinal);
        }

        // 2. CP1251 REGEDIT4 fixture (%D1%E5%F0%E2%E5%F0%2001 -> "Сервер 01")
        await using (FileStream cp1251Stream = File.OpenRead(Path.Combine(_fixturesDir, "putty-cp1251-regedit4.reg")))
        {
            ImportResult cp1251Result = await importer.ImportAsync(cp1251Stream, "putty-cp1251-regedit4.reg");
            SessionDefinition cyrillic = Assert.Single(cp1251Result.Sessions);

            Assert.Equal("Сервер 01", cyrillic.Name);
            Assert.Equal(ProtocolType.Ssh, cyrillic.Protocol);
            Assert.Equal("192.0.2.20", cyrillic.Host);
            Assert.Equal(22, cyrillic.Port);
            Assert.Equal("netops", cyrillic.Overrides?.Username);

            ImportWarning warn = Assert.Single(cp1251Result.Warnings);
            Assert.Contains("RemoteCommand", warn.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RdpFileImporter_Parses_Fixture_And_Strips_Password_And_AlternateShell()
    {
        var importer = new RdpFileImporter();
        await using FileStream stream = File.OpenRead(Path.Combine(_fixturesDir, "sample.rdp"));
        ImportResult result = await importer.ImportAsync(stream, "sample.rdp");

        SessionDefinition rdp = Assert.Single(result.Sessions);
        Assert.Equal("sample", rdp.Name);
        Assert.Equal(ProtocolType.Rdp, rdp.Protocol);
        Assert.Equal("192.0.2.40", rdp.Host);
        Assert.Equal(3389, rdp.Port);
        Assert.Equal(@"CORP\opsadmin", rdp.Overrides?.Username);
        Assert.Equal("192.0.2.41", rdp.ProtocolOptions?[ProtocolOptionKeys.GatewayHostname]);
        Assert.Equal("2", rdp.ProtocolOptions?[ProtocolOptionKeys.ScreenModeId]);
        Assert.Equal("1", rdp.ProtocolOptions?[ProtocolOptionKeys.EnableCredSspSupport]);
        Assert.Equal("1", rdp.ProtocolOptions?[ProtocolOptionKeys.RedirectClipboard]);
        Assert.Equal("1", rdp.ProtocolOptions?[ProtocolOptionKeys.RedirectDrives]);

        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, w => w.Message.Contains("alternate shell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Message.Contains("password 51", StringComparison.OrdinalIgnoreCase));
        Assert.All(result.Warnings, w => Assert.DoesNotContain("DEADBEEF", w.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnsibleInventoryImporter_Parses_Ini_And_Yaml_And_Rejects_YamlAliases()
    {
        var importer = new AnsibleInventoryImporter();

        const string iniInventory = """
            [prod:children]
            web

            [prod:vars]
            ansible_user=ops
            ansible_become_pass=SuperSecretBecome

            [web]
            web-01 ansible_host=10.1.0.10 ansible_port=2222 ansible_ssh_private_key_file=~/.ssh/web_key ansible_password=LeakMe
            """;

        using (var iniStream = new MemoryStream(Encoding.UTF8.GetBytes(iniInventory)))
        {
            ImportResult iniResult = await importer.ImportAsync(iniStream, "hosts.ini");
            Assert.Equal(2, iniResult.Folders.Count);
            SessionDefinition web = Assert.Single(iniResult.Sessions);
            Assert.Equal("web-01", web.Name);
            Assert.Equal("10.1.0.10", web.Host);
            Assert.Equal(2222, web.Port);
            Assert.Equal("ops", web.Overrides?.Username);
            Assert.Equal("~/.ssh/web_key", web.ProtocolOptions?[ProtocolOptionKeys.IdentityFile]);
            Assert.Equal(2, iniResult.Warnings.Count);
            Assert.All(iniResult.Warnings, w => Assert.DoesNotContain("LeakMe", w.Message, StringComparison.Ordinal));
        }

        const string yamlInventory = """
            all:
              vars:
                ansible_user: rootops
              children:
                db:
                  vars:
                    ansible_port: 2202
                  hosts:
                    pg-01:
                      ansible_host: 10.2.0.50
                      ansible_ssh_pass: SecretDbPass
                    pg-02:
            """;

        using (var yamlStream = new MemoryStream(Encoding.UTF8.GetBytes(yamlInventory)))
        {
            ImportResult yamlResult = await importer.ImportAsync(yamlStream, "inventory.yml");
            SessionFolder dbFolder = Assert.Single(yamlResult.Folders);
            Assert.Equal("db", dbFolder.Name);
            Assert.Equal(2, yamlResult.Sessions.Count);

            SessionDefinition pg01 = Assert.Single(yamlResult.Sessions, s => s.Name == "pg-01");
            Assert.Equal("10.2.0.50", pg01.Host);
            Assert.Equal(2202, pg01.Port);
            Assert.Equal("rootops", pg01.Overrides?.Username);
            Assert.Equal(dbFolder.Id, pg01.FolderId);

            SessionDefinition pg02 = Assert.Single(yamlResult.Sessions, s => s.Name == "pg-02");
            Assert.Equal("pg-02", pg02.Host);
            Assert.Equal(2202, pg02.Port);

            Assert.Single(yamlResult.Warnings);
            Assert.DoesNotContain("SecretDbPass", yamlResult.Warnings[0].Message, StringComparison.Ordinal);
        }

        const string aliasYaml = """
            all:
              vars: &defaults
                ansible_user: ops
              children:
                web:
                  vars: *defaults
            """;

        using var aliasStream = new MemoryStream(Encoding.UTF8.GetBytes(aliasYaml));
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(aliasStream, "alias.yaml"));
    }

    [Fact]
    public async Task Csv_And_Json_Importers_Parse_Sessions_And_Strip_Passwords_And_AutoCommands()
    {
        var csvImporter = new CsvSessionImporter();
        const string csv = """
            name,protocol,host,port,username,folder,tags,password,startup_command
            "app,01",Ssh,10.3.0.10,2222,deploy,Prod/API,"k8s;edge",PlainSecret123,"rm -rf /tmp/x"
            """;

        using (var csvStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            ImportResult csvResult = await csvImporter.ImportAsync(csvStream, "sessions.csv");
            Assert.Equal(2, csvResult.Folders.Count);
            SessionDefinition app = Assert.Single(csvResult.Sessions);
            Assert.Equal("app,01", app.Name);
            Assert.Equal("10.3.0.10", app.Host);
            Assert.Equal(2222, app.Port);
            Assert.Equal("deploy", app.Overrides?.Username);
            Assert.Equal(["k8s", "edge"], app.Overrides?.Tags);
            Assert.Equal(2, csvResult.Warnings.Count);
            Assert.All(csvResult.Warnings, w => Assert.DoesNotContain("PlainSecret123", w.Message, StringComparison.Ordinal));
        }

        var jsonImporter = new JsonSessionImporter();
        const string json = """
            {
              "sessions": [
                {
                  "name": "edge-01",
                  "protocol": "Rdp",
                  "host": "10.4.0.20",
                  "port": 3389,
                  "username": "admin",
                  "folder": "Infra/Windows",
                  "tags": ["win", "dmz"],
                  "password": "JsonSecretValue",
                  "autocommand": "calc.exe"
                }
              ]
            }
            """;

        using (var jsonStream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
        {
            ImportResult jsonResult = await jsonImporter.ImportAsync(jsonStream, "sessions.json");
            Assert.Equal(2, jsonResult.Folders.Count);
            SessionDefinition edge = Assert.Single(jsonResult.Sessions);
            Assert.Equal(ProtocolType.Rdp, edge.Protocol);
            Assert.Equal("10.4.0.20", edge.Host);
            Assert.Equal(2, jsonResult.Warnings.Count);
            Assert.All(jsonResult.Warnings, w => Assert.DoesNotContain("JsonSecretValue", w.Message, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task SessionImportService_Routes_All_Fixtures_And_Imported_Sessions_Pass_NonSecretGuard()
    {
        var service = new SessionImportService();
        Assert.Equal(6, service.Importers.Count);
        Assert.NotNull(service.FindByFormatName("MXT Sessions (*.mxtsessions)"));
        Assert.NotNull(service.FindByExtension(".reg"));
        Assert.NotNull(service.FindByExtension("sample.rdp"));

        ImportResult mxt = await service.ImportFileAsync(Path.Combine(_fixturesDir, "sample.mxtsessions"));
        ImportResult rdp = await service.ImportFileAsync(Path.Combine(_fixturesDir, "sample.rdp"));
        ImportResult putty = await service.ImportFileAsync(Path.Combine(_fixturesDir, "putty-cp1251-regedit4.reg"));

        string sessionsYaml = Path.Combine(_tempDir, "imported-sessions.yaml");
        using var repo = new YamlSessionRepository(sessionsYaml);
        var combined = new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            mxt.Folders,
            [.. mxt.Sessions, .. rdp.Sessions, .. putty.Sessions]);

        await repo.SaveAsync(combined);
        SessionTreeSnapshot reloaded = await repo.LoadAsync();
        Assert.Equal(4, reloaded.Sessions.Count);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => service.ImportAsync(Stream.Null, "unknown.xyz"));
    }

    [Fact]
    public async Task Importers_Enforce_32MiB_Size_Cap()
    {
        var importer = new CsvSessionImporter();
        using var oversized = new OversizedFakeStream(32L * 1024 * 1024 + 1024);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => importer.ImportAsync(oversized, "huge.csv"));
    }

    [Fact]
    public async Task Csv_And_Json_Reject_Undefined_Numeric_Protocol_Values()
    {
        var csvImporter = new CsvSessionImporter();
        const string csv = """
            name,protocol,host,port
            bad-pos,999,10.0.0.1,22
            bad-neg,-1,10.0.0.2,22
            """;

        using (var csvStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            ImportResult res = await csvImporter.ImportAsync(csvStream, "numeric-proto.csv");
            Assert.Equal(2, res.Sessions.Count);
            Assert.All(res.Sessions, s => Assert.Equal(ProtocolType.Ssh, s.Protocol));
        }

        var jsonImporter = new JsonSessionImporter();
        const string json = """
            [
              { "name": "bad-json", "protocol": "999", "host": "10.0.0.3" }
            ]
            """;

        using (var jsonStream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
        {
            ImportResult res = await jsonImporter.ImportAsync(jsonStream, "numeric-proto.json");
            SessionDefinition s = Assert.Single(res.Sessions);
            Assert.Equal(ProtocolType.Ssh, s.Protocol);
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

    private sealed class OversizedFakeStream(long totalLength) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = totalLength - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            int toFill = (int)Math.Min(count, remaining);
            buffer.AsSpan(offset, toFill).Fill((byte)'a');
            _position += toFill;
            return toFill;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
