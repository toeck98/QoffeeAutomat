namespace QoffeeAutomat.Core.Security;

/// <summary>
/// Hashes and checks passwords (PLAN.md S09 item 1). The product registers <see cref="Pbkdf2PasswordHasher"/>; the
/// abstraction exists so that the agent and the hub take the hasher from dependency injection instead of calling
/// <see cref="PasswordHasher"/> directly.
/// </summary>
public interface IPasswordHasher
{
    /// <summary>Hashes a password with a new random salt.</summary>
    /// <param name="password">The password.</param>
    /// <returns>The stored form.</returns>
    string Hash(string password);

    /// <summary>Checks a password against a stored hash in constant time.</summary>
    /// <param name="password">The password to check.</param>
    /// <param name="stored">The stored form made by <see cref="Hash"/>.</param>
    /// <returns>True when the password matches; false for a wrong password and for a malformed or foreign hash.</returns>
    bool Verify(string password, string stored);
}
