using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Agent.Hosting;
using QoffeeAutomat.Core.Security;

namespace QoffeeAutomat.Agent.Tests.Auth;

/// <summary>
/// Guards the password hashing of the product (PLAN.md S09 item 1, D-017): the test hosts replace the hasher with
/// <see cref="FastTestPasswordHasher"/>, so this test builds the agent exactly as it runs, without any service override, and checks
/// that it hashes with PBKDF2-SHA256 and 600 000 iterations and refuses a test hash.
/// </summary>
[Trait("Category", "Auth")]
public sealed class ProductionPasswordHasherTests : IDisposable
{
    private const string Password = "correct horse battery staple";

    private readonly TempDataDirectory _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task The_agent_hashes_with_pbkdf2_and_600000_iterations_and_refuses_a_test_hash()
    {
        var options = new AgentOptions(Platform: "simulated", DataDir: _data.Path, UiPort: 0, LinkPort: 0);
        WebApplication app = AgentHost.Build(options);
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
