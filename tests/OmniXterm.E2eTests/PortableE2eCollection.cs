using Xunit;

namespace OmniXterm.E2eTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PortableE2eCollection
{
    public const string Name = "PortableE2e";
}
