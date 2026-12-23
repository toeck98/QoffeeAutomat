namespace QoffeeAutomat.Core.Security;

/// <summary>
/// The password hasher of the product: salted PBKDF2-SHA256 with <see cref="PasswordHasher.Iterations"/> iterations in the format
/// <c>pbkdf2-sha256$600000$&lt;salt&gt;$&lt;hash&gt;</c>. It delegates to <see cref="PasswordHasher"/> unchanged, so hashes with fewer
/// iterations or another scheme are never accepted.
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    /// <inheritdoc />
    public string Hash(string password) => PasswordHasher.Hash(password);

    /// <inheritdoc />
    public bool Verify(string password, string stored) => PasswordHasher.Verify(password, stored);
}
