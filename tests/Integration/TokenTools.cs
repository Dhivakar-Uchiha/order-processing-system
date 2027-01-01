using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using OrderProcessing.Platform;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

/// <summary>Takes tokens apart and puts them together again by hand, so that a forged one differs in exactly one point.</summary>
internal static class TokenTools
{
    public static byte[] KeyOf(TestApp app) => app.Services.GetRequiredService<SigningKey>().Value;

    public static JsonObject PayloadOf(string token) =>
        JsonNode.Parse(Base64Url.DecodeFromChars(token.Split('.')[1]))!.AsObject();

    /// <summary>The number of the session as it stands in the token.</summary>
    public static byte[] SessionNumberOf(string token) => Base64Url.DecodeFromChars(PayloadOf(token)["sid"]!.GetValue<string>());

    /// <summary>The same token with a changed payload and a right signature.</summary>
    public static string Changed(string token, byte[] key, Action<JsonObject> change)
    {
        var payload = PayloadOf(token);
        change(payload);
        return Signed(token.Split('.')[0], Encoded(payload.ToJsonString()), key);
    }

    /// <summary>The same token with a changed payload and the old signature, which does not fit any more.</summary>
    public static string ChangedWithoutKey(string token, Action<JsonObject> change)
    {
        var payload = PayloadOf(token);
        change(payload);
        var parts = token.Split('.');
        return $"{parts[0]}.{Encoded(payload.ToJsonString())}.{parts[2]}";
    }

    public static string SignedWithAnotherKey(string token)
    {
        var parts = token.Split('.');
        return Signed(parts[0], parts[1], RandomNumberGenerator.GetBytes(32));
    }

    public static string WithoutAlgorithm(string token) => $"{Encoded("""{"alg":"none","typ":"JWT"}""")}.{token.Split('.')[1]}.";

    public static string SignedWithHs384(string token, byte[] key)
    {
        var content = $"{Encoded("""{"alg":"HS384","typ":"JWT"}""")}.{token.Split('.')[1]}";
        return $"{content}.{Base64Url.EncodeToString(HMACSHA384.HashData(key, Encoding.ASCII.GetBytes(content)))}";
    }

    /// <summary>
    /// Key and signature are right, and only the name of the algorithm is another one for the same calculation. Nothing but the
    /// list of allowed algorithms refuses it. HS384 is refused without the list too, because the key is too short for it.
    /// </summary>
    public static string WithSecondNameOfAlgorithm(string token, byte[] key) => Signed(
        Encoded("""{"alg":"http://www.w3.org/2001/04/xmldsig-more#hmac-sha256","typ":"JWT"}"""), token.Split('.')[1], key);

    public static string WithOtherFirstLetterOfSignature(string token)
    {
        var parts = token.Split('.');
        return $"{parts[0]}.{parts[1]}.{(parts[2][0] == 'A' ? 'B' : 'A')}{parts[2][1..]}";
    }

    /// <summary>The body of an answer without the one thing that differs in every answer.</summary>
    public static string WithoutReference(Answer answer) => answer.Text.Replace(answer.ReferenceNumber, "", StringComparison.Ordinal);

    private static string Signed(string header, string payload, byte[] key)
    {
        var signature = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes($"{header}.{payload}"));
        return $"{header}.{payload}.{Base64Url.EncodeToString(signature)}";
    }

    private static string Encoded(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
}
