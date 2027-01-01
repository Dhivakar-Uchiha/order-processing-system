using System.Globalization;
using System.Security.Cryptography;
using NSec.Cryptography;

namespace OrderProcessing.Accounts;

/// <summary>
/// Argon2id, version 19 (D-006). The stored text names the algorithm and its numbers, so higher numbers can come later
/// without a change of the stored passwords.
/// </summary>
public sealed class PasswordHasher : IDisposable
{
    private const int MemoryInKiB = 19 * 1024;
    private const int Passes = 2;
    private const int Lanes = 1;
    private const int SaltLength = 16;
    private const int HashLength = 32;

    /// <summary>Each hash needs 19 MiB, so at most 4 run at once and further ones wait.</summary>
    private const int MostAtOnce = 4;

    private readonly SemaphoreSlim _places = new(MostAtOnce);
    private readonly string _dummy;

    public PasswordHasher()
    {
        _dummy = Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(HashLength)));
    }

    public Task<string> HashAsync(string password, CancellationToken cancellationToken) =>
        InPlaceAsync(() => Hash(password), cancellationToken);

    /// <summary>
    /// Checks a password. Without a stored text, because the name is unknown, a dummy is checked, so that the answer
    /// takes the same time (SEC-015).
    /// </summary>
    public Task<bool> CheckAsync(string password, string? stored, CancellationToken cancellationToken) =>
        InPlaceAsync(() => Check(password, stored ?? _dummy) && stored is not null, cancellationToken);

    public void Dispose() => _places.Dispose();

    private async Task<T> InPlaceAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        await _places.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(work, CancellationToken.None);
        }
        finally
        {
            _places.Release();
        }
    }

    private static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Derive(password, salt, MemoryInKiB, Passes, Lanes, HashLength);
        return string.Create(CultureInfo.InvariantCulture,
            $"$argon2id$v=19$m={MemoryInKiB},t={Passes},p={Lanes}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    private static bool Check(string password, string stored)
    {
        var parts = stored.Split('$', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not ["argon2id", "v=19", _, _, _])
        {
            throw new FormatException("A stored password has an unknown format.");
        }

        var numbers = parts[2].Split(',').Select(part => int.Parse(part[2..], CultureInfo.InvariantCulture)).ToArray();
        var expected = Convert.FromBase64String(parts[4]);
        var actual = Derive(password, Convert.FromBase64String(parts[3]), numbers[0], numbers[1], numbers[2], expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Derive(string password, byte[] salt, int memoryInKiB, int passes, int lanes, int length)
    {
        var algorithm = PasswordBasedKeyDerivationAlgorithm.Argon2id(new Argon2Parameters
        {
            DegreeOfParallelism = lanes,
            MemorySize = memoryInKiB,
            NumberOfPasses = passes,
        });
        // NSec takes the bytes of a text as UTF-16. Another form would make all stored hashes worthless.
        return algorithm.DeriveBytes(password, salt, length);
    }
}
