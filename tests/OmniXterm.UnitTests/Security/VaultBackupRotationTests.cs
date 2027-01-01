using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class VaultBackupRotationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-bak-{Guid.NewGuid():N}");

    public VaultBackupRotationTests()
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
    public async Task CreateAsync_DoesNotCreateBackupFile()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        using var vault = new VaultService(FastOptions(vaultPath));

        await vault.CreateAsync("InitialPass#1".AsMemory());

        Assert.True(File.Exists(vaultPath));
        Assert.False(File.Exists($"{vaultPath}.bak1"));
        Assert.Empty(Directory.GetFiles(_tempDir, "vault.oxv.bak*"));
    }

    [Fact]
    public async Task AtomicSaves_RotateUpToThreeDecryptableBackups_WithoutCreatingBak4()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var options = FastOptions(vaultPath);
        const string password = "BackupMaster#1";

        using (var vault = new VaultService(options))
        {
            await vault.CreateAsync(password.AsMemory());
            await vault.SetSecretAsync("ver", "Version", SecretKind.Password, null, "v1"u8.ToArray());
            Assert.True(File.Exists($"{vaultPath}.bak1"));
            Assert.False(File.Exists($"{vaultPath}.bak2"));

            await vault.SetSecretAsync("ver", "Version", SecretKind.Password, null, "v2"u8.ToArray());
            await vault.SetSecretAsync("ver", "Version", SecretKind.Password, null, "v3"u8.ToArray());
            await vault.SetSecretAsync("ver", "Version", SecretKind.Password, null, "v4"u8.ToArray());
            await vault.SetSecretAsync("ver", "Version", SecretKind.Password, null, "v5"u8.ToArray());
        }

        Assert.True(File.Exists($"{vaultPath}.bak1"));
        Assert.True(File.Exists($"{vaultPath}.bak2"));
        Assert.True(File.Exists($"{vaultPath}.bak3"));
        Assert.False(File.Exists($"{vaultPath}.bak4"));
        Assert.Equal(3, Directory.GetFiles(_tempDir, "vault.oxv.bak*").Length);

        Assert.Equal("v5", await ReadSecretFromFileAsync(vaultPath, password, "ver"));
        Assert.Equal("v4", await ReadSecretFromFileAsync($"{vaultPath}.bak1", password, "ver"));
        Assert.Equal("v3", await ReadSecretFromFileAsync($"{vaultPath}.bak2", password, "ver"));
        Assert.Equal("v2", await ReadSecretFromFileAsync($"{vaultPath}.bak3", password, "ver"));
    }

    [Fact]
    public async Task RotateMasterPassword_FailedAttempt_PreservesVaultAndAllBackups()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var options = FastOptions(vaultPath);
        const string oldPassword = "OldPassword#1";

        using var vault = new VaultService(options);
        await vault.CreateAsync(oldPassword.AsMemory());
        await vault.SetSecretAsync("s1", "Secret", SecretKind.Password, null, "val-1"u8.ToArray());
        await vault.SetSecretAsync("s1", "Secret", SecretKind.Password, null, "val-2"u8.ToArray());

        var bak1Before = await File.ReadAllBytesAsync($"{vaultPath}.bak1");
        var bak2Before = await File.ReadAllBytesAsync($"{vaultPath}.bak2");

        await Assert.ThrowsAsync<CryptographicException>(() =>
            vault.RotateMasterPasswordAsync("WrongPassword#9".AsMemory(), "NewPassword#2".AsMemory()));

        Assert.Equal(bak1Before, await File.ReadAllBytesAsync($"{vaultPath}.bak1"));
        Assert.Equal(bak2Before, await File.ReadAllBytesAsync($"{vaultPath}.bak2"));
        Assert.Equal("val-2", await ReadSecretFromFileAsync(vaultPath, oldPassword, "s1"));
    }

    [Fact]
    public async Task RotateMasterPassword_PurgesAllBackupFilesAndLeavesNoOldPasswordBackup()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var unrelatedPath = Path.Combine(_tempDir, "notes.txt");
        await File.WriteAllTextAsync(unrelatedPath, "keep-me");
        var options = FastOptions(vaultPath);

        using (var vault = new VaultService(options))
        {
            await vault.CreateAsync("OldMaster#1".AsMemory());
            await vault.SetSecretAsync("k", "Key", SecretKind.ApiToken, null, "v1"u8.ToArray());
            await vault.SetSecretAsync("k", "Key", SecretKind.ApiToken, null, "v2"u8.ToArray());
            await vault.SetSecretAsync("k", "Key", SecretKind.ApiToken, null, "v3"u8.ToArray());
            await File.WriteAllBytesAsync($"{vaultPath}.bak99", [1, 2, 3, 4]);

            Assert.Equal(4, Directory.GetFiles(_tempDir, "vault.oxv.bak*").Length);

            await vault.RotateMasterPasswordAsync("OldMaster#1".AsMemory(), "NewMaster#2".AsMemory());
        }

        Assert.Empty(Directory.GetFiles(_tempDir, "vault.oxv.bak*"));
        Assert.True(File.Exists(unrelatedPath));
        Assert.Equal("v3", await ReadSecretFromFileAsync(vaultPath, "NewMaster#2", "k"));

        using var verifyOld = new VaultService(options);
        Assert.False(await verifyOld.UnlockAsync("OldMaster#1".AsMemory()));
    }

    private static async Task<string> ReadSecretFromFileAsync(string path, string password, string secretId)
    {
        using var vault = new VaultService(FastOptions(path));
        Assert.True(await vault.UnlockAsync(password.AsMemory()));
        using var entry = await vault.GetSecretAsync(secretId);
        Assert.NotNull(entry);
        return Encoding.UTF8.GetString(entry.SecretBytes);
    }

    private static VaultOptions FastOptions(string vaultPath) =>
        new(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
}
