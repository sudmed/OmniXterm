using System.Reflection;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace OmniXterm.Protocols.Ssh.Transport;

internal static partial class SshNetInteropBridge
{
    private static readonly Type SftpSessionInterfaceType = GetRequiredType("Renci.SshNet.Sftp.ISftpSession");

    private static readonly ConstructorInfo ScpClientServiceFactoryCtor =
        typeof(ScpClient).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ConnectionInfo), typeof(bool), ServiceFactoryInterfaceType, typeof(IRemotePathTransformation)],
            modifiers: null)
        ?? throw new MissingMethodException(
            nameof(ScpClient),
            ".ctor(ConnectionInfo, bool, IServiceFactory, IRemotePathTransformation)");

    private static readonly FieldInfo SftpClientSessionField =
        typeof(SftpClient).GetField("_sftpSession", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(nameof(SftpClient), "_sftpSession");

    private static readonly MethodInfo SftpSessionRequestLStatAsyncMethod =
        SftpSessionInterfaceType.GetMethod(
            "RequestLStatAsync",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string), typeof(CancellationToken)])
        ?? throw new MissingMethodException("ISftpSession", "RequestLStatAsync");

    private static readonly MethodInfo SftpSessionRequestStatMethod =
        SftpSessionInterfaceType.GetMethod(
            "RequestStat",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string)])
        ?? throw new MissingMethodException("ISftpSession", "RequestStat");

    private static readonly MethodInfo SftpSessionGetCanonicalPathAsyncMethod =
        SftpSessionInterfaceType.GetMethod(
            "GetCanonicalPathAsync",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string), typeof(CancellationToken)])
        ?? throw new MissingMethodException("ISftpSession", "GetCanonicalPathAsync");

    private static readonly MethodInfo SftpSessionRequestSetStatMethod =
        SftpSessionInterfaceType.GetMethod(
            "RequestSetStat",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string), typeof(SftpFileAttributes)])
        ?? throw new MissingMethodException("ISftpSession", "RequestSetStat");

    private static readonly MethodInfo SftpSessionRequestRemoveAsyncMethod =
        SftpSessionInterfaceType.GetMethod(
            "RequestRemoveAsync",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string), typeof(CancellationToken)])
        ?? throw new MissingMethodException("ISftpSession", "RequestRemoveAsync");

    private static readonly MethodInfo SftpSessionRequestRmDirAsyncMethod =
        SftpSessionInterfaceType.GetMethod(
            "RequestRmDirAsync",
            BindingFlags.Instance | BindingFlags.Public,
            [typeof(string), typeof(CancellationToken)])
        ?? throw new MissingMethodException("ISftpSession", "RequestRmDirAsync");

    public static ScpClient CreateMultiplexedScpClient(ConnectionInfo connectionInfo, Session sharedSession)
    {
        ArgumentNullException.ThrowIfNull(connectionInfo);
        ArgumentNullException.ThrowIfNull(sharedSession);

        object realFactory = Activator.CreateInstance(ServiceFactoryImplType, nonPublic: true)
            ?? throw new InvalidOperationException("Failed to create SSH.NET ServiceFactory.");
        object nonOwningSession = CreateNonOwningSessionProxy(sharedSession);
        object factoryProxy = CreateServiceFactoryProxy(
            realFactory,
            connectorOverride: null,
            sharedSessionOverride: nonOwningSession);

        return (ScpClient)ScpClientServiceFactoryCtor.Invoke(
            [connectionInfo, false, factoryProxy, RemotePathTransformation.ShellQuote]);
    }

    public static Task<SftpFileAttributes> LStatAsync(
        SftpClient client,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        object sftpSession = GetActiveSftpSession(client);
        object? result = InvokeUnwrapped(SftpSessionRequestLStatAsyncMethod, sftpSession, [remotePath, ct]);
        return result as Task<SftpFileAttributes>
            ?? throw new InvalidOperationException("SFTP LStatAsync returned unexpected result.");
    }

    public static Task<SftpFileAttributes> StatAsync(
        SftpClient client,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        object sftpSession = GetActiveSftpSession(client);
        return Task.Run(
            () => (SftpFileAttributes)(InvokeUnwrapped(SftpSessionRequestStatMethod, sftpSession, [remotePath])
                ?? throw new InvalidOperationException("SFTP Stat returned null attributes.")),
            ct);
    }

    public static Task<string> GetCanonicalPathAsync(
        SftpClient client,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        object sftpSession = GetActiveSftpSession(client);
        object? result = InvokeUnwrapped(SftpSessionGetCanonicalPathAsyncMethod, sftpSession, [remotePath, ct]);
        return result as Task<string>
            ?? throw new InvalidOperationException("SFTP GetCanonicalPathAsync returned unexpected result.");
    }

    public static Task SetAttributesAsync(
        SftpClient client,
        string remotePath,
        SftpFileAttributes attributes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(attributes);
        object sftpSession = GetActiveSftpSession(client);
        return Task.Run(
            () => InvokeUnwrapped(SftpSessionRequestSetStatMethod, sftpSession, [remotePath, attributes]),
            ct);
    }

    public static Task RemoveFileAsync(
        SftpClient client,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        object sftpSession = GetActiveSftpSession(client);
        object? result = InvokeUnwrapped(SftpSessionRequestRemoveAsyncMethod, sftpSession, [remotePath, ct]);
        return result as Task
            ?? throw new InvalidOperationException("SFTP RequestRemoveAsync returned unexpected result.");
    }

    public static Task RemoveDirectoryAsync(
        SftpClient client,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        object sftpSession = GetActiveSftpSession(client);
        object? result = InvokeUnwrapped(SftpSessionRequestRmDirAsyncMethod, sftpSession, [remotePath, ct]);
        return result as Task
            ?? throw new InvalidOperationException("SFTP RequestRmDirAsync returned unexpected result.");
    }

    private static object GetActiveSftpSession(SftpClient client)
    {
        object? session = SftpClientSessionField.GetValue(client);
        return session ?? throw new IOException("SFTP session is not connected.");
    }
}
