using System.Collections.ObjectModel;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions;

public sealed class SessionInheritanceResolver : ISessionInheritanceResolver
{
    public EffectiveSession ResolveEffective(SessionTreeSnapshot snapshot, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        SessionDefinition session = FindSession(snapshot.Sessions, sessionId);
        List<SessionFolder> hierarchy = BuildFolderChain(snapshot.Folders, session.FolderId);

        var accumulator = new EffectiveAccumulator(session.IsReadOnly);
        for (int i = 0; i < hierarchy.Count; i++)
        {
            SessionFolder folder = hierarchy[i];
            if (folder.IsReadOnly)
            {
                accumulator.IsReadOnly = true;
            }

            if (folder.Overrides is not null)
            {
                accumulator.Apply(folder.Overrides);
            }
        }

        if (session.Overrides is not null)
        {
            accumulator.Apply(session.Overrides);
        }

        return accumulator.Build(session);
    }

    private static SessionDefinition FindSession(IReadOnlyList<SessionDefinition> sessions, string sessionId)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            if (string.Equals(sessions[i].Id, sessionId, StringComparison.Ordinal))
            {
                return sessions[i];
            }
        }

        throw new KeyNotFoundException($"Session '{sessionId}' was not found.");
    }

    private static List<SessionFolder> BuildFolderChain(
        IReadOnlyList<SessionFolder> folders,
        string? startingFolderId)
    {
        var chain = new List<SessionFolder>();
        if (string.IsNullOrWhiteSpace(startingFolderId) || folders.Count == 0)
        {
            return chain;
        }

        var folderMap = new Dictionary<string, SessionFolder>(folders.Count, StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            folderMap.TryAdd(folders[i].Id, folders[i]);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? currentId = startingFolderId;

        while (!string.IsNullOrWhiteSpace(currentId))
        {
            if (!visited.Add(currentId))
            {
                throw new InvalidOperationException(
                    $"Cycle detected in session folder hierarchy at folder '{currentId}'.");
            }

            if (!folderMap.TryGetValue(currentId, out SessionFolder? folder))
            {
                break;
            }

            chain.Add(folder);
            currentId = folder.ParentId;
        }

        chain.Reverse();
        return chain;
    }

    private sealed class EffectiveAccumulator(bool initialReadOnly)
    {
        private string? _username;
        private string? _credentialRef;
        private ProxyConfig? _proxy;
        private string _themeName = EffectiveSession.DefaultThemeName;
        private string _fontFamily = EffectiveSession.DefaultFontFamily;
        private double _fontSize = EffectiveSession.DefaultFontSize;
        private bool _sftpAutoOpen;
        private bool _x11Forwarding;
        private int _keepAliveSeconds = EffectiveSession.DefaultKeepAliveSeconds;
        private readonly List<string> _tags = [];
        private readonly HashSet<string> _seenTags = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _envVars = new(StringComparer.Ordinal);

        public bool IsReadOnly { get; set; } = initialReadOnly;

        public void Apply(SessionOverrides overrides)
        {
            if (overrides.Username is not null) _username = overrides.Username;
            if (overrides.CredentialRef is not null) _credentialRef = overrides.CredentialRef;
            if (overrides.Proxy is not null) _proxy = overrides.Proxy;
            if (overrides.ThemeName is not null) _themeName = overrides.ThemeName;
            if (overrides.FontFamily is not null) _fontFamily = overrides.FontFamily;
            if (overrides.FontSize is not null) _fontSize = overrides.FontSize.Value;
            if (overrides.SftpAutoOpen is not null) _sftpAutoOpen = overrides.SftpAutoOpen.Value;
            if (overrides.X11Forwarding is not null) _x11Forwarding = overrides.X11Forwarding.Value;
            if (overrides.KeepAliveSeconds is not null) _keepAliveSeconds = overrides.KeepAliveSeconds.Value;

            MergeTags(overrides.Tags);
            MergeEnvironmentVariables(overrides.EnvironmentVariables);
        }

        public EffectiveSession Build(SessionDefinition session)
        {
            IReadOnlyList<string> tags = _tags.Count == 0
                ? Array.Empty<string>()
                : _tags.ToArray();

            IReadOnlyDictionary<string, string> envVars = _envVars.Count == 0
                ? ReadOnlyDictionary<string, string>.Empty
                : new ReadOnlyDictionary<string, string>(_envVars);

            return new EffectiveSession(
                Id: session.Id,
                Name: session.Name,
                Protocol: session.Protocol,
                Host: session.Host,
                Port: session.Port,
                Username: _username,
                CredentialRef: _credentialRef,
                Proxy: _proxy,
                ThemeName: _themeName,
                FontFamily: _fontFamily,
                FontSize: _fontSize,
                SftpAutoOpen: _sftpAutoOpen,
                X11Forwarding: _x11Forwarding,
                KeepAliveSeconds: _keepAliveSeconds,
                Tags: tags,
                EnvironmentVariables: envVars,
                ProtocolOptions: SessionNonSecretGuard.CloneReadOnlyDictionary(session.ProtocolOptions),
                IsFavorite: session.IsFavorite,
                Notes: session.Notes,
                IsReadOnly: IsReadOnly);
        }

        private void MergeTags(IReadOnlyList<string>? tags)
        {
            if (tags is null)
            {
                return;
            }

            for (int i = 0; i < tags.Count; i++)
            {
                string tag = tags[i];
                if (!string.IsNullOrWhiteSpace(tag) && _seenTags.Add(tag))
                {
                    _tags.Add(tag);
                }
            }
        }

        private void MergeEnvironmentVariables(IReadOnlyDictionary<string, string>? envVars)
        {
            if (envVars is null)
            {
                return;
            }

            foreach (KeyValuePair<string, string> pair in envVars)
            {
                _envVars[pair.Key] = pair.Value;
            }
        }
    }
}
