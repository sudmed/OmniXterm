using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace OmniXterm.Protocols.Ssh.Sftp;

internal interface IMultiplexedSftpBackend : IDisposable
{
    bool IsConnected { get; }

    string WorkingDirectory { get; }

    uint BufferSize { get; set; }

    IAsyncEnumerable<ISftpFile> ListDirectoryAsync(string path, CancellationToken ct);

    Task CreateDirectoryAsync(string path, CancellationToken ct);

    Task RenameFileAsync(string oldPath, string newPath, CancellationToken ct);

    Task<bool> ExistsAsync(string path, CancellationToken ct);

    void ChangePermissions(string path, short mode);

    Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access, CancellationToken ct);

    Task<SftpFileAttributes> StatAsync(string path, CancellationToken ct);

    Task<SftpFileAttributes> LStatAsync(string path, CancellationToken ct);

    Task SetAttributesAsync(string path, SftpFileAttributes attributes, CancellationToken ct);

    Task<string> GetCanonicalPathAsync(string path, CancellationToken ct);

    Task RemoveFileAsync(string path, CancellationToken ct);

    Task RemoveDirectoryAsync(string path, CancellationToken ct);
}

internal sealed class SshNetSftpBackend : IMultiplexedSftpBackend
{
    private readonly SftpClient _client;

    public SshNetSftpBackend(SftpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public bool IsConnected => _client.IsConnected;

    public string WorkingDirectory => _client.WorkingDirectory;

    public uint BufferSize
    {
        get => _client.BufferSize;
        set => _client.BufferSize = value;
    }

    public IAsyncEnumerable<ISftpFile> ListDirectoryAsync(string path, CancellationToken ct) =>
        _client.ListDirectoryAsync(path, ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct) =>
        _client.CreateDirectoryAsync(path, ct);

    public Task RenameFileAsync(string oldPath, string newPath, CancellationToken ct) =>
        _client.RenameFileAsync(oldPath, newPath, ct);

    public Task<bool> ExistsAsync(string path, CancellationToken ct) =>
        _client.ExistsAsync(path, ct);

    public void ChangePermissions(string path, short mode) =>
        _client.ChangePermissions(path, mode);

    public async Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access, CancellationToken ct) =>
        await _client.OpenAsync(path, mode, access, ct).ConfigureAwait(false);

    public Task<SftpFileAttributes> StatAsync(string path, CancellationToken ct) =>
        SshNetInteropBridge.StatAsync(_client, path, ct);

    public Task<SftpFileAttributes> LStatAsync(string path, CancellationToken ct) =>
        SshNetInteropBridge.LStatAsync(_client, path, ct);

    public Task SetAttributesAsync(string path, SftpFileAttributes attributes, CancellationToken ct) =>
        SshNetInteropBridge.SetAttributesAsync(_client, path, attributes, ct);

    public Task<string> GetCanonicalPathAsync(string path, CancellationToken ct) =>
        SshNetInteropBridge.GetCanonicalPathAsync(_client, path, ct);

    public Task RemoveFileAsync(string path, CancellationToken ct) =>
        SshNetInteropBridge.RemoveFileAsync(_client, path, ct);

    public Task RemoveDirectoryAsync(string path, CancellationToken ct) =>
        SshNetInteropBridge.RemoveDirectoryAsync(_client, path, ct);

    public void Dispose() => _client.Dispose();
}
