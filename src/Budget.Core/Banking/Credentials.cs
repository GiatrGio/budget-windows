using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Budget.Models;

namespace Budget.Banking;

public enum Secret { ApplicationId, PrivateKeyPem }

/// <summary>Where the two things worth protecting are kept: the Enable Banking application ID and its RSA key.</summary>
public interface ISecretStore
{
    string? Get(Secret secret);
    void Set(Secret secret, string? value);
}

/// <summary>
/// Builds the RS256 bearer tokens the Enable Banking API expects. The token is
/// signed locally with the RSA key whose certificate was uploaded to the
/// Enable Banking control panel; the key never leaves this PC.
/// </summary>
public static class Jwt
{
    /// <summary>
    /// A signed token. Enable Banking caps the lifetime at 24 hours; a much
    /// shorter window is used and fresh ones minted.
    /// </summary>
    public static string MakeToken(string applicationId, string privateKeyPem, int lifetimeSeconds = 3600, DateTimeOffset? now = null)
    {
        var issued = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var header = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["alg"] = "RS256", ["kid"] = applicationId, ["typ"] = "JWT" });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = "api.enablebanking.com",
            ["exp"] = issued + lifetimeSeconds,
            ["iat"] = issued,
            ["iss"] = "enablebanking.com"
        });
        var input = $"{Base64Url(header)}.{Base64Url(payload)}";
        using var key = LoadPrivateKey(privateKeyPem);
        var signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{input}.{Base64Url(signature)}";
    }

    /// <summary>Reads both encodings in circulation, PKCS#8 (BEGIN PRIVATE KEY) and PKCS#1 (BEGIN RSA PRIVATE KEY).</summary>
    public static RSA LoadPrivateKey(string pem)
    {
        var body = string.Concat(pem.Split('\r', '\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("-----")));
        byte[] der;
        try { der = Convert.FromBase64String(body); }
        catch (FormatException) { der = []; }
        if (der.Length == 0)
            throw new BudgetException("The private key could not be read. Paste the full PEM file, including the BEGIN and END lines.");

        var rsa = RSA.Create();
        try { rsa.ImportPkcs8PrivateKey(der, out _); return rsa; }
        catch (CryptographicException) { /* not PKCS#8; try the bare form */ }
        try { rsa.ImportRSAPrivateKey(der, out _); return rsa; }
        catch (CryptographicException)
        {
            rsa.Dispose();
            throw new BudgetException("The private key is not an RSA key that can be used for RS256 signing.");
        }
    }

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

/// <summary>
/// Makes the key pair Enable Banking asks for, so nobody has to install
/// openssl: a private key that stays in this PC's protected storage, and a
/// self-signed certificate to upload.
/// </summary>
public static class KeyMaker
{
    public sealed record KeyPair(string PrivateKeyPem, string CertificatePem);

    public static KeyPair Create(int bits = 4096)
    {
        using var rsa = RSA.Create(bits);
        var request = new CertificateRequest("CN=Budget", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new KeyPair(rsa.ExportPkcs8PrivateKeyPem(), SelfSigned(request));
    }

    /// <summary>The certificate that belongs to a key already held, for uploading it again.</summary>
    public static string CertificateFor(string privateKeyPem)
    {
        using var rsa = Jwt.LoadPrivateKey(privateKeyPem);
        return SelfSigned(new CertificateRequest("CN=Budget", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static string SelfSigned(CertificateRequest request)
    {
        // Backdated a day so a slow clock on either side cannot reject it.
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return certificate.ExportCertificatePem() + "\n";
    }
}
