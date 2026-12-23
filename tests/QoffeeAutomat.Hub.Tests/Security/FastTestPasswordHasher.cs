using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QoffeeAutomat.Core.Security;

namespace QoffeeAutomat.Hub.Tests.Security;

/// <summary>
/// A password hasher for test hosts only: salted PBKDF2-SHA256 with <see cref="Iterations"/> iterations under its own scheme
/// <see cref="Scheme"/>, so a test host does not spend a quarter of a second per hash. It never produces or accepts the product format
/// (<c>pbkdf2-sha256$...</c>), and the product hasher never accepts its hashes; the guard test
/// <see cref="ProductionPasswordHasherTests"/> checks the second half against the unchanged registrations of the hub.
/// </summary>
/// <remarks>The agent tests have their own copy: test projects share no code through a product assembly.</remarks>
internal sealed class FastTestPasswordHasher : IPasswordHasher
{
    /// <summary>The scheme of a test hash; deliberately not the scheme of the product.</summary>
    public const string Scheme = "test-pbkdf2-sha256";

    /// <summary>The iteration count of every test hash; nothing else is accepted.</summary>
    public const int Iterations = 1_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int PartCount = 4;

    /// <summary>Replaces the password hasher of a test host (hub or agent) with this one.</summary>
    public static void Use(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.RemoveAll<IPasswordHasher>();
        services.AddSingleton<IPasswordHasher>(new FastTestPasswordHasher());
    }

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        try
        {
            return string.Join('$', Scheme, Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hash);
        }
    }

    public bool Verify(string password, string stored)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(stored);

        string[] parts = stored.Split('$');
        if (parts.Length != PartCount
            || !string.Equals(parts[0], Scheme, StringComparison.Ordinal)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int iterations)
            || iterations != Iterations)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length != SaltBytes || expected.Length != HashBytes)
        {
            return false;
        }

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        try
        {
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }
}
