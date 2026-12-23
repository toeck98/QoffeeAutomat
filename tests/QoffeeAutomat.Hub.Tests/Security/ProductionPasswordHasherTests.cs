using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Core.Security;
using QoffeeAutomat.Hub.Hosting;

namespace QoffeeAutomat.Hub.Tests.Security;

/// <summary>
/// Guards the password hashing of the product (PLAN.md S09 item 1, S20 "Hub security" item 1): the test hosts replace the hasher with
/// <see cref="FastTestPasswordHasher"/>, so this test builds the hub exactly as it runs, without any service override, and checks that it
/// hashes with PBKDF2-SHA256 and 600 000 iterations and refuses a test hash.
/// </summary>
[Trait("Category", "Security")]
public sealed class ProductionPasswordHasherTests
{
    private const string Password = "correct horse battery staple";

    [Fact]
    public async Task The_hub_hashes_with_pbkdf2_and_600000_iterations_and_refuses_a_test_hash()
    {
        using var directory = new TempDirectory();
        var options = new HubOptions
        {
            DataDir = directory.Below("data"),
            Port = 0,
            Bind = "127.0.0.1",
            Tls = HubTlsMode.SelfSigned,
            LogFormat = HubLogFormat.Text,
        };

        WebApplication app = HubHost.Build(options);
        try
        {
            IPasswordHasher hasher = app.Services.GetRequiredService<IPasswordHasher>();
            Assert.IsType<Pbkdf2PasswordHasher>(hasher);

            string hash = hasher.Hash(Password);
            Assert.StartsWith("pbkdf2-sha256$600000$", hash, StringComparison.Ordinal);
            Assert.True(hasher.Verify(Password, hash));

            string testHash = new FastTestPasswordHasher().Hash(Password);
            Assert.StartsWith(FastTestPasswordHasher.Scheme + "$", testHash, StringComparison.Ordinal);
            Assert.False(hasher.Verify(Password, testHash));

            // And the other way round: the test hasher never accepts a hash of the product.
            Assert.False(new FastTestPasswordHasher().Verify(Password, hash));
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}
