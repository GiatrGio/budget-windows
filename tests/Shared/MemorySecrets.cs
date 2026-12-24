using Budget.Banking;

namespace Budget.Tests;

internal sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<Secret, string> _values = [];
    public string? Get(Secret secret) => _values.GetValueOrDefault(secret);
    public void Set(Secret secret, string? value)
    {
        if (string.IsNullOrEmpty(value)) _values.Remove(secret); else _values[secret] = value;
    }
}
