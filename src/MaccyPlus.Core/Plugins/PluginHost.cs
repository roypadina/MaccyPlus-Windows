using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace MaccyPlus.Core;

/// <summary>The worker loop. The Windows entry point checks isolation before calling it.</summary>
public static class PluginHost
{
    public const string Argument = "--plugin-host";
    internal static readonly TimeSpan CallBudget = TimeSpan.FromMilliseconds(250);

    public static int Run(Stream stdin, Stream stdout) => Run(stdin, stdout, () => Environment.Exit(3));

    internal static int Run(Stream stdin, Stream stdout, Action? abort)
    {
        using var deadline = new WallClock(abort);
        var entries = new Dictionary<string, Runtime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (PluginWire.Read<PluginRequest>(stdin, PluginWire.MaxRequest) is { } request)
            {
                if (!Valid(request)) return 2;
                PluginReply reply;
                var terminate = false;
                try
                {
                    if (!entries.TryGetValue(request.Entry, out var engine))
                    {
                        if (request.Script is null || entries.Count >= PluginManifest.MaxScripts) return 2;
                        engine = new Runtime(request.Script, deadline);
                        entries.Add(request.Entry, engine);
                    }
                    else if (request.Script is not null)
                        return 2;
                    reply = new(null, request.Texts.Select(text => engine.Call(request.Function, text, request.Condition)).ToArray());
                }
                catch (Exception ex) when (ex is TimeoutException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                {
                    reply = new("timeout", null);
                    terminate = true;
                }
                catch (MemoryLimitExceededException)
                {
                    reply = new("memory", null);
                    terminate = true;
                }
                catch (Exception ex) when (ex is Acornima.ParseErrorException or JavaScriptException or RecursionDepthOverflowException)
                {
                    reply = new("load", null);
                }

                PluginWire.Write(stdout, PluginWire.Encode(reply, PluginWire.MaxResponse));
                if (terminate) return 0;
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or InvalidOperationException)
        {
            return 2;
        }
    }

    private static bool Valid(PluginRequest request) =>
        request.Entry is not null && PluginManifest.IsSafeEntry(request.Entry)
        && request.Function is { Length: > 0 and <= 512 }
        && (request.Script is null || Encoding.UTF8.GetByteCount(request.Script) <= PluginManifest.MaxScriptBytes)
        && request.Texts is { Length: > 0 and <= PluginWire.MaxBatch }
        && (request.Condition || request.Texts.Length == 1)
        && request.Texts.All(text => text is { Length: <= PluginWire.MaxTextChars });

    private sealed class Runtime
    {
        private readonly Engine engine;
        private readonly JsValue dispatch;
        private readonly WallClock deadline;

        internal Runtime(string source, WallClock deadline)
        {
            this.deadline = deadline;
            engine = new Engine(options =>
            {
                options.Constraint(deadline);
                options.LimitMemory(32_000_000);
                options.LimitRecursion(128);
                options.Constraints.RegexTimeout = CallBudget;
                options.Constraints.PromiseTimeout = CallBudget;
                options.Constraints.MaxArraySize = 256_000;
                options.Constraints.StackOverflowGuard = true;
                options.DisableStringCompilation();
                options.Interop.Enabled = false;
                options.Interop.AllowGetType = false;
                options.Interop.AllowSystemReflection = false;
                options.Modules.RegisterRequire = false;
            });
            dispatch = engine.Evaluate("""
                ((global, apply) => (name, text) => {
                    const fn = global[name];
                    return typeof fn === 'function' ? apply(fn, undefined, [text]) : null;
                })(globalThis, Reflect.apply)
                """);
            deadline.Begin();
            try
            {
                engine.Execute(source);
                engine.Advanced.ProcessTasks();
                deadline.Check();
            }
            finally { deadline.End(); }
        }

        internal JsonElement Call(string function, string text, bool condition)
        {
            deadline.Begin();
            try
            {
                var result = engine.Call(dispatch, [function, text]);
                engine.Advanced.ProcessTasks();
                deadline.Check();
                if (condition && result.IsBoolean()) return JsonSerializer.SerializeToElement(result.AsBoolean());
                if (!condition && result.IsString() && result.AsString().Length <= PluginWire.MaxTextChars)
                    return JsonSerializer.SerializeToElement(result.AsString());
            }
            catch (Exception ex) when (ex is JavaScriptException or RecursionDepthOverflowException)
            {
                engine.Advanced.ProcessTasks();
                deadline.Check();
            }
            finally { deadline.End(); }
            return JsonSerializer.SerializeToElement<object?>(null);
        }
    }

    private sealed class WallClock : Constraint, IDisposable
    {
        private readonly object gate = new();
        private readonly Timer? timer;
        private readonly Action? abort;
        private long start;
        private bool enabled;

        internal WallClock(Action? abort)
        {
            this.abort = abort;
            if (abort is not null) timer = new Timer(_ => AbortIfExpired());
        }

        internal void Begin()
        {
            lock (gate)
            {
                start = Stopwatch.GetTimestamp();
                enabled = true;
                timer?.Change(CallBudget, Timeout.InfiniteTimeSpan);
            }
        }

        internal void End()
        {
            lock (gate)
            {
                enabled = false;
                timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        private void AbortIfExpired()
        {
            lock (gate)
            {
                if (!enabled) return;
                var remaining = CallBudget - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero) abort!();
                else timer!.Change(remaining + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
            }
        }

        public override void Reset() { }

        public override void Check()
        {
            if (enabled && Stopwatch.GetElapsedTime(start) >= CallBudget) throw new TimeoutException();
        }

        public void Dispose() => timer?.Dispose();
    }
}
