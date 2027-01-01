using System.Text;
using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions.Yaml;

namespace OmniXterm.Core.Sessions;

public sealed class YamlSessionRepository : ISessionRepository, IDisposable
{
    public const long MaxYamlFileBytes = 32L * 1024 * 1024;
    private const int StreamBufferSize = 65_536;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IAppDataPathResolver? _pathResolver;
    private readonly string? _explicitFilePath;
    private readonly ISessionInheritanceResolver _inheritanceResolver;
    private readonly ISessionSearchService _searchService;
    private readonly long _maxInputBytes;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public YamlSessionRepository(
        IAppDataPathResolver pathResolver,
        ISessionInheritanceResolver? inheritanceResolver = null,
        ISessionSearchService? searchService = null)
        : this(pathResolver, MaxYamlFileBytes, inheritanceResolver, searchService)
    {
    }

    public YamlSessionRepository(
        string sessionsFilePath,
        ISessionInheritanceResolver? inheritanceResolver = null,
        ISessionSearchService? searchService = null)
        : this(sessionsFilePath, MaxYamlFileBytes, inheritanceResolver, searchService)
    {
    }

    internal YamlSessionRepository(
        IAppDataPathResolver pathResolver,
        long maxInputBytes,
        ISessionInheritanceResolver? inheritanceResolver = null,
        ISessionSearchService? searchService = null)
    {
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInputBytes);

        _pathResolver = pathResolver;
        _maxInputBytes = maxInputBytes;
        _inheritanceResolver = inheritanceResolver ?? new SessionInheritanceResolver();
        _searchService = searchService ?? new SessionSearchService();
    }

    internal YamlSessionRepository(
        string sessionsFilePath,
        long maxInputBytes,
        ISessionInheritanceResolver? inheritanceResolver = null,
        ISessionSearchService? searchService = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsFilePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInputBytes);

        _explicitFilePath = Path.GetFullPath(sessionsFilePath);
        _maxInputBytes = maxInputBytes;
        _inheritanceResolver = inheritanceResolver ?? new SessionInheritanceResolver();
        _searchService = searchService ?? new SessionSearchService();
    }

    public async Task<SessionTreeSnapshot> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LoadCore(ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(SessionTreeSnapshot snapshot, CancellationToken ct = default)
    {
        SessionNonSecretGuard.ValidateSnapshot(snapshot);
        ct.ThrowIfCancellationRequested();

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() => SaveCore(snapshot, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public EffectiveSession ResolveEffective(SessionTreeSnapshot snapshot, string sessionId) =>
        _inheritanceResolver.ResolveEffective(snapshot, sessionId);

    public IReadOnlyList<SessionSearchHit> FuzzySearch(
        SessionTreeSnapshot snapshot,
        string query,
        int maxResults = 100) =>
        _searchService.FuzzySearch(snapshot, query, maxResults);

    public Task<SessionTreeSnapshot> AddFolderAsync(SessionFolder folder, CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.AddFolder(snapshot, folder), ct);

    public Task<SessionTreeSnapshot> UpdateFolderAsync(SessionFolder folder, CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.UpdateFolder(snapshot, folder), ct);

    public Task<SessionTreeSnapshot> DeleteFolderAsync(
        string folderId,
        bool recursive = false,
        CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.DeleteFolder(snapshot, folderId, recursive), ct);

    public Task<SessionTreeSnapshot> AddSessionAsync(SessionDefinition session, CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.AddSession(snapshot, session), ct);

    public Task<SessionTreeSnapshot> UpdateSessionAsync(SessionDefinition session, CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.UpdateSession(snapshot, session), ct);

    public Task<SessionTreeSnapshot> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.DeleteSession(snapshot, sessionId), ct);

    public Task<SessionTreeSnapshot> SetFavoriteAsync(
        string sessionId,
        bool isFavorite,
        CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.SetFavorite(snapshot, sessionId, isFavorite), ct);

    public Task<SessionTreeSnapshot> RecordRecentSessionAsync(
        string sessionId,
        DateTimeOffset? usedAtUtc = null,
        CancellationToken ct = default) =>
        MutateAsync(snapshot => SessionTreeOperations.RecordRecentSession(snapshot, sessionId, usedAtUtc), ct);

    public void Dispose() => _ioLock.Dispose();

    private async Task<SessionTreeSnapshot> MutateAsync(
        Func<SessionTreeSnapshot, SessionTreeSnapshot> mutator,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                SessionTreeSnapshot current = LoadCore(ct);
                SessionTreeSnapshot updated = mutator(current);
                SessionNonSecretGuard.ValidateSnapshot(updated);
                SaveCore(updated, ct);
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private SessionTreeSnapshot LoadCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string filePath = ResolveSessionsFilePath();
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists)
        {
            return SessionTreeSnapshot.Empty;
        }

        if (fileInfo.Length > _maxInputBytes)
        {
            throw BoundedReadStream.CreateLimitExceededException(_maxInputBytes);
        }

        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            StreamBufferSize,
            FileOptions.SequentialScan);
        return SessionYamlReader.Read(stream, _maxInputBytes);
    }

    private void SaveCore(SessionTreeSnapshot snapshot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string targetPath = ResolveSessionsFilePath();
        string directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException($"Cannot determine directory for '{targetPath}'.");

        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                StreamBufferSize,
                FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, Utf8NoBom, StreamBufferSize, leaveOpen: true))
            {
                SessionYamlWriter.Write(writer, snapshot);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            ReplaceFileAtomically(tempPath, targetPath);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private string ResolveSessionsFilePath() =>
        _explicitFilePath ?? _pathResolver!.Resolve().SessionsFilePath;

    private static void ReplaceFileAtomically(string tempPath, string targetPath)
    {
        if (File.Exists(targetPath))
        {
            File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempPath, targetPath, overwrite: true);
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to delete staging file '{tempPath}': {ex.Message}");
        }
    }
}
