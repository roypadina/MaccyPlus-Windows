using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using MaccyPlus.Core;

// Agents pipe UTF-8, whatever code page this console has. Without a byte order mark: the output is read by programs.
Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
using var identity = WindowsIdentity.GetCurrent();
using var process = Process.GetCurrentProcess();
if (identity.User is not { } sid) return 1;
var client = new HistoryClient(HistoryPipe.Name(sid.Value, process.SessionId));
var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaccyPlus");
var settings = new Lazy<SettingsBridge>(() => new(folder, new NoLog()));
return CommandLine.Run(args, new WindowsProtector(), client, () => settings.Value.Read(), edit => settings.Value.Update(edit));

internal sealed class WindowsProtector : IProtector
{
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] cipher) => ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
}

internal sealed class NoLog : ILog
{
    public void Info(string message) { }
    public void Error(string message) { }
}
