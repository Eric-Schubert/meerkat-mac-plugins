using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using EsSoftware.MacDev;

namespace EsSoftware.Signing;

internal sealed record SigningIdentity(string Sha1, string Name, string? Reason);

internal sealed record SigningCertificate(
    string Sha1,
    string Kind,
    string Holder,
    string TeamId,
    string TeamName,
    DateTimeOffset NotBefore,
    DateTimeOffset Expires,
    string? Reason) : IExpiring
{
    public const string RevokedReason = "CSSMERR_TP_CERT_REVOKED";

    public bool IsRevoked => Reason == RevokedReason;

    public bool IsPush => Kind.Contains("Push Services", StringComparison.Ordinal);

    public string GroupKey => IsPush ? $"{Kind}|{TeamId}|{Holder}" : $"{Kind}|{TeamId}";

    public string Team => TeamName.Length == 0 ? TeamId : TeamName;

    public string Subject => IsPush ? Holder : Team;

    public string? Note => Reason switch
    {
        null or "CSSMERR_TP_CERT_EXPIRED" or RevokedReason => null,
        "CSSMERR_TP_NOT_TRUSTED" => "not trusted",
        "CSSMERR_TP_CERT_NOT_VALID_YET" => "not valid yet",
        _ => Reason,
    };
}

internal sealed class KeychainException(string message) : Exception(message);

internal sealed class KeychainClient(ICommandRunner runner)
{
    public const string SecurityPath = "/usr/bin/security";

    public async Task<IReadOnlyList<SigningCertificate>> CertificatesAsync(CancellationToken cancellationToken)
    {
        var identities = await RunAsync(["find-identity"], cancellationToken);
        if (!identities.Succeeded)
        {
            throw new KeychainException($"security find-identity failed: {identities.Explain()}");
        }

        var parsed = KeychainParser.ParseIdentities(identities.Output);
        if (parsed.Count == 0)
        {
            return [];
        }

        var certificates = await RunAsync(["find-certificate", "-a", "-p"], cancellationToken);
        if (!certificates.Succeeded && certificates.Output.Length == 0)
        {
            throw new KeychainException($"security find-certificate failed: {certificates.Explain()}");
        }

        return await Task.Run(() => KeychainParser.Combine(parsed, certificates.Output), cancellationToken);
    }

    private Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        runner.RunAsync(new Command(SecurityPath, arguments) { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken);
}

internal static partial class KeychainParser
{
    public static readonly IReadOnlyList<string> Kinds =
    [
        "Apple Development",
        "Apple Distribution",
        "iPhone Developer",
        "iPhone Distribution",
        "Mac Developer",
        "3rd Party Mac Developer Application",
        "3rd Party Mac Developer Installer",
        "Developer ID Application",
        "Developer ID Installer",
        "Apple Push Services",
        "Apple Sandbox Push Services",
        "Apple Development IOS Push Services",
        "Apple Production IOS Push Services",
        "Apple Development Mac Push Services",
        "Apple Production Mac Push Services",
    ];

    private const string CommonNameOid = "2.5.4.3";
    private const string OrganizationOid = "2.5.4.10";
    private const string OrganizationalUnitOid = "2.5.4.11";

    public static IReadOnlyList<SigningIdentity> ParseIdentities(string output)
    {
        var identities = new Dictionary<string, SigningIdentity>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n'))
        {
            var match = IdentityLine().Match(line.TrimEnd('\r'));
            if (match.Success)
            {
                var sha1 = match.Groups["sha1"].Value.ToUpperInvariant();
                var reason = match.Groups["reason"].Success ? match.Groups["reason"].Value : null;
                identities.TryAdd(sha1, new SigningIdentity(sha1, match.Groups["name"].Value, reason));
            }
        }

        return identities.Values.ToList();
    }

    public static IReadOnlyList<SigningCertificate> Combine(IReadOnlyList<SigningIdentity> identities, string pemOutput)
    {
        var wanted = identities.ToDictionary(identity => identity.Sha1, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, SigningCertificate>(StringComparer.OrdinalIgnoreCase);
        foreach (var der in PemBlocks(pemOutput))
        {
            var certificate = Read(der, wanted);
            if (certificate is not null)
            {
                found.TryAdd(certificate.Sha1, certificate);
            }
        }

        return found.Values.ToList();
    }

    public static (string Kind, string Holder)? SplitCommonName(string commonName)
    {
        var colon = commonName.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        var kind = commonName[..colon];
        return Kinds.Contains(kind, StringComparer.Ordinal) ? (kind, commonName[(colon + 2)..].Trim()) : null;
    }

    private static SigningCertificate? Read(byte[] der, Dictionary<string, SigningIdentity> wanted)
    {
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificate(der);
            if (!wanted.TryGetValue(certificate.Thumbprint, out var identity))
            {
                return null;
            }

            var names = Names(certificate.SubjectName);
            if (!names.TryGetValue(CommonNameOid, out var commonName) || SplitCommonName(commonName) is not { } split)
            {
                return null;
            }

            return new SigningCertificate(
                identity.Sha1,
                split.Kind,
                split.Holder,
                names.GetValueOrDefault(OrganizationalUnitOid) ?? string.Empty,
                names.GetValueOrDefault(OrganizationOid) ?? string.Empty,
                new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
                identity.Reason);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> Names(X500DistinguishedName name)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in name.EnumerateRelativeDistinguishedNames())
        {
            if (!part.HasMultipleElements && part.GetSingleElementType().Value is { } oid && part.GetSingleElementValue() is { } value)
            {
                names.TryAdd(oid, value);
            }
        }

        return names;
    }

    private static IEnumerable<byte[]> PemBlocks(string output)
    {
        StringBuilder? block = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "-----BEGIN CERTIFICATE-----")
            {
                block = new StringBuilder();
            }
            else if (line == "-----END CERTIFICATE-----" && block is not null)
            {
                var bytes = Decode(block.ToString());
                block = null;
                if (bytes is not null)
                {
                    yield return bytes;
                }
            }
            else
            {
                block?.Append(line);
            }
        }
    }

    private static byte[]? Decode(string base64)
    {
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex("""^\s*\d+\)\s+(?<sha1>[0-9A-Fa-f]{40})\s+"(?<name>.*)"(?:\s+\((?<reason>[^()]*)\))?\s*$""")]
    private static partial Regex IdentityLine();
}
