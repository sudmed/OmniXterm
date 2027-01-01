using System.Diagnostics;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

[Collection("SerialPerformanceBenchmarks")]
public sealed class SessionSearchServiceTests
{
    private readonly SessionSearchService _search = new();

    [Fact]
    public void FuzzySearch_Matches_Name_Host_Username_Tags_FolderPath_Protocol_And_Notes()
    {
        var prod = new SessionFolder("f-prod", null, "Production", Overrides: new SessionOverrides(Username: "ops"));
        var webFolder = new SessionFolder("f-web", "f-prod", "WebTier");

        var web01 = new SessionDefinition(
            "s-1",
            "f-web",
            "web-edge-01",
            ProtocolType.Ssh,
            "10.10.1.15",
            22,
            Overrides: new SessionOverrides(Tags: ["nginx", "blue"]),
            IsFavorite: true,
            Notes: "Handles EU ingress traffic");

        var db01 = new SessionDefinition(
            "s-2",
            "f-prod",
            "postgres-primary",
            ProtocolType.Mosh,
            "10.20.2.99",
            60001,
            Overrides: new SessionOverrides(Username: "dba", Tags: ["pg16", "critical"]));

        var win01 = new SessionDefinition(
            "s-3",
            null,
            "jumpbox-win",
            ProtocolType.Rdp,
            "192.168.50.10",
            3389,
            Overrides: new SessionOverrides(Username: "administrator"));

        var snapshot = new SessionTreeSnapshot(1, [prod, webFolder], [web01, db01, win01]);

        // Name fuzzy subsequence
        IReadOnlyList<SessionSearchHit> byFuzzyName = _search.FuzzySearch(snapshot, "wb01");
        Assert.Contains(byFuzzyName, h => h.Session.Id == "s-1");
        Assert.Equal("Production / WebTier", byFuzzyName.First(h => h.Session.Id == "s-1").FolderPath);

        // Host
        IReadOnlyList<SessionSearchHit> byHost = _search.FuzzySearch(snapshot, "10.20.2");
        Assert.Single(byHost);
        Assert.Equal("s-2", byHost[0].Session.Id);

        // Inherited username from parent folder
        IReadOnlyList<SessionSearchHit> byInheritedUser = _search.FuzzySearch(snapshot, "ops");
        Assert.Contains(byInheritedUser, h => h.Session.Id == "s-1");

        // Tags
        IReadOnlyList<SessionSearchHit> byTag = _search.FuzzySearch(snapshot, "pg16");
        Assert.Single(byTag);
        Assert.Equal("s-2", byTag[0].Session.Id);

        // Protocol
        IReadOnlyList<SessionSearchHit> byProto = _search.FuzzySearch(snapshot, "Rdp");
        Assert.Single(byProto);
        Assert.Equal("s-3", byProto[0].Session.Id);

        // Folder path + Name multi-token
        IReadOnlyList<SessionSearchHit> byMultiToken = _search.FuzzySearch(snapshot, "WebTier ingress");
        Assert.Single(byMultiToken);
        Assert.Equal("s-1", byMultiToken[0].Session.Id);
    }

    [Fact]
    public void FuzzySearch_Matches_Inherited_Folder_Tags_With_Cycle_Safety()
    {
        var root = new SessionFolder("f-root", null, "Root", Overrides: new SessionOverrides(Tags: ["corp", "tier-zero"]));
        var child = new SessionFolder("f-child", "f-root", "Child", Overrides: new SessionOverrides(Tags: ["eu-west"]));
        var session = new SessionDefinition("s-1", "f-child", "app-01", ProtocolType.Ssh, "10.0.0.5", 22);

        // Include a separate cyclic folder pair to verify cycle safety during folder tag accumulation
        var cycleA = new SessionFolder("f-ca", "f-cb", "CycleA", Overrides: new SessionOverrides(Tags: ["cyclic-tag"]));
        var cycleB = new SessionFolder("f-cb", "f-ca", "CycleB");
        var cycleSession = new SessionDefinition("s-2", "f-ca", "cycle-node", ProtocolType.Ssh, "10.0.0.6", 22);

        var snapshot = new SessionTreeSnapshot(1, [root, child, cycleA, cycleB], [session, cycleSession]);

        IReadOnlyList<SessionSearchHit> hits = _search.FuzzySearch(snapshot, "tier-zero");
        Assert.Single(hits);
        Assert.Equal("s-1", hits[0].Session.Id);

        IReadOnlyList<SessionSearchHit> cycleHits = _search.FuzzySearch(snapshot, "cyclic-tag");
        Assert.Single(cycleHits);
        Assert.Equal("s-2", cycleHits[0].Session.Id);
    }

    [Fact]
    public void FuzzySearch_Ranks_Exact_And_Prefix_Matches_Higher_Than_Subsequence()
    {
        var exact = new SessionDefinition("s-1", null, "prod", ProtocolType.Ssh, "1.1.1.1", 22);
        var prefix = new SessionDefinition("s-2", null, "prod-web-01", ProtocolType.Ssh, "1.1.1.2", 22);
        var subsequence = new SessionDefinition("s-3", null, "p-alpha-r-o-d", ProtocolType.Ssh, "1.1.1.3", 22);

        var snapshot = new SessionTreeSnapshot(1, [], [subsequence, prefix, exact]);

        IReadOnlyList<SessionSearchHit> hits = _search.FuzzySearch(snapshot, "prod");

        Assert.Equal(3, hits.Count);
        Assert.Equal("s-1", hits[0].Session.Id);
        Assert.Equal("s-2", hits[1].Session.Id);
        Assert.Equal("s-3", hits[2].Session.Id);
    }

    [Fact]
    public void FuzzySearch_10000_Sessions_Completes_Under_30ms()
    {
        SessionTreeSnapshot snapshot = BuildLargeSnapshot(10_000);

        // Warmup JIT (>= 2 passes)
        Assert.NotEmpty(_search.FuzzySearch(snapshot, "prod web-042", 50));
        Assert.NotEmpty(_search.FuzzySearch(snapshot, "eu web 99", 100));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double[] samplesMs = new double[3];
        IReadOnlyList<SessionSearchHit> hits = Array.Empty<SessionSearchHit>();
        for (int i = 0; i < samplesMs.Length; i++)
        {
            var sw = Stopwatch.StartNew();
            hits = _search.FuzzySearch(snapshot, "eu web 99", 100);
            sw.Stop();
            samplesMs[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samplesMs);
        double bestMs = samplesMs[0];

        Assert.NotEmpty(hits);
        Assert.True(hits.Count <= 100);
        Assert.True(
            bestMs < 30.0,
            $"Expected 10,000-session fuzzy search best-of-3 < 30 ms, actual best: {bestMs:F2} ms.");
    }

    private static SessionTreeSnapshot BuildLargeSnapshot(int count)
    {
        var folders = new SessionFolder[20];
        for (int i = 0; i < folders.Length; i++)
        {
            string? parent = i >= 4 ? $"f-{i % 4}" : null;
            folders[i] = new SessionFolder(
                $"f-{i}",
                parent,
                i < 4 ? $"Region-{i}" : $"Cluster-{i}",
                Overrides: new SessionOverrides(Username: "ops"));
        }

        var sessions = new SessionDefinition[count];
        for (int i = 0; i < count; i++)
        {
            sessions[i] = new SessionDefinition(
                Id: $"s-{i:D5}",
                FolderId: $"f-{i % folders.Length}",
                Name: i % 10 == 0 ? $"eu-web-{i:D4}" : $"api-node-{i:D4}",
                Protocol: (ProtocolType)(i % 6),
                Host: $"10.{(i / 256) % 255}.{i % 255}.{(i % 200) + 1}",
                Port: 22,
                Overrides: new SessionOverrides(Tags: ["prod", i % 2 == 0 ? "web" : "worker"]),
                IsFavorite: i % 50 == 0);
        }

        return new SessionTreeSnapshot(1, folders, sessions);
    }
}
