using System.Buffers;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

/// <summary>The injected HTTP client must disable redirects. Use CreateHttpClient for the app.</summary>
public sealed class NtfyProvider(HttpClient http, ISecrets secrets, INotices notices, PathPolicy? paths = null,
    Func<string, Stream>? openFile = null) : IActionProvider
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(30);
    private readonly PathPolicy paths = paths ?? new();
    public static ProviderDescriptor Info => BuiltinProviders.Ntfy;
    public ProviderDescriptor Descriptor => Info;

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
        Run(input, parameters, stop, stop, send => send());

    internal async Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop,
        CancellationToken preparing, Func<Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>> start)
    {
        if (input.Automatic && (input.Files.Count > 0 || input.FromNtfyClient)) return new ActionOutcome.Nothing();
        try
        {
            preparing.ThrowIfCancellationRequested();
            string Param(string key) => RuleJson.Text(parameters, key)?.Trim() ?? "";
            var topic = Param("topic");
            if (topic.Length == 0) throw new ActionException("Enter a topic in Settings");
            var serverSetting = RoutingText(parameters, "server");
            var server = Secrets.ServerUri(serverSetting) ?? throw new ActionException("Enter a valid server address in Settings");
            var username = RoutingText(parameters, "username");
            var secret = secrets.Resolve(RuleJson.Text(parameters, "password"), serverSetting, username);
            if (secret is SecretResolution.Unavailable) throw new ActionException("Enter the password again in Settings");
            var password = secret is SecretResolution.Known known ? known.Secret : "";
            if (password.Any(char.IsControl) && username.Length == 0) throw new ActionException("Enter a valid access token in Settings");
            var auth = username.Length > 0
                ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password)))
                : password.Length > 0 ? new AuthenticationHeaderValue("Bearer", password) : null;

            var escapedPath = BuiltinProviders.Encode(Uri.UnescapeDataString(server.AbsolutePath).TrimEnd('/') + "/" + topic,
                "/:@!$&'()*+,;=");
            var target = server.GetLeftPart(UriPartial.Authority) + escapedPath;
            var title = Param("title");
            var tags = Param("tags");
            var query = new List<string>(3);
            if (title.Length > 0) query.Add("title=" + QueryValue(title));
            if (tags.Length > 0) query.Add("tags=" + QueryValue(tags));

            if (input.Files.Count > 0)
            {
                var uploads = input.Files.Select(file => paths.Resolve(file, false) ??
                    throw new ActionException("A copied file path could not be opened")).ToArray();
                foreach (var path in uploads)
                {
                    var filename = path[(path.LastIndexOf('\\') + 1)..];
                    preparing.ThrowIfCancellationRequested();
                    await using var data = openFile?.Invoke(path) ?? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await Send(data, filename);
                }
            }
            else if (input.Png() is { Length: > 0 } png)
            {
                using var data = new MemoryStream(png, writable: false);
                await Send(data, "clipboard.png");
            }
            else
            {
                if (input.Text.Length == 0) throw new ActionException("There is nothing to send");
                using var data = new MemoryStream(Encoding.UTF8.GetBytes(input.Text), writable: false);
                await Send(data, null);
            }

            async Task Send(Stream data, string? filename)
            {
                var fields = filename is null ? query : [.. query, "filename=" + QueryValue(filename)];
                var url = fields.Count == 0 ? target : target + "?" + string.Join('&', fields);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(Idle);
                using var request = new HttpRequestMessage(filename is null ? HttpMethod.Post : HttpMethod.Put, url)
                {
                    Content = new ProgressContent(data, deadline),
                };
                request.Headers.Authorization = auth;
                using var response = await start(() => http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token));
                if (!response.IsSuccessStatusCode)
                    throw new ActionException($"The server answered HTTP {(int)response.StatusCode}");
            }
        }
        catch (OperationCanceledException e) when (!stop.IsCancellationRequested &&
            (preparing.IsCancellationRequested || preparing.CanBeCanceled && e.CancellationToken == preparing)) { throw; }
        catch (Exception e)
        {
            var reason = e switch
            {
                ActionException known => known.Message,
                OperationCanceledException when stop.IsCancellationRequested => "The send was canceled",
                OperationCanceledException => "The send stopped making progress",
                HttpRequestException => "Could not reach the server",
                IOException or UnauthorizedAccessException => "A copied file could not be read",
                _ => "Could not send the copied value",
            };
            notices.Show("Not sent to ntfy: " + reason);
            throw new ActionException(reason);
        }

        notices.Show("Sent to ntfy");
        return new ActionOutcome.SideEffect();
    }

    internal static string RoutingText(JsonObject parameters, string key) =>
        !parameters.ContainsKey(key) ? "" : RuleJson.Text(parameters, key)?.Trim()
            ?? throw new ActionException($"The ntfy {key} must be text.");

    private static string QueryValue(string value) => BuiltinProviders.Encode(value, ":@/?!$'()*,;");

    private sealed class ProgressContent(Stream source, CancellationTokenSource deadline) : HttpContent
    {
        private readonly long start = source.CanSeek ? source.Position : 0;

        protected override bool TryComputeLength(out long length)
        {
            length = source.CanSeek ? source.Length - start : 0;
            return source.CanSeek;
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, deadline.Token);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context,
            CancellationToken cancellationToken)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            if (source.CanSeek) source.Position = start;
            var buffer = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, 65536), stop.Token)) != 0)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, read), stop.Token);
                    deadline.CancelAfter(Idle);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
    }
}
