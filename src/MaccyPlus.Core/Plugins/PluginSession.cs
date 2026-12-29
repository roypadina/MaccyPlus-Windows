using System.ComponentModel;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

/// <summary>Conditions that can evaluate a run of clips in one round trip per batch.</summary>
public interface IBatchedPluginCondition : IConditionProvider
{
    Task<IReadOnlyList<bool>> EvaluateBatch(IReadOnlyList<PluginInput> inputs, CancellationToken stop = default);
}

internal sealed class PluginSession(string id, string source, PluginLaunch launch, TimeProvider time,
    Action<string> reportProblem) : IDisposable
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim turn = new(1);
    private readonly object gate = new();
    private readonly object startup = new();
    private readonly HashSet<string> loaded = new(StringComparer.OrdinalIgnoreCase);
    private IPluginProcess? process;
    private ITimer? idle;
    private long lastCall;
    private bool disposed;

    internal async Task<JsonElement[]> Call(string entry, string script, string function, bool condition,
        string[] texts, CancellationToken stop)
    {
        if (function.Length is 0 or > 512 || texts.Any(text => text.Length > PluginWire.MaxTextChars))
            throw new ActionException("The plugin call exceeds its size limit.");
        await turn.WaitAsync(stop);
        try
        {
            byte[] payload;
            bool loading;
            IPluginProcess? existing;
            lock (gate)
            {
                if (disposed) throw new ActionException("The plugin is no longer loaded.");
                if (process is not null && time.GetElapsedTime(lastCall) >= IdleLimit) Close();
                idle?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                loading = !loaded.Contains(entry);
                payload = PluginWire.Encode(new PluginRequest(entry, loading ? script : null, function, condition, texts),
                    PluginWire.MaxRequest);
                existing = process;
            }

            // Anonymous Windows pipes are synchronous. Keep their I/O and startup off the UI thread.
            var abandoned = false;
            var exchange = Task.Run(() =>
            {
                var active = existing;
                if (active is null)
                {
                    lock (startup)
                    {
                        lock (gate)
                            if (disposed || abandoned) throw new OperationCanceledException();
                        active = launch(id, source);
                        lock (gate)
                        {
                            if (disposed || abandoned)
                            {
                                active.Dispose();
                                throw new OperationCanceledException();
                            }
                            process = active;
                        }
                    }
                }
                PluginWire.Write(active.Input, payload);
                return PluginWire.Read<PluginReply>(active.Output, PluginWire.MaxResponse);
            }, CancellationToken.None);
            // The host itself stops a script after CallBudget. This is for a host that hangs, so a busy PC gets room; the first start is slow.
            var budget = PluginHost.CallBudget * texts.Length + TimeSpan.FromSeconds(loading ? 10 : 2);
            PluginReply? reply;
            try { reply = await exchange.WaitAsync(budget, stop); }
            catch
            {
                lock (gate)
                {
                    abandoned = true;
                    Close();
                }
                _ = exchange.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
            if (reply is null || reply.Error is "timeout" or "memory")
            {
                lock (gate) Close();
                throw new ActionException(reply?.Error == "memory"
                    ? "The plugin exceeded its memory limit." : "The plugin host stopped or timed out.");
            }
            if (reply.Error == "load" && loading)
            {
                reportProblem("A JavaScript entry could not be loaded.");
                throw new ActionException("A JavaScript entry could not be loaded.");
            }
            if (reply is not { Error: null, Results: { } results } || results.Length != texts.Length
                || results.Any(result => result.ValueKind != JsonValueKind.Null && (condition
                    ? result.ValueKind is not (JsonValueKind.False or JsonValueKind.True)
                    : result.ValueKind != JsonValueKind.String)))
            {
                lock (gate) Close();
                throw new ActionException("The plugin host returned an invalid response.");
            }
            lock (gate)
            {
                if (disposed) throw new ActionException("The plugin is no longer loaded.");
                loaded.Add(entry);
            }
            return results;
        }
        catch (TimeoutException)
        {
            throw new ActionException("The plugin host timed out.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or SecurityException
            or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            throw new ActionException("The isolated plugin host could not run.");
        }
        finally
        {
            lock (gate)
            {
                if (!disposed && process is not null)
                {
                    lastCall = time.GetTimestamp();
                    idle ??= time.CreateTimer(_ => StopIfIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    idle.Change(IdleLimit, Timeout.InfiniteTimeSpan);
                }
            }
            turn.Release();
        }
    }

    private void StopIfIdle()
    {
        if (!turn.Wait(0)) return;
        try
        {
            lock (gate)
                if (time.GetElapsedTime(lastCall) >= IdleLimit) Close();
        }
        finally { turn.Release(); }
    }

    private void Close()
    {
        idle?.Dispose();
        idle = null;
        var old = process;
        process = null;
        loaded.Clear();
        old?.Dispose();
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Close();
        }
    }

    internal sealed class Condition(ProviderDescriptor descriptor, PluginSession session, string entry, string script, string function)
        : IBatchedPluginCondition
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;

        public async ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            (await session.Call(entry, script, function, true, [input.Text], stop))[0].ValueKind == JsonValueKind.True;

        public async Task<IReadOnlyList<bool>> EvaluateBatch(IReadOnlyList<PluginInput> inputs, CancellationToken stop = default)
        {
            var matches = new bool[inputs.Count];
            var offset = 0;
            while (offset < inputs.Count)
            {
                var texts = new List<string>(PluginWire.MaxBatch);
                var chars = 0;
                // Six bytes per UTF-16 unit covers JSON escapes, with room for the script and framing.
                const int charBudget = (PluginWire.MaxRequest - 6 * PluginManifest.MaxScriptBytes - 4096) / 6;
                if (inputs[offset].Text.Length > PluginWire.MaxTextChars)
                {
                    offset++;
                    continue;
                }
                for (var i = offset; i < inputs.Count && texts.Count < PluginWire.MaxBatch; i++)
                {
                    var text = inputs[i].Text;
                    if (text.Length > PluginWire.MaxTextChars
                        || (texts.Count > 0 && chars + text.Length > charBudget)) break;
                    texts.Add(text);
                    chars += text.Length;
                }
                var batch = await session.Call(entry, script, function, true, texts.ToArray(), stop);
                foreach (var result in batch) matches[offset++] = result.ValueKind == JsonValueKind.True;
            }
            return matches;
        }
    }

    internal sealed class Action(ProviderDescriptor descriptor, PluginSession session, string entry, string script, string function)
        : IActionProvider
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;

        public async Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default)
        {
            var result = (await session.Call(entry, script, function, false, [input.Text], stop))[0];
            return result.ValueKind == JsonValueKind.String ? new ActionOutcome.Replace(result.GetString()!)
                : throw new ActionException("The plugin did not return text.");
        }
    }
}
