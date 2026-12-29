using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using MaccyPlus.Core;

using var identity = WindowsIdentity.GetCurrent();
using var process = Process.GetCurrentProcess();
if (identity.User is not { } sid) return 1;
var client = new HistoryClient(HistoryPipe.Name(sid.Value, process.SessionId));
return CommandLine.Run(args, new WindowsProtector(), client);

internal sealed class WindowsProtector : IProtector
{
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] cipher) => ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
}
