using System.Security.Cryptography;
using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public sealed class DpapiProtector : IProtector
{
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] cipher) => ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
}
