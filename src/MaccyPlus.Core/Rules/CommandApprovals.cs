using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MaccyPlus.Core;

public sealed class CommandApprovals(string folder, IProtector protector)
{
    private readonly string path = Path.Combine(folder, "command-approvals.dat");
    private const string Version = "MaccyPlus command approvals/1";

    public bool IsApproved(Guid actionId, string script)
        => HasApproval(actionId, Digest(script));

    public bool IsAppApproved(Guid actionId, string app)
        => HasApproval(actionId, AppDigest(app));

    private bool HasApproval(Guid actionId, string digest)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var locked = RuleFiles.Lock(path);
            return Read().GetValueOrDefault(actionId) == digest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return false;
        }
    }

    public void Approve(Guid actionId, string script)
        => SaveApproval(actionId, Digest(script));

    public void ApproveApp(Guid actionId, string app)
        => SaveApproval(actionId, AppDigest(app));

    private void SaveApproval(Guid actionId, string digest)
    {
        Directory.CreateDirectory(folder);
        using var locked = RuleFiles.Lock(path);
        Dictionary<Guid, string> approvals;
        try { approvals = Read(); }
        catch (Exception e) when (e is CryptographicException or JsonException) { approvals = []; }
        approvals[actionId] = digest;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, approvals));
        RuleFiles.Write(path, protector.Protect(bytes));
    }

    private Dictionary<Guid, string> Read()
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return []; }
        var data = JsonSerializer.Deserialize<Document>(protector.Unprotect(bytes));
        return data is { Format: Version, Approvals: not null } ? data.Approvals : [];
    }

    private static string Digest(string script) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
    private static string AppDigest(string app) => "resolved-app:" + Digest(app.ToUpperInvariant());
    private sealed record Document(string Format, Dictionary<Guid, string> Approvals);
}
