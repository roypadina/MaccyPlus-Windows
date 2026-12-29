using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MaccyPlus.App.Tests;

internal static class WindowsSandboxProbe
{
    internal const string Argument = "--sandbox-probe";

    internal static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || args[0] != Argument) return false;
        if (args.Length != 4)
        {
            exitCode = 2;
            return true;
        }
        var read = TryFile(() => File.ReadAllText(args[1]));
        var write = TryFile(() => File.WriteAllText(args[2], "probe"));
        var net = Connect(int.Parse(args[3], CultureInfo.InvariantCulture)).GetAwaiter().GetResult();
        Console.WriteLine(JsonSerializer.Serialize(new Result(read, write, net)));
        return true;
    }

    private static int TryFile(Action act)
    {
        try { act(); return 0; }
        catch (UnauthorizedAccessException ex) { return ex.HResult & 0xffff; }
    }

    private static async Task<int> Connect(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), deadline.Token);
            return 0;
        }
        catch (SocketException ex) { return (int)ex.SocketErrorCode; }
        catch (OperationCanceledException) { return (int)SocketError.TimedOut; }
    }

    internal sealed record Result(int DataRead, int ProgramWrite, int Loopback);
}
