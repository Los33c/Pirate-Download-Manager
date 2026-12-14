using System.Security.Cryptography;
using System.Text.Json;

namespace PDM.Core;

public sealed record RequestSecrets(string? Cookies = null, string? Login = null, string? Password = null)
{
    public string? Protect()
    {
        if (string.IsNullOrEmpty(Cookies) && string.IsNullOrEmpty(Login)) return null;
        var json = JsonSerializer.SerializeToUtf8Bytes(this, CoreJson.Default.RequestSecrets);
        return Convert.ToBase64String(ProtectedData.Protect(json, null, DataProtectionScope.CurrentUser));
    }

    public static RequestSecrets Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return new();
        try
        {
            var json = ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize(json, CoreJson.Default.RequestSecrets) ?? new();
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return new(); }
    }
}
