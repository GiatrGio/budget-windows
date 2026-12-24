using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
/// signed locally with the RSA key that belongs to the application registered in
/// the Enable Banking control panel; the key never leaves this PC.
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
/// The file the Enable Banking control panel downloads when an application is
/// registered: the private key, in a file named after the application's ID. So
/// one file holds everything Budget needs.
/// </summary>
public static partial class KeyFile
{
    /// <summary>The ID in a name like "0f3c…-….pem", also when the browser added " (1)" to it. Null when the file was renamed.</summary>
    public static string? ApplicationIdIn(string fileName) => IdPattern().Match(fileName) is { Success: true } match ? match.Value.ToLowerInvariant() : null;

    /// <summary>What is wrong with a chosen file, in words; null when it holds a key that can be used.</summary>
    public static string? ProblemWith(string contents)
    {
        if (contents.Contains("BEGIN CERTIFICATE") || contents.Contains("BEGIN PUBLIC KEY"))
            return "That is a certificate or a public key. Budget needs the private key: the .pem file your browser downloaded when you pressed Register.";
        if (!contents.Contains("PRIVATE KEY")) return "That is not the key file. Look for a file with a long name ending in .pem, most likely in your Downloads folder.";
        try { using var key = Jwt.LoadPrivateKey(contents); return null; }
        catch (BudgetException e) { return e.Message; }
    }

    [GeneratedRegex("[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")]
    private static partial Regex IdPattern();
}
