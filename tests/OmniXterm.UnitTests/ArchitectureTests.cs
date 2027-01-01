using System.Reflection;
using NetArchTest.Rules;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Terminal.Core;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class ArchitectureTests
{
    private static readonly string[] ForbiddenUiNamespaces =
    [
        "Avalonia",
        "OmniXterm.UI",
        "System.Windows",
        "PresentationCore",
        "PresentationFramework",
        "Microsoft.UI",
    ];

    [Fact]
    public void Contracts_Should_Have_Zero_External_And_Project_Dependencies()
    {
        Assembly contractsAssembly = typeof(SessionDescriptor).Assembly;
        AssemblyName[] references = contractsAssembly.GetReferencedAssemblies();

        string[] disallowed = references
            .Select(r => r.Name ?? string.Empty)
            .Where(name => !IsAllowedCoreRuntimeAssembly(name))
            .ToArray();

        Assert.Empty(disallowed);

        TestResult archResult = Types.InAssembly(contractsAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Avalonia",
                "OmniXterm.Core",
                "OmniXterm.Terminal.Core",
                "OmniXterm.Protocols.Ssh",
                "OmniXterm.UI",
                "CommunityToolkit")
            .GetResult();

        Assert.True(archResult.IsSuccessful, FormatFailures(archResult));
    }

    [Fact]
    public void Core_Should_Not_Depend_On_Avalonia_UI_Or_TerminalCore()
    {
        Assembly coreAssembly = typeof(AppMetadata).Assembly;
        string[] forbidden = [.. ForbiddenUiNamespaces, "OmniXterm.Terminal.Core"];

        TestResult archResult = Types.InAssembly(coreAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(archResult.IsSuccessful, FormatFailures(archResult));
        AssertNoForbiddenAssemblyReferences(coreAssembly, forbidden);
    }

    [Fact]
    public void TerminalCore_Should_Not_Depend_On_Avalonia_UI_Or_Core()
    {
        Assembly terminalAssembly = typeof(TerminalScreenBuffer).Assembly;
        string[] forbidden = [.. ForbiddenUiNamespaces, "OmniXterm.Core"];

        TestResult archResult = Types.InAssembly(terminalAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(archResult.IsSuccessful, FormatFailures(archResult));
        AssertNoForbiddenAssemblyReferences(terminalAssembly, forbidden);
    }

    [Fact]
    public void ProtocolsSsh_Should_Not_Depend_On_Avalonia_Or_UI()
    {
        Assembly sshAssembly = typeof(SshProtocolModule).Assembly;
        string[] forbidden = [.. ForbiddenUiNamespaces];

        TestResult archResult = Types.InAssembly(sshAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(archResult.IsSuccessful, FormatFailures(archResult));
        AssertNoForbiddenAssemblyReferences(sshAssembly, forbidden);
    }

    private static bool IsAllowedCoreRuntimeAssembly(string assemblyName)
    {
        if (assemblyName.StartsWith("System.Windows", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return assemblyName.Equals("System.Runtime", StringComparison.Ordinal)
            || assemblyName.StartsWith("System.", StringComparison.Ordinal)
            || assemblyName.Equals("netstandard", StringComparison.Ordinal)
            || assemblyName.Equals("mscorlib", StringComparison.Ordinal);
    }

    private static void AssertNoForbiddenAssemblyReferences(Assembly assembly, string[] forbiddenPrefixes)
    {
        string[] violatingRefs = assembly
            .GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty)
            .Where(name => forbiddenPrefixes.Any(prefix =>
                name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.Empty(violatingRefs);
    }

    private static string FormatFailures(TestResult result)
    {
        if (result.FailingTypeNames is null || result.FailingTypeNames.Count == 0)
        {
            return "Architecture rule failed.";
        }

        return "Disallowed dependencies in: " + string.Join(", ", result.FailingTypeNames);
    }
}
