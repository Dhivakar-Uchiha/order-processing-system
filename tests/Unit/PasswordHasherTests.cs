using OrderProcessing.Accounts;

namespace OrderProcessing.Tests.Unit;

public sealed class PasswordHasherTests
{
    /// <summary>
    /// Made by another program, OpenSSL, with 19 MiB and 2 passes. Hashes that only this application has made would fit each
    /// other too if it used less memory than their text says. The password went in as UTF-16, as NSec takes a text: with
    /// another form nobody could sign in any more.
    /// </summary>
    private const string HashOfOpenSsl = "$argon2id$v=19$m=19456,t=2,p=1$MDEyMzQ1Njc4OWFiY2RlZg==$bNTgUuii56XMf4dCFBDj9r0l8wpkqGC/9oKEIvv3ufU=";

    [Fact]
    public async Task The_hash_is_the_real_Argon2id_with_the_numbers_in_its_text()
    {
        using var hasher = new PasswordHasher();

        Assert.True(await hasher.CheckAsync("invented-pass-1", HashOfOpenSsl, CancellationToken.None));
        Assert.False(await hasher.CheckAsync("invented-pass-2", HashOfOpenSsl, CancellationToken.None));
    }
}
