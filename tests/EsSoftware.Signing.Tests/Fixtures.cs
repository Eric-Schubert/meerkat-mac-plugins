using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;

namespace EsSoftware.Signing.Tests;

internal sealed class FakeOverlayCommands : IOverlayCommands
{
    public List<Uri> Opened { get; } = [];

    public void OpenSettings()
    {
    }

    public void OpenUrl(Uri url) => Opened.Add(url);
}

internal sealed class FakeSettingsStore : IWidgetSettingsStore
{
    private readonly Dictionary<string, object> _saved = new(StringComparer.Ordinal);

    public event EventHandler? Reloaded;

    public T Load<T>(string widgetId)
        where T : class, new() =>
        _saved.TryGetValue(widgetId, out var value) && value is T settings ? settings : new T();

    public void Save<T>(string widgetId, T settings)
        where T : class => _saved[widgetId] = settings;

    public void EditByHand<T>(string widgetId, T settings)
        where T : class
    {
        _saved[widgetId] = settings;
        Reloaded?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeKeychain
{
    public const string IdentityCommand = "security find-identity";
    public const string CertificateCommand = "security find-certificate -a -p";

    private readonly StringBuilder _identities = new();
    private readonly StringBuilder _pems = new();
    private int _count;

    public FakeKeychain Add(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter, string? reason = null, bool withKey = true)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest(subject, key, HashAlgorithmName.SHA256).CreateSelfSigned(notBefore, notAfter);
        var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        if (withKey)
        {
            _count++;
            _identities.Append(CultureInfo.InvariantCulture, $"  {_count}) {certificate.Thumbprint} \"{name}\"")
                .Append(reason is null ? string.Empty : $" ({reason})")
                .Append('\n');
        }

        _pems.Append(CultureInfo.InvariantCulture, $"SHA-256 hash: {Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256))}\n")
            .Append(CultureInfo.InvariantCulture, $"SHA-1 hash: {certificate.Thumbprint}\n")
            .Append(certificate.ExportCertificatePem())
            .Append('\n');
        return this;
    }

    public string Identities =>
        $"\nPolicy: X.509 Basic\n  Matching identities\n{_identities}     {_count} identities found\n\n  Valid identities only\n     0 valid identities found\n";

    public string Pems => _pems.ToString();

    public FakeCommandRunner Runner() =>
        new FakeCommandRunner().Answer(IdentityCommand, Identities).Answer(CertificateCommand, Pems);
}

internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "es-signing-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Profiles);
        Directory.CreateDirectory(Legacy);
        Directory.CreateDirectory(Trash);
    }

    public string Root { get; }

    public string Profiles => Path.Combine(Root, "Provisioning Profiles");

    public string Legacy => Path.Combine(Root, "MobileDevice");

    public string Trash => Path.Combine(Root, ".Trash");

    public ProvisioningProfiles Library() => new([Profiles, Legacy], Trash);

    public string Write(string folder, string uuid, byte[] blob, string extension = ".mobileprovision")
    {
        var path = Path.Combine(folder, uuid + extension);
        File.WriteAllBytes(path, blob);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

internal static class Blobs
{
    private static readonly byte[] Envelope = [0x30, 0x82, 0x31, 0xEB, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x02, 0xA0, 0x82, 0x00, 0x3C, 0xFF];
    private static readonly byte[] Signature = [0xA0, 0x82, 0x0B, 0x3C, 0x00, 0x3C, 0x2F, 0x70, 0x6C, 0x31, 0x00, 0xFF];

    public static byte[] Profile(
        string name,
        string uuid,
        DateTimeOffset expires,
        string appId = "TEAM000001.com.example.app",
        string[]? devices = null,
        bool getTaskAllow = false,
        bool allDevices = false,
        string platform = "iOS")
    {
        var deviceList = devices is null
            ? string.Empty
            : $"<key>ProvisionedDevices</key><array>{string.Concat(devices.Select(device => $"<string>{device}</string>"))}</array>";
        var plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>AppIDName</key>
                <string>Example</string>
                <key>CreationDate</key>
                <date>2026-01-01T00:00:00Z</date>
                <key>DeveloperCertificates</key>
                <array><data>MIIBAAEC</data></array>
                <key>Entitlements</key>
                <dict>
                    <key>application-identifier</key>
                    <string>{appId}</string>
                    <key>get-task-allow</key>
                    <{(getTaskAllow ? "true" : "false")}/>
                    <key>Name</key>
                    <string>not the name of the profile</string>
                </dict>
                <key>ExpirationDate</key>
                <date>{expires.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}</date>
                <key>Name</key>
                <string>{name}</string>
                <key>Platform</key>
                <array><string>{platform}</string></array>
                {deviceList}
                {(allDevices ? "<key>ProvisionsAllDevices</key><true/>" : string.Empty)}
                <key>TeamIdentifier</key>
                <array><string>TEAM000001</string></array>
                <key>TeamName</key>
                <string>Example Team</string>
                <key>UUID</key>
                <string>{uuid}</string>
                <key>Version</key>
                <integer>1</integer>
            </dict>
            </plist>
            """;
        return [.. Envelope, .. Encoding.UTF8.GetBytes(plist), .. Signature];
    }
}
