using System.Reflection;
using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using OmniXterm.Core.Sessions.Yaml;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

public sealed class M2R2YamlDotNetQaTests : IDisposable
{
    private readonly string _tempDir;

    public M2R2YamlDotNetQaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M2R2Qa_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Core_Uses_Pinned_YamlDotNet_18_1_2_And_Legacy_Custom_Yaml_Files_Are_Deleted()
    {
        Assembly coreAssembly = typeof(YamlSessionRepository).Assembly;
        AssemblyName yamlRef = Assert.Single(
            coreAssembly.GetReferencedAssemblies(),
            a => string.Equals(a.Name, "YamlDotNet", StringComparison.Ordinal));

        Assembly yamlAssembly = Assembly.Load(yamlRef);
        string? infoVersion = yamlAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        Assert.NotNull(infoVersion);
        Assert.StartsWith("18.1.2", infoVersion, StringComparison.Ordinal);

        string repoRoot = FindRepositoryRoot();
        string yamlDir = Path.Combine(repoRoot, "src", "OmniXterm.Core", "Sessions", "Yaml");
        Assert.False(File.Exists(Path.Combine(yamlDir, "YamlBlockScalarReader.cs")));
        Assert.False(File.Exists(Path.Combine(yamlDir, "YamlFlowParser.cs")));
        Assert.False(File.Exists(Path.Combine(yamlDir, "YamlScalarCodec.cs")));
        Assert.False(File.Exists(Path.Combine(yamlDir, "YamlScalarWriter.cs")));
    }

    [Theory]
    [MemberData(nameof(AnchorAndAliasAttackPayloads))]
    public async Task LoadAsync_Rejects_BillionLaughs_MergeKeys_And_Hidden_Anchors(string caseName, string yaml)
    {
        string path = Path.Combine(_tempDir, $"{caseName}.yaml");
        await File.WriteAllTextAsync(path, yaml);
        using var repo = new YamlSessionRepository(path);

        await Assert.ThrowsAsync<InvalidDataException>(() => repo.LoadAsync());
    }

    public static IEnumerable<object[]> AnchorAndAliasAttackPayloads()
    {
        yield return
        [
            "mapping-billion-laughs",
            """
            schema_version: 1
            a: &a { k1: "lol", k2: "lol", k3: "lol", k4: "lol" }
            b: &b { k1: *a, k2: *a, k3: *a, k4: *a }
            c: &c { k1: *b, k2: *b, k3: *b, k4: *b }
            d: &d { k1: *c, k2: *c, k3: *c, k4: *c }
            """,
        ];
        yield return ["deep-anchor-in-unknown-root", "schema_version: 1\nextra:\n  l1:\n    - l2: &hidden \"val\"\nsessions: []\n"];
        yield return ["anchor-in-unknown-folder", "schema_version: 1\nfolders:\n  - id: \"f1\"\n    name: \"Prod\"\n    unknown_block:\n      nested: &fa [1, 2]\nsessions: []\n"];
        yield return ["anchor-in-unknown-session", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    extra_meta:\n      tag: &sa \"x\"\n"];
        yield return ["anchor-in-unknown-overrides", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    overrides:\n      custom_obj: &uo { a: 1 }\n"];
        yield return ["anchor-on-mapping-key", "schema_version: 1\n&key_anchor extra: \"v\"\nsessions: []\n"];
        yield return ["anchor-on-null-scalar", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    notes: &empty null\n"];
        yield return ["anchor-on-block-scalar", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    notes: &blk |\n      hello\n"];
        yield return ["merge-key-in-protocol-options", "schema_version: 1\nbase: &b\n  k: \"v\"\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    protocol_options:\n      <<: *b\n"];
        yield return ["merge-key-undefined-alias", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    <<: *missing\n"];
    }

    [Fact]
    public async Task RoundTrip_Accepts_Literal_Ampersand_And_Asterisk_Inside_Quoted_Strings()
    {
        var session = new SessionDefinition(
            "s-amp",
            null,
            "&not_anchor *not_alias",
            ProtocolType.Ssh,
            "rd&ops.example.com",
            22,
            Overrides: new SessionOverrides(
                Username: "*admin&root",
                Tags: ["R&D", "*wildcard*", "<<: *merge"],
                EnvironmentVariables: new Dictionary<string, string> { ["EXPR"] = "&a *b <<: *c" }),
            Notes: "Line with &anchor and *alias\n<<: *literal",
            ProtocolOptions: new Dictionary<string, string> { ["note"] = "&x *y" });

        string path = Path.Combine(_tempDir, "literal-amp-star.yaml");
        using var repo = new YamlSessionRepository(path);
        await repo.SaveAsync(new SessionTreeSnapshot(1, [], [session]));

        SessionTreeSnapshot reloaded = await repo.LoadAsync();
        SessionDefinition loaded = Assert.Single(reloaded.Sessions);
        Assert.Equal(session.Name, loaded.Name);
        Assert.Equal(session.Host, loaded.Host);
        Assert.Equal(session.Overrides!.Username, loaded.Overrides?.Username);
        Assert.Equal(session.Overrides.Tags, loaded.Overrides?.Tags);
        Assert.Equal("&a *b <<: *c", loaded.Overrides?.EnvironmentVariables?["EXPR"]);
        Assert.Equal(session.Notes, loaded.Notes);
        Assert.Equal("&x *y", loaded.ProtocolOptions?["note"]);
    }

    [Fact]
    public async Task BackwardCompatibility_M201_Corpus_BlockScalars_FlowCollections_SpecialLiterals_And_NoBom_RoundTrip()
    {
        const string m201Yaml = """
            # Leading comment
            schema_version: 1 # inline comment
            folders:
              - id: "f-ru"
                parent_id: null # explicit null
                name: "Продакшн / Москва"
                color_hex: ~
                overrides:
                  username: "true"
                  tags: ["prod", "кириллица", "007", "null", "~"]
                  environment_variables: { LANG: "ru_RU.UTF-8", FLAG: "true", CODE: "007", EMPTY: "" }
                  proxy_jump_session_id: "s-bastion"
            sessions:
              - id: "s-compat"
                folder_id: "f-ru"
                name: "007"
                protocol: "Ssh"
                host: "null"
                port: 22 # ssh port
                username: "~"
                credential_ref: "vault:11111111-2222-3333-4444-555555555555"
                tags: ["false", "тег"]
                is_favorite: true
                notes: |-
                  Строка 1: #hash
                  Строка 2: "quoted"
                protocol_options: { opt_null: "null", opt_tilde: "~", opt_num: "007", opt_empty: "" }
              - id: "s-folded"
                folder_id: ~
                name: "веб-сервер"
                protocol: "Rsh"
                host: "10.0.0.99"
                port: 514
                notes: >-
                  First part
                  second part
                protocol_options: {}
            recent_sessions:
              - session_id: "s-compat"
                last_used_utc: "2027-01-01T15:30:00+00:00"
            """;

        string path = Path.Combine(_tempDir, "m201-compat.yaml");
        await File.WriteAllTextAsync(path, m201Yaml);
        using var repo = new YamlSessionRepository(path);

        SessionTreeSnapshot loaded = await repo.LoadAsync();
        AssertM201CorpusValues(loaded);

        string savedPath = Path.Combine(_tempDir, "m201-roundtrip.yaml");
        using var saveRepo = new YamlSessionRepository(savedPath);
        await saveRepo.SaveAsync(loaded);

        byte[] savedBytes = await File.ReadAllBytesAsync(savedPath);
        Assert.False(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF);

        SessionTreeSnapshot roundTripped = await saveRepo.LoadAsync();
        AssertM201CorpusValues(roundTripped);
    }

    [Theory]
    [MemberData(nameof(DeepNestingAndMalformedPayloads))]
    public void SessionYamlReader_Rejects_Deep_Nesting_DoS_And_Malformed_Syntax_Safely(string caseName, string yaml)
    {
        _ = caseName;
        using var reader = new StringReader(yaml);
        Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(reader));
    }

    public static IEnumerable<object[]> DeepNestingAndMalformedPayloads()
    {
        yield return ["deep-flow-seq-65", "schema_version: 1\nextra: " + new string('[', 65) + "1" + new string(']', 65) + "\n"];
        yield return ["deep-flow-seq-500", "schema_version: 1\nextra: " + new string('[', 500) + "1" + new string(']', 500) + "\n"];
        yield return ["deep-flow-map-70", "schema_version: 1\nextra: " + string.Concat(Enumerable.Repeat("{a: ", 70)) + "1" + new string('}', 70) + "\n"];
        yield return ["deep-flow-map-400", "schema_version: 1\nextra: " + string.Concat(Enumerable.Repeat("{a: ", 400)) + "1" + new string('}', 400) + "\n"];
        yield return ["deep-block-map-70", BuildDeepBlockMapping(70)];
        yield return ["deep-nested-inside-session", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"n\"\n    host: \"h\"\n    extra: " + new string('[', 70) + "1" + new string(']', 70) + "\n"];
        yield return ["root-scalar", "\"just a string\"\n"];
        yield return ["root-sequence", "- item1\n- item2\n"];
        yield return ["unterminated-flow-seq", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    tags: [\"a\", \"b\"\n"];
        yield return ["unterminated-flow-map", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    protocol_options: { a: \"1\"\n"];
        yield return ["unterminated-single-quote", "schema_version: 1\nsessions:\n  - id: 's1\n"];
        yield return ["invalid-bool", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"n\"\n    host: \"h\"\n    is_favorite: \"maybe\"\n"];
        yield return ["invalid-schema-zero", "schema_version: 0\nfolders: []\nsessions: []\n"];
        yield return ["invalid-infinity-fontsize", "schema_version: 1\nsessions:\n  - id: \"s1\"\n    name: \"n\"\n    host: \"h\"\n    overrides:\n      font_size: \"Infinity\"\n"];
    }

    [Fact]
    public async Task NonSecretGuard_Blocks_Plaintext_Secrets_In_Folder_Overrides_Without_Leaking_Canary()
    {
        const string canary = "FOLDER_CANARY_SECRET_7744";
        string path = Path.Combine(_tempDir, "folder-secret.yaml");
        using var repo = new YamlSessionRepository(path);

        SessionFolder[] badFolders =
        [
            new("f1", null, "Bad1", Overrides: new SessionOverrides(CredentialRef: canary)),
            new("f2", null, "Bad2", Overrides: new SessionOverrides(Proxy: new ProxyConfig(ProxyConfig.TypeSocks5, "p", 1080, canary))),
            new("f3", null, "Bad3", Overrides: new SessionOverrides(EnvironmentVariables: new Dictionary<string, string> { ["DB_PASSWORD"] = canary })),
        ];

        foreach (SessionFolder bad in badFolders)
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.SaveAsync(new SessionTreeSnapshot(1, [bad], [])));
            Assert.DoesNotContain(canary, ex.Message, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    private static void AssertM201CorpusValues(SessionTreeSnapshot snapshot)
    {
        Assert.Equal("Продакшн / Москва", snapshot.Folders[0].Name);
        Assert.Null(snapshot.Folders[0].ParentId);
        Assert.Null(snapshot.Folders[0].ColorHex);
        Assert.Equal("true", snapshot.Folders[0].Overrides?.Username);
        Assert.Equal(ProxyConfig.TypeJumpHost, snapshot.Folders[0].Overrides?.Proxy?.Type);
        Assert.Equal("s-bastion", snapshot.Folders[0].Overrides?.Proxy?.JumpSessionId);
        Assert.Equal("007", snapshot.Folders[0].Overrides?.EnvironmentVariables?["CODE"]);
        Assert.Equal("", snapshot.Folders[0].Overrides?.EnvironmentVariables?["EMPTY"]);

        SessionDefinition s1 = snapshot.Sessions[0];
        Assert.Equal("007", s1.Name);
        Assert.Equal("null", s1.Host);
        Assert.Equal("~", s1.Overrides?.Username);
        Assert.Equal("Строка 1: #hash\nСтрока 2: \"quoted\"", s1.Notes);
        Assert.Equal("007", s1.ProtocolOptions?["opt_num"]);
        Assert.Equal("null", s1.ProtocolOptions?["opt_null"]);
        Assert.Equal("~", s1.ProtocolOptions?["opt_tilde"]);
        Assert.Equal("", s1.ProtocolOptions?["opt_empty"]);

        SessionDefinition s2 = snapshot.Sessions[1];
        Assert.Null(s2.FolderId);
        Assert.Equal(ProtocolType.Rsh, s2.Protocol);
        Assert.Equal("First part second part", s2.Notes);
        Assert.Equal("s-compat", Assert.Single(snapshot.RecentSessions!).SessionId);
    }

    private static string BuildDeepBlockMapping(int depth)
    {
        var sb = new StringBuilder("schema_version: 1\nextra:\n");
        for (int i = 0; i < depth; i++)
        {
            sb.Append(' ', (i + 1) * 2).Append("k:\n");
        }

        sb.Append(' ', (depth + 1) * 2).Append("leaf: 1\n");
        return sb.ToString();
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OmniXterm.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OmniXterm.sln from test base directory.");
    }
}
