namespace OmniXterm.Contracts.Sessions;

public interface ISessionInheritanceResolver
{
    EffectiveSession ResolveEffective(SessionTreeSnapshot snapshot, string sessionId);
}

public interface ISessionSearchService
{
    IReadOnlyList<SessionSearchHit> FuzzySearch(
        SessionTreeSnapshot snapshot,
        string query,
        int maxResults = 100);
}

public interface ISessionRepository
{
    Task<SessionTreeSnapshot> LoadAsync(CancellationToken ct = default);

    Task SaveAsync(SessionTreeSnapshot snapshot, CancellationToken ct = default);

    EffectiveSession ResolveEffective(SessionTreeSnapshot snapshot, string sessionId);

    IReadOnlyList<SessionSearchHit> FuzzySearch(
        SessionTreeSnapshot snapshot,
        string query,
        int maxResults = 100);
}
