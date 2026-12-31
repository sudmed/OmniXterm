using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Protocols.Local.ConPty;

public sealed class ConPtySessionFactory : IPtySessionFactory
{
    public IPtySession Create(PtyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ConPtySession(options);
    }
}
