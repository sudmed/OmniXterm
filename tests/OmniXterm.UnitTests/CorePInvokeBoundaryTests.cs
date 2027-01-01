using System.Reflection;
using System.Runtime.InteropServices;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.UI;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class CorePInvokeBoundaryTests
{
    private const BindingFlags AllDeclaredMethods =
        BindingFlags.Public |
        BindingFlags.NonPublic |
        BindingFlags.Static |
        BindingFlags.Instance |
        BindingFlags.DeclaredOnly;

    [Fact]
    public void PureCoreAssemblies_ContainZeroPInvokeMethods()
    {
        Assembly[] pureAssemblies =
        [
            typeof(SessionDescriptor).Assembly,
            typeof(AppMetadata).Assembly,
            typeof(TerminalScreenBuffer).Assembly,
            typeof(SshProtocolModule).Assembly,
        ];

        var violations = new List<string>();
        foreach (Assembly assembly in pureAssemblies)
        {
            foreach (MethodInfo method in EnumeratePInvokeMethods(assembly))
            {
                violations.Add($"{assembly.GetName().Name}: {method.DeclaringType?.FullName}.{method.Name}");
            }
        }

        Assert.True(
            violations.Count == 0,
            "Pure net10.0 assemblies must contain zero P/Invoke declarations. Found:\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void PlatformAssemblies_AllPInvokesCarrySystem32SearchPath()
    {
        Assembly[] platformAssemblies =
        [
            typeof(ConPtySession).Assembly,
            typeof(App).Assembly,
        ];

        int totalPInvokesChecked = 0;
        var missingSearchPath = new List<string>();

        foreach (Assembly assembly in platformAssemblies)
        {
            foreach (MethodInfo method in EnumeratePInvokeMethods(assembly))
            {
                totalPInvokesChecked++;
                DefaultDllImportSearchPathsAttribute? attr =
                    method.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>(inherit: false) ??
                    assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();

                if (attr is null || attr.Paths != DllImportSearchPath.System32)
                {
                    missingSearchPath.Add(
                        $"{assembly.GetName().Name}: {method.DeclaringType?.FullName}.{method.Name} (paths={attr?.Paths.ToString() ?? "<missing>"})");
                }
            }
        }

        Assert.True(totalPInvokesChecked > 0, "Expected at least one P/Invoke method in platform assemblies.");
        Assert.True(
            missingSearchPath.Count == 0,
            "Every P/Invoke method in platform assemblies must carry [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]. Missing:\n" +
            string.Join("\n", missingSearchPath));
    }

    private static IEnumerable<MethodInfo> EnumeratePInvokeMethods(Assembly assembly)
    {
        foreach (Type type in assembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(AllDeclaredMethods))
            {
                bool isPInvoke =
                    (method.Attributes & MethodAttributes.PinvokeImpl) != 0 ||
                    method.IsDefined(typeof(DllImportAttribute), inherit: false) ||
                    method.IsDefined(typeof(LibraryImportAttribute), inherit: false);

                if (isPInvoke)
                {
                    yield return method;
                }
            }
        }
    }
}
