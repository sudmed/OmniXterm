using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Local.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class WindowsCredentialProviderTests
{
    [Fact]
    public async Task Provider_ResolvesFromStore_AndNormalizesUriPrefix()
    {
        var store = new InMemoryWindowsCredentialStore(isSupported: true);
        store.WriteGeneric("omnixterm/prod", "deploy", "s3cr3t-wincred"u8);

        var provider = new WindowsCredentialSecretProvider(store);
        Assert.Equal("wincred", provider.Scheme);
        Assert.True(provider.IsUnlocked);

        using var direct = await provider.GetSecretAsync("omnixterm/prod");
        Assert.NotNull(direct);
        Assert.Equal("deploy", direct.Username);
        Assert.Equal("s3cr3t-wincred", Encoding.UTF8.GetString(direct.SecretBytes));

        using var withSlashes = await provider.GetSecretAsync("//omnixterm/prod");
        Assert.NotNull(withSlashes);
        Assert.Equal("s3cr3t-wincred", Encoding.UTF8.GetString(withSlashes.SecretBytes));

        Assert.Null(await provider.GetSecretAsync("omnixterm/missing"));
    }

    [Fact]
    public async Task Provider_ThrowsPlatformNotSupported_WhenStoreUnsupported()
    {
        var store = new InMemoryWindowsCredentialStore(isSupported: false);
        var provider = new WindowsCredentialSecretProvider(store);

        Assert.False(provider.IsUnlocked);
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => provider.GetSecretAsync("omnixterm/prod"));
    }

    [Fact]
    public async Task WindowsCredentialStore_RoundTripsOnWindows_OrReportsUnsupportedElsewhere()
    {
        var store = new WindowsCredentialStore();
        Assert.Equal(OperatingSystem.IsWindows(), store.IsSupported);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => store.ReadGeneric("omnix-missing"));
            Assert.Throws<PlatformNotSupportedException>(() => store.WriteGeneric("omnix-missing", "u", "p"u8));
            Assert.Throws<PlatformNotSupportedException>(() => store.DeleteGeneric("omnix-missing"));
            return;
        }

        var target = $"omnixterm-test-{Guid.NewGuid():N}";
        try
        {
            store.WriteGeneric(target, "ci-user", "wincred-secret-val"u8);

            using var readBack = store.ReadGeneric(target);
            Assert.NotNull(readBack);
            Assert.Equal("ci-user", readBack.UserName);
            Assert.Equal("wincred-secret-val", Encoding.UTF8.GetString(readBack.SecretBytes));

            var enumerated = store.EnumerateGenericTargets("omnixterm-test-*");
            Assert.Contains(target, enumerated);

            var provider = new WindowsCredentialSecretProvider(store);
            using var entry = await provider.GetSecretAsync(target);
            Assert.NotNull(entry);
            Assert.Equal("wincred-secret-val", Encoding.UTF8.GetString(entry.SecretBytes));

            Assert.True(store.DeleteGeneric(target));
            Assert.False(store.DeleteGeneric(target));
            Assert.Null(store.ReadGeneric(target));
        }
        finally
        {
            store.DeleteGeneric(target);
        }
    }

    private sealed class InMemoryWindowsCredentialStore(bool isSupported) : IWindowsCredentialStore
    {
        private readonly Dictionary<string, (string? User, byte[] Secret)> _items = new(StringComparer.Ordinal);

        public bool IsSupported { get; } = isSupported;

        public WindowsCredentialRecord? ReadGeneric(string targetName)
        {
            if (!IsSupported)
            {
                throw new PlatformNotSupportedException();
            }

            return _items.TryGetValue(targetName, out var entry)
                ? new WindowsCredentialRecord(targetName, entry.User, entry.Secret.ToArray())
                : null;
        }

        public void WriteGeneric(string targetName, string? userName, ReadOnlySpan<byte> secretBytes)
        {
            if (!IsSupported)
            {
                throw new PlatformNotSupportedException();
            }

            if (_items.TryGetValue(targetName, out var existing))
            {
                CryptographicOperations.ZeroMemory(existing.Secret);
            }

            _items[targetName] = (userName, secretBytes.ToArray());
        }

        public bool DeleteGeneric(string targetName)
        {
            if (!IsSupported)
            {
                throw new PlatformNotSupportedException();
            }

            if (_items.Remove(targetName, out var existing))
            {
                CryptographicOperations.ZeroMemory(existing.Secret);
                return true;
            }

            return false;
        }
    }
}
