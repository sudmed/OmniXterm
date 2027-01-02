using System.Net.Sockets;
using System.Reflection;
using Renci.SshNet;
using Renci.SshNet.Messages;

namespace OmniXterm.Protocols.Ssh.Transport;

internal static partial class SshNetInteropBridge
{
    private static readonly Assembly SshNetAssembly = typeof(SshClient).Assembly;
    private static readonly Type ServiceFactoryInterfaceType = GetRequiredType("Renci.SshNet.IServiceFactory");
    private static readonly Type ServiceFactoryImplType = GetRequiredType("Renci.SshNet.ServiceFactory");
    private static readonly Type ConnectorInterfaceType = GetRequiredType("Renci.SshNet.Connection.IConnector");
    private static readonly Type SocketFactoryInterfaceType = GetRequiredType("Renci.SshNet.Connection.ISocketFactory");
    private static readonly Type SessionInterfaceType = GetRequiredType("Renci.SshNet.ISession");

    private static readonly ConstructorInfo SessionInternalCtor =
        typeof(Session).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ConnectionInfo), ServiceFactoryInterfaceType, SocketFactoryInterfaceType],
            modifiers: null)
        ?? throw new MissingMethodException(nameof(Session), ".ctor(ConnectionInfo, IServiceFactory, ISocketFactory)");

    private static readonly PropertyInfo BaseClientSessionProperty =
        typeof(BaseClient).GetProperty("Session", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMemberException(nameof(BaseClient), "Session");

    private static readonly PropertyInfo SessionNextChannelProperty =
        typeof(Session).GetProperty("NextChannelNumber", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMemberException(nameof(Session), "NextChannelNumber");

    private static readonly MethodInfo SessionSendMessageMethod =
        typeof(Session).GetMethod("SendMessage", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(Message)])
        ?? throw new MissingMemberException(nameof(Session), "SendMessage");

    private static readonly MethodInfo SessionTrySendMessageMethod =
        typeof(Session).GetMethod("TrySendMessage", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(Message)])
        ?? throw new MissingMemberException(nameof(Session), "TrySendMessage");

    private static readonly ConstructorInfo SshClientServiceFactoryCtor =
        typeof(SshClient).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ConnectionInfo), typeof(bool), ServiceFactoryInterfaceType],
            modifiers: null)
        ?? throw new MissingMethodException(nameof(SshClient), ".ctor(ConnectionInfo, bool, IServiceFactory)");

    private static readonly ConstructorInfo SftpClientServiceFactoryCtor =
        typeof(SftpClient).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ConnectionInfo), typeof(bool), ServiceFactoryInterfaceType],
            modifiers: null)
        ?? throw new MissingMethodException(nameof(SftpClient), ".ctor(ConnectionInfo, bool, IServiceFactory)");

    public static SshClient CreateSshClientWithConnector(
        ConnectionInfo connectionInfo,
        Func<CancellationToken, Task<Socket>> socketFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionInfo);
        ArgumentNullException.ThrowIfNull(socketFactory);

        object realFactory = Activator.CreateInstance(ServiceFactoryImplType, nonPublic: true)
            ?? throw new InvalidOperationException("Failed to create SSH.NET ServiceFactory.");
        object connectorProxy = CreateConnectorProxy(socketFactory);
        object factoryProxy = CreateServiceFactoryProxy(realFactory, connectorOverride: connectorProxy, sharedSessionOverride: null);
        return (SshClient)SshClientServiceFactoryCtor.Invoke([connectionInfo, false, factoryProxy]);
    }

    public static SftpClient CreateMultiplexedSftpClient(ConnectionInfo connectionInfo, Session sharedSession)
    {
        ArgumentNullException.ThrowIfNull(connectionInfo);
        ArgumentNullException.ThrowIfNull(sharedSession);

        object realFactory = Activator.CreateInstance(ServiceFactoryImplType, nonPublic: true)
            ?? throw new InvalidOperationException("Failed to create SSH.NET ServiceFactory.");
        object nonOwningSession = CreateNonOwningSessionProxy(sharedSession);
        object factoryProxy = CreateServiceFactoryProxy(realFactory, connectorOverride: null, sharedSessionOverride: nonOwningSession);
        return (SftpClient)SftpClientServiceFactoryCtor.Invoke([connectionInfo, false, factoryProxy]);
    }

    public static Session GetSession(BaseClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        object? session = BaseClientSessionProperty.GetValue(client);
        return session as Session
            ?? throw new InvalidOperationException("SSH client does not have an active connected Session.");
    }

    public static uint AllocateChannelNumber(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (uint)(SessionNextChannelProperty.GetValue(session)
            ?? throw new InvalidOperationException("Unable to allocate SSH channel number."));
    }

    public static void SendMessage(Session session, Message message)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(message);
        InvokeUnwrapped(SessionSendMessageMethod, session, [message]);
    }

    public static bool TrySendMessage(Session session, Message message)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(message);
        return (bool)(InvokeUnwrapped(SessionTrySendMessageMethod, session, [message]) ?? false);
    }

    private static object CreateServiceFactoryProxy(
        object innerFactory,
        object? connectorOverride,
        object? sharedSessionOverride)
    {
        object proxy = CreateDispatchProxy(ServiceFactoryInterfaceType, typeof(ServiceFactoryDispatchProxy));
        var typed = (ServiceFactoryDispatchProxy)proxy;
        typed.Initialize(innerFactory, connectorOverride, sharedSessionOverride);
        return proxy;
    }

    private static object CreateConnectorProxy(Func<CancellationToken, Task<Socket>> socketFactory)
    {
        object proxy = CreateDispatchProxy(ConnectorInterfaceType, typeof(CustomConnectorDispatchProxy));
        var typed = (CustomConnectorDispatchProxy)proxy;
        typed.Initialize(socketFactory);
        return proxy;
    }

    private static object CreateNonOwningSessionProxy(Session sharedSession)
    {
        object proxy = CreateDispatchProxy(SessionInterfaceType, typeof(NonOwningSessionDispatchProxy));
        var typed = (NonOwningSessionDispatchProxy)proxy;
        typed.Initialize(sharedSession);
        return proxy;
    }

    private static object CreateDispatchProxy(Type interfaceType, Type proxyType)
    {
        MethodInfo createMethod = typeof(DispatchProxy)
            .GetMethod(nameof(DispatchProxy.Create), BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
            ?? throw new MissingMethodException(nameof(DispatchProxy), nameof(DispatchProxy.Create));
        MethodInfo generic = createMethod.MakeGenericMethod(interfaceType, proxyType);
        return generic.Invoke(null, null)
            ?? throw new InvalidOperationException($"Failed to create DispatchProxy for {interfaceType.Name}.");
    }

    private static Type GetRequiredType(string fullName) =>
        SshNetAssembly.GetType(fullName)
        ?? throw new TypeLoadException($"Required SSH.NET type '{fullName}' was not found.");

    internal static object? InvokeUnwrapped(MethodInfo method, object target, object?[]? args)
    {
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    internal class ServiceFactoryDispatchProxy : DispatchProxy
    {
        private object? _inner;
        private object? _connectorOverride;
        private object? _sharedSessionOverride;

        public void Initialize(object inner, object? connectorOverride, object? sharedSessionOverride)
        {
            _inner = inner;
            _connectorOverride = connectorOverride;
            _sharedSessionOverride = sharedSessionOverride;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (_connectorOverride is not null && string.Equals(targetMethod.Name, "CreateConnector", StringComparison.Ordinal))
            {
                return _connectorOverride;
            }

            if (_sharedSessionOverride is not null && string.Equals(targetMethod.Name, "CreateSession", StringComparison.Ordinal))
            {
                return _sharedSessionOverride;
            }

            if (_connectorOverride is not null
                && string.Equals(targetMethod.Name, "CreateSession", StringComparison.Ordinal)
                && args is { Length: 2 })
            {
                return SessionInternalCtor.Invoke([args[0], this, args[1]]);
            }

            return InvokeUnwrapped(targetMethod, _inner!, args);
        }
    }

    internal class CustomConnectorDispatchProxy : DispatchProxy
    {
        private Func<CancellationToken, Task<Socket>>? _socketFactory;

        public void Initialize(Func<CancellationToken, Task<Socket>> socketFactory)
        {
            _socketFactory = socketFactory;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (string.Equals(targetMethod.Name, "ConnectAsync", StringComparison.Ordinal))
            {
                CancellationToken ct = args is { Length: >= 2 } && args[1] is CancellationToken token
                    ? token
                    : CancellationToken.None;
                return _socketFactory!(ct);
            }

            if (string.Equals(targetMethod.Name, "Connect", StringComparison.Ordinal))
            {
                return _socketFactory!(CancellationToken.None).GetAwaiter().GetResult();
            }

            throw new NotSupportedException($"Unexpected IConnector method '{targetMethod.Name}'.");
        }
    }

    internal class NonOwningSessionDispatchProxy : DispatchProxy
    {
        private Session? _session;

        public void Initialize(Session session)
        {
            _session = session;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            return targetMethod.Name switch
            {
                "Connect" => null,
                "ConnectAsync" => Task.CompletedTask,
                "Disconnect" => null,
                "OnDisconnecting" => null,
                "Dispose" => null,
                _ => InvokeUnwrapped(targetMethod, _session!, args),
            };
        }
    }
}
