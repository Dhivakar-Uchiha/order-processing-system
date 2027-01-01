namespace OrderProcessing.Platform;

/// <summary>Holds the key of the tokens in memory (D-005). The setup fills it before the port opens.</summary>
public sealed class SigningKey
{
    public const int Length = 32;

    private byte[]? _value;

    public byte[] Value => _value ?? throw new InvalidOperationException("The signing key has not been set yet.");

    public void Set(byte[] key)
    {
        if (key.Length != Length)
        {
            throw new ArgumentException($"The signing key must have {Length} bytes.", nameof(key));
        }

        if (Interlocked.CompareExchange(ref _value, key, null) is not null)
        {
            throw new InvalidOperationException("The signing key can be set only once.");
        }
    }
}
