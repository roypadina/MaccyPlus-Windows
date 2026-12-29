using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using MaccyPlus.Core;

// Keep redirected streams in UTF-8 and use Unicode for a Windows console.
var utf8 = new UTF8Encoding(false);
if (OperatingSystem.IsWindows() && (!Console.IsOutputRedirected || !Console.IsErrorRedirected))
    Console.OutputEncoding = Encoding.Unicode;
using var outputPipe = Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true } : null;
using var errorPipe = Console.IsErrorRedirected ? new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true } : null;
var output = outputPipe ?? Console.Out;
var error = errorPipe ?? Console.Error;
output.NewLine = error.NewLine = "\n";
var protector = new WindowsProtector();
if (args.FirstOrDefault() == "--version")
{
    var info = typeof(WindowsProtector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
    output.WriteLine(info!.InformationalVersion.Split('+', 2)[0]);
    return 0;
}
if (args.FirstOrDefault() is "-h" or "--help" or "help")
    return CommandLine.Run(args, "", TextReader.Null, output, error, protector, inputRedirected: false);

using var identity = WindowsIdentity.GetCurrent();
using var process = Process.GetCurrentProcess();
if (identity.User is not { } sid) return 1;
var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaccyPlus");
var client = new HistoryClient(HistoryPipe.Name(sid.Value, process.SessionId),
    () => AppIsRunning(sid.Value) || FileLock.IsHeld(Path.Combine(folder, "instance.lock")));
var settings = new Lazy<SettingsBridge>(() => new(folder, new NoLog()));
var redirected = Console.IsInputRedirected;
using var input = redirected ? new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: false) : TextReader.Null;
return CommandLine.Run(args, folder, input, output, error, protector, client,
    () => settings.Value.Read(), edit => settings.Value.Update(edit), redirected);

static bool AppIsRunning(string sid)
{
    // The kit reserves this user-specific name for the app in the current Windows session.
    try
    {
        if (!Mutex.TryOpenExisting($@"Local\MaccyPlus-{sid}", out var instance)) return false;
        instance.Dispose();
        return true;
    }
    catch (UnauthorizedAccessException) { return true; }
}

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
