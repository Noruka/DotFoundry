using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotFoundry.Security.Services;

/// <summary>
/// Self-signed certificates OpenIddict uses to sign and encrypt tokens. They are created the first time in the keys
/// folder (<see cref="SecurityOptions.KeysPath"/>, a volume in Docker) and reused on later startups, so issued tokens
/// stay valid across deployments.
/// </summary>
public static class SecurityCertificates
{
    public static X509Certificate2 Signing(string keysPath) => LoadOrCreate(Path.Combine(keysPath, "openiddict-signing.pfx"), "CN=DotFoundry OpenIddict Signing", X509KeyUsageFlags.DigitalSignature);

    public static X509Certificate2 Encryption(string keysPath) => LoadOrCreate(Path.Combine(keysPath, "openiddict-encryption.pfx"), "CN=DotFoundry OpenIddict Encryption", X509KeyUsageFlags.KeyEncipherment);

    private static X509Certificate2 LoadOrCreate(string path, string subject, X509KeyUsageFlags usage)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            File.WriteAllBytes(path, created.Export(X509ContentType.Pfx));
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.EphemeralKeySet);
    }
}
