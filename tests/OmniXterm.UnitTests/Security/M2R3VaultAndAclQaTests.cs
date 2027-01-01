using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.UI;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M2R3VaultAndAclQaTests : IDisposable
{
    private const BindingFlags AllDeclaredMethods =
        BindingFlags.Public |
        BindingFlags.NonPublic |
        BindingFlags.Static |
        BindingFlags.Instance |
        BindingFlags.DeclaredOnly;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-m2r3-qa-{Guid.NewGuid():N}");

    public M2R3VaultAndAclQaTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Win32SecurityTypes_MovedOutOfCore_IntoProtocolsLocalSecurity()
    {
        string[] expectedWin32TypeNames =
        [
            "SafeCredentialHandle",
            "WindowsCredentialStore",
            "WindowsCredentialSecretProvider",
            "WindowsDataProtector",
            "WindowsHelloUnlockProvider",
            "WindowsSystemLockMonitor",
            "WindowsUserOnlyAclProtector",
        ];

        var coreTypeNames = typeof(AppMetadata).Assembly
            .GetTypes()
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        var localSecurityTypes = typeof(WindowsDataProtector).Assembly
            .GetTypes()
            .Where(t => string.Equals(t.Namespace, "OmniXterm.Protocols.Local.Security", StringComparison.Ordinal))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (string typeName in expectedWin32TypeNames)
        {
            Assert.DoesNotContain(typeName, coreTypeNames);
            Assert.Contains(typeName, localSecurityTypes);
        }

        Assert.True(typeof(IUserOnlyPathAclProtector).IsAssignableFrom(typeof(WindowsUserOnlyAclProtector)));
    }

    [Fact]
    public void PlatformAssemblies_EveryPInvokeMethod_DirectlyDeclaresSystem32SearchPath()
    {
        Assembly[] platformAssemblies =
        [
            typeof(ConPtySession).Assembly,
            typeof(App).Assembly,
        ];

        int checkedCount = 0;
        var missingDirectAttr = new List<string>();

        foreach (Assembly assembly in platformAssemblies)
        {
            foreach (Type type in assembly.GetTypes())
            {
                foreach (MethodInfo method in type.GetMethods(AllDeclaredMethods))
                {
                    bool isPInvoke =
                        (method.Attributes & MethodAttributes.PinvokeImpl) != 0 ||
                        method.IsDefined(typeof(DllImportAttribute), inherit: false) ||
                        method.IsDefined(typeof(LibraryImportAttribute), inherit: false);

                    if (!isPInvoke)
                    {
                        continue;
                    }

                    checkedCount++;
                    DefaultDllImportSearchPathsAttribute? methodAttr =
                        method.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>(inherit: false);
                    if (methodAttr is null || methodAttr.Paths != DllImportSearchPath.System32)
                    {
                        missingDirectAttr.Add($"{assembly.GetName().Name}: {type.FullName}.{method.Name}");
                    }
                }
            }
        }

        Assert.True(checkedCount > 0);
        Assert.Empty(missingDirectAttr);
    }

    [Fact]
    public async Task FirstSaveAfterCreate_RotatesEmptyInitialVaultIntoBak1_LeavingZeroTmpFiles()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        const string password = "InitialSnapshot#1";

        using (var vault = new VaultService(FastOptions(vaultPath)))
        {
            await vault.CreateAsync(password.AsMemory());
            Assert.Empty(Directory.GetFiles(_tempDir, "vault.oxv.bak*"));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

            await vault.SetSecretAsync("s1", "First", SecretKind.Password, "admin", "secret-1"u8.ToArray());
        }

        Assert.True(File.Exists($"{vaultPath}.bak1"));
        Assert.False(File.Exists($"{vaultPath}.bak2"));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        using var bak1 = new VaultService(FastOptions($"{vaultPath}.bak1"));
        Assert.True(await bak1.UnlockAsync(password.AsMemory()));
        Assert.Empty(await bak1.ListSecretsAsync());
    }

    [Fact]
    public async Task DeleteSecretAsync_RotatesBackups_AndPreservesDeletedSecretInBak1()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        const string password = "DeleteRotate#1";

        using (var vault = new VaultService(FastOptions(vaultPath)))
        {
            await vault.CreateAsync(password.AsMemory());
            await vault.SetSecretAsync("a", "A", SecretKind.Password, null, "val-a"u8.ToArray());
            await vault.SetSecretAsync("b", "B", SecretKind.Password, null, "val-b"u8.ToArray());
            await vault.SetSecretAsync("c", "C", SecretKind.Password, null, "val-c"u8.ToArray());
            await vault.DeleteSecretAsync("a");
        }

        Assert.Equal(3, Directory.GetFiles(_tempDir, "vault.oxv.bak*").Length);
        Assert.False(File.Exists($"{vaultPath}.bak4"));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        Assert.Null(await TryReadSecretFromFileAsync(vaultPath, password, "a"));
        Assert.Equal("val-b", await TryReadSecretFromFileAsync(vaultPath, password, "b"));
        Assert.Equal("val-c", await TryReadSecretFromFileAsync(vaultPath, password, "c"));

        Assert.Equal("val-a", await TryReadSecretFromFileAsync($"{vaultPath}.bak1", password, "a"));
        Assert.Equal("val-c", await TryReadSecretFromFileAsync($"{vaultPath}.bak1", password, "c"));

        Assert.Equal("val-b", await TryReadSecretFromFileAsync($"{vaultPath}.bak2", password, "b"));
        Assert.Null(await TryReadSecretFromFileAsync($"{vaultPath}.bak2", password, "c"));

        Assert.Equal("val-a", await TryReadSecretFromFileAsync($"{vaultPath}.bak3", password, "a"));
        Assert.Null(await TryReadSecretFromFileAsync($"{vaultPath}.bak3", password, "b"));
    }

    [Fact]
    public async Task FailedMasterPasswordRotation_PreservesAllThreeBackupsAndStrayFilesByteForByte()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        const string oldPassword = "OldGuard#1";

        using var vault = new VaultService(FastOptions(vaultPath));
        await vault.CreateAsync(oldPassword.AsMemory());
        for (int i = 1; i <= 4; i++)
        {
            await vault.SetSecretAsync("k", "Key", SecretKind.ApiToken, null, Encoding.UTF8.GetBytes($"gen-{i}"));
        }

        string strayOld = $"{vaultPath}.bak.old";
        await File.WriteAllBytesAsync(strayOld, [0xDE, 0xAD, 0xBE, 0xEF]);

        string[] paths = [vaultPath, $"{vaultPath}.bak1", $"{vaultPath}.bak2", $"{vaultPath}.bak3", strayOld];
        byte[][] snapshotsBefore = await Task.WhenAll(paths.Select(p => File.ReadAllBytesAsync(p)));

        await Assert.ThrowsAsync<CryptographicException>(() =>
            vault.RotateMasterPasswordAsync("WrongCurrent#9".AsMemory(), "NewGuard#2".AsMemory()));

        for (int i = 0; i < paths.Length; i++)
        {
            Assert.True(File.Exists(paths[i]));
            Assert.Equal(snapshotsBefore[i], await File.ReadAllBytesAsync(paths[i]));
        }

        Assert.Equal("gen-4", await TryReadSecretFromFileAsync(vaultPath, oldPassword, "k"));
    }

    [Fact]
    public async Task MasterPasswordRotation_PurgesAllStrayBackups_KeepsSiblingVaultBackups_AndResumesUnderNewPassword()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var siblingBackup = Path.Combine(_tempDir, "other.oxv.bak1");
        await File.WriteAllBytesAsync(siblingBackup, [1, 2, 3]);

        using (var vault = new VaultService(FastOptions(vaultPath)))
        {
            await vault.CreateAsync("Pass#1".AsMemory());
            await vault.SetSecretAsync("tok", "Token", SecretKind.ApiToken, null, "v1"u8.ToArray());
            await vault.SetSecretAsync("tok", "Token", SecretKind.ApiToken, null, "v2"u8.ToArray());
            await vault.SetSecretAsync("tok", "Token", SecretKind.ApiToken, null, "v3"u8.ToArray());
            await File.WriteAllBytesAsync($"{vaultPath}.bak.old", [4, 5]);
            await File.WriteAllBytesAsync($"{vaultPath}.bak99", [6, 7]);
            await File.WriteAllBytesAsync($"{vaultPath}.bak4", [8, 9]);

            await vault.RotateMasterPasswordAsync("Pass#1".AsMemory(), "Pass#2".AsMemory());

            Assert.Empty(Directory.GetFiles(_tempDir, "vault.oxv.bak*"));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
            Assert.True(File.Exists(siblingBackup));

            await vault.SetSecretAsync("tok", "Token", SecretKind.ApiToken, null, "v4"u8.ToArray());
            Assert.True(File.Exists($"{vaultPath}.bak1"));

            using var bak1OldCheck = new VaultService(FastOptions($"{vaultPath}.bak1"));
            Assert.False(await bak1OldCheck.UnlockAsync("Pass#1".AsMemory()));
            Assert.Equal("v3", await TryReadSecretFromFileAsync($"{vaultPath}.bak1", "Pass#2", "tok"));

            await vault.RotateMasterPasswordAsync("Pass#2".AsMemory(), "Pass#3".AsMemory());
        }

        Assert.Empty(Directory.GetFiles(_tempDir, "vault.oxv.bak*"));
        Assert.Equal("v4", await TryReadSecretFromFileAsync(vaultPath, "Pass#3", "tok"));
        Assert.True(File.Exists(siblingBackup));

        using var verifyOld = new VaultService(FastOptions(vaultPath));
        Assert.False(await verifyOld.UnlockAsync("Pass#1".AsMemory()));
        Assert.False(await verifyOld.UnlockAsync("Pass#2".AsMemory()));
    }

    [Fact]
    public void WindowsUserOnlyAclProtector_StripsInheritedRulesOnExistingPaths_AndIsIdempotent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        AssertExistingPathsAclHardening();
    }

    [SupportedOSPlatform("windows")]
    private void AssertExistingPathsAclHardening()
    {
        string targetDir = Path.Combine(_tempDir, "existing-inherited-dir");
        Directory.CreateDirectory(targetDir);
        string targetFile = Path.Combine(targetDir, "session-test.oxsb");
        File.WriteAllBytes(targetFile, [0x01, 0x02, 0x03]);

        Assert.False(new DirectoryInfo(targetDir).GetAccessControl().AreAccessRulesProtected);
        Assert.False(new FileInfo(targetFile).GetAccessControl().AreAccessRulesProtected);

        var protector = new WindowsUserOnlyAclProtector();
        protector.ProtectDirectory(targetDir);
        protector.ProtectDirectory(targetDir);
        protector.ProtectFile(targetFile);
        protector.ProtectFile(targetFile);

        SecurityIdentifier currentUserSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user SID unavailable.");

        AssertSingleCurrentUserFullControl(new DirectoryInfo(targetDir).GetAccessControl(), currentUserSid);
        AssertSingleCurrentUserFullControl(new FileInfo(targetFile).GetAccessControl(), currentUserSid);
    }

    [SupportedOSPlatform("windows")]
    private static void AssertSingleCurrentUserFullControl(
        FileSystemSecurity security,
        SecurityIdentifier expectedSid)
    {
        Assert.True(security.AreAccessRulesProtected);
        AuthorizationRuleCollection inherited = security.GetAccessRules(
            includeExplicit: false,
            includeInherited: true,
            typeof(SecurityIdentifier));
        Assert.Empty(inherited.Cast<FileSystemAccessRule>());

        AuthorizationRuleCollection explicitRules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: false,
            typeof(SecurityIdentifier));
        FileSystemAccessRule onlyRule = Assert.Single(explicitRules.Cast<FileSystemAccessRule>());
        Assert.Equal(expectedSid, onlyRule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, onlyRule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, onlyRule.FileSystemRights);
    }

    private static async Task<string?> TryReadSecretFromFileAsync(string path, string password, string secretId)
    {
        using var vault = new VaultService(FastOptions(path));
        Assert.True(await vault.UnlockAsync(password.AsMemory()));
        using var entry = await vault.GetSecretAsync(secretId);
        return entry is null ? null : Encoding.UTF8.GetString(entry.SecretBytes);
    }

    private static VaultOptions FastOptions(string vaultPath) =>
        new(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
}
