using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EsSoftware.AppStoreConnect;

internal sealed record AscCredentials(string IssuerId, string KeyId, string PrivateKey)
{
    public override string ToString() => $"App Store Connect key {KeyId}";
}

internal static class AscKey
{
    public static ECDsa Import(string pem)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            return key.KeySize == 256 ? key : throw new CryptographicException("The key is not on the P-256 curve.");
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static string? Check(string pem)
    {
        try
        {
            using var key = Import(pem);
            key.SignData([1, 2, 3], HashAlgorithmName.SHA256);
            return null;
        }
        catch (ArgumentException)
        {
            return "The file holds no private key. Choose the .p8 file App Store Connect gave you.";
        }
        catch (CryptographicException)
        {
            return "The file holds no App Store Connect key. Choose the .p8 file App Store Connect gave you.";
        }
    }
}

internal sealed class AscTokens(TimeProvider timeProvider)
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Renewal = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private AscCredentials? _credentials;
    private string? _token;
    private DateTimeOffset _expires;

    public string Get(AscCredentials credentials)
    {
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (_token is null || _credentials != credentials || now >= _expires - Renewal)
            {
                _token = Create(credentials, now);
                _credentials = credentials;
                _expires = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()) + Lifetime;
            }

            return _token;
        }
    }

    internal static string Create(AscCredentials credentials, DateTimeOffset now)
    {
        var issued = now.ToUnixTimeSeconds();
        var header = Json(writer =>
        {
            writer.WriteString("alg", "ES256");
            writer.WriteString("kid", credentials.KeyId);
            writer.WriteString("typ", "JWT");
        });
        var payload = Json(writer =>
        {
            if (credentials.IssuerId.Length > 0)
            {
                writer.WriteString("iss", credentials.IssuerId);
            }
            else
            {
                writer.WriteString("sub", "user");
            }

            writer.WriteNumber("iat", issued);
            writer.WriteNumber("exp", issued + (long)Lifetime.TotalSeconds);
            writer.WriteString("aud", "appstoreconnect-v1");
        });

        var signingInput = $"{Base64Url.EncodeToString(header)}.{Base64Url.EncodeToString(payload)}";
        using var key = AscKey.Import(credentials.PrivateKey);
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
