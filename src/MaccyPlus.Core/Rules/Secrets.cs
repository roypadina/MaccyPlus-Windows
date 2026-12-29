using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MaccyPlus.Core;

public abstract record SecretResolution
{
    public sealed record None : SecretResolution;
    public sealed record Known(string Secret) : SecretResolution
    {
        public override string ToString() => nameof(Known);
    }
    public sealed record Unavailable : SecretResolution;
}

public interface ISecrets
{
    string Protect(string secret, string? server, string? username);
    SecretResolution Resolve(string? value, string? server, string? username);
}

public sealed class Secrets(IProtector protector) : ISecrets
{
    public const string Prefix = "dpapi:";
    private const string MacPrefix = "keychain:";
    private const byte Version = 1;

    public static bool IsReference(string value) =>
        value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || value.StartsWith(MacPrefix, StringComparison.OrdinalIgnoreCase);

    public string Protect(string secret, string? server, string? username)
    {
        if (secret.Length == 0) return "";
        var entropy = Entropy(server, username);
        var plain = new byte[1 + entropy.Length + Encoding.UTF8.GetByteCount(secret)];
        try
        {
            plain[0] = Version;
            entropy.CopyTo(plain, 1);
            Encoding.UTF8.GetBytes(secret, plain.AsSpan(1 + entropy.Length));
            return Prefix + Convert.ToBase64String(protector.Protect(plain));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public SecretResolution Resolve(string? value, string? server, string? username)
    {
        if (string.IsNullOrEmpty(value)) return new SecretResolution.None();
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return new SecretResolution.Unavailable();
        try
        {
            var plain = protector.Unprotect(Convert.FromBase64String(value[Prefix.Length..]));
            try
            {
                var entropy = Entropy(server, username);
                return plain.Length > 1 + entropy.Length && plain[0] == Version &&
                    CryptographicOperations.FixedTimeEquals(plain.AsSpan(1, entropy.Length), entropy)
                    ? new SecretResolution.Known(Encoding.UTF8.GetString(plain.AsSpan(1 + entropy.Length)))
                    : new SecretResolution.Unavailable();
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return new SecretResolution.Unavailable();
        }
    }

    internal static Uri? ServerUri(string? server)
    {
        var value = server?.Trim() ?? "";
        if (value.Length == 0) value = "https://ntfy.sh";
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
               uri.Host.Length > 0 && uri.UserInfo.Length == 0 && !value.Any(c => char.IsControl(c) || c == '\\')
            ? uri : null;
    }

    private static byte[] Entropy(string? server, string? username)
    {
        var address = ServerUri(server) is { } uri ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') : server?.Trim();
        // IProtector authenticates the envelope. Its purpose and destination are part of the protected bytes.
        return SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { "MaccyPlus ntfy/1", address, username?.Trim() ?? "" }));
    }
}
