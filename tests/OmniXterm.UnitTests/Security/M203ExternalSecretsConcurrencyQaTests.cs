using System.Collections.Concurrent;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M203ExternalSecretsConcurrencyQaTests
{
    [Fact]
    public async Task SecretRedactor_ConcurrentRegisterRedactAndClear_IsThreadSafe()
    {
        var redactor = new SecretRedactor();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var errors = new ConcurrentQueue<Exception>();

        var writers = Enumerable.Range(0, 4).Select(id => Task.Run(() => RunWriter(redactor, id, cts.Token, errors)));
        var readers = Enumerable.Range(0, 4).Select(id => Task.Run(() => RunReader(redactor, id, cts.Token, errors)));

        await Task.WhenAll(writers.Concat(readers));
        Assert.Empty(errors);

        redactor.ClearRegisteredSecrets();
        const string finalCanary = "OMNIX_CONC_FINAL_918273";
        redactor.RegisterSecret(finalCanary.AsSpan());
        Assert.Equal("[REDACTED]", redactor.Redact(finalCanary));
    }

    [Theory]
    [InlineData("hook.bat ")]
    [InlineData("TOOL.PS1")]
    [InlineData(@"C:\dir\run.cmd.")]
    public async Task CliHook_BatBadButVariants_AreRejected(string executable)
    {
        var profile = new CliSecretProfile("qa-bat", executable, ["{key}"]);
        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("qa-bat/item"));
    }

    private static void RunWriter(SecretRedactor redactor, int id, CancellationToken ct, ConcurrentQueue<Exception> errors)
    {
        try
        {
            for (var i = 0; !ct.IsCancellationRequested; i++)
            {
                redactor.RegisterSecret($"OMNIX_CONC_SECRET_{id}_{i % 16:D2}".AsSpan());
                if (i % 25 == 0) redactor.ClearRegisteredSecrets();
            }
        }
        catch (Exception ex) { errors.Enqueue(ex); }
    }

    private static void RunReader(SecretRedactor redactor, int id, CancellationToken ct, ConcurrentQueue<Exception> errors)
    {
        try
        {
            for (var i = 0; !ct.IsCancellationRequested; i++)
            {
                var secret = $"OMNIX_CONC_SECRET_{id}_{i % 16:D2}";
                var output = redactor.Redact($"prefix-{secret}-suffix");
                Assert.True(
                    output == $"prefix-{secret}-suffix" || output == "prefix-[REDACTED]-suffix",
                    $"Unexpected redacted output: {output}");
            }
        }
        catch (Exception ex) { errors.Enqueue(ex); }
    }
}
