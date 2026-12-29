namespace MaccyPlus.Core;

/// <summary>DPAPI for this Windows user. Throws CryptographicException when the bytes are not this user's or damaged.</summary>
public interface IProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] cipher);
}

/// <summary>What actions do on the PC. Every method may throw; the engine turns that into a notice.</summary>
public interface IShell
{
    /// <summary>In the default program of its scheme.</summary>
    void OpenUrl(Uri url);
    /// <param name="app">File name (chrome.exe), full path or app id of a program.</param>
    void OpenInApp(string fileOrUrl, string app);
    /// <summary>The full executable path or packaged app id that would be launched.</summary>
    string? ResolveApp(string app) => null;
    /// <summary>Launch the resolved target without looking up the original app name again.</summary>
    void OpenResolvedApp(string fileOrUrl, string app) => throw new NotSupportedException();
    /// <summary>A folder opens; a file is selected in its folder.</summary>
    void Reveal(string path);
    /// <summary>In the file's default program. A program or script is never started: it is revealed.</summary>
    void OpenFile(string path);
    /// <summary>PowerShell. The text goes in on standard input, never into the command line.</summary>
    Task RunCommand(string script, string text, CancellationToken stop);
}

/// <summary>Short messages to the user. They never hold clipboard contents.</summary>
public interface INotices
{
    void Show(string text);
    void Beep();
}

/// <summary>A log for diagnosis. Never clipboard contents, titles, topics, servers, paths or exception messages.</summary>
public interface ILog
{
    void Info(string message);
    void Error(string message);
}
