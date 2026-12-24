using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Budget.Banking;
using Budget.Models;

namespace Budget.Services;

/// <summary>
/// The bank API credentials, encrypted by Windows (DPAPI) for this user
/// account: the file is unreadable to anyone else, and on any other PC.
/// </summary>
internal sealed class ProtectedSecrets(string path) : ISecretStore
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("Budget bank credentials");
    private Dictionary<string, string>? _values;

    public string? Get(Secret secret) => Read().GetValueOrDefault(secret.ToString());

    public void Set(Secret secret, string? value)
    {
        var values = new Dictionary<string, string>(Read());
        if (string.IsNullOrEmpty(value)) values.Remove(secret.ToString());
        else values[secret.ToString()] = value;
        try
        {
            var sealedBytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(values), Purpose, DataProtectionScope.CurrentUser);
            // Written beside and swapped in, so a crash cannot leave half a file.
            var beside = path + ".new";
            File.WriteAllBytes(beside, sealedBytes);
            File.Move(beside, path, overwrite: true);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new BudgetException($"The bank credentials could not be saved on this PC: {e.Message}");
        }
        _values = values;
    }

    private Dictionary<string, string> Read()
    {
        if (_values is not null) return _values;
        try
        {
            if (File.Exists(path))
                _values = JsonSerializer.Deserialize<Dictionary<string, string>>(ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            // Copied from another PC or account: as good as not there.
        }
        return _values ??= [];
    }
}
