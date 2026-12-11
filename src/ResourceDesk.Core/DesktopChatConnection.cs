using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ResourceDesk.Core;

/// <summary>Experimental desktop follower, never an app-server or a thread owner.</summary>
public sealed class DesktopChatConnection : IDisposable
{
    readonly NamedPipeClientStream _pipe;
    readonly bool _verifyDesktop;
    readonly SemaphoreSlim _writer = new(1);
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new();
    string _clientId = "initializing-client";
    bool _disposed;
    public bool Connected { get; private set; }
    public event Action<JsonObject>? Broadcast;
    public event Action? Disconnected;
    public DesktopChatConnection() : this("codex-ipc", true) { }
    internal DesktopChatConnection(string pipeName, bool verifyDesktop)
    { _pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous); _verifyDesktop = verifyDesktop; }

    public async Task ConnectAsync()
    {
        await _pipe.ConnectAsync(1500, _stop.Token);
        if (_verifyDesktop) VerifyDesktop();
        _ = ReadLoop();
        var response = await RequestAsync("initialize", new { clientType = "resource-desk" }, 0);
        _clientId = response["result"]?["clientId"]?.GetValue<string>() ?? throw new IOException("Desktop handshake failed.");
        Connected = true;
    }
    public async Task<JsonObject> RequestAsync(string method, object parameters, int version, string? owner = null)
    {
        var id = Guid.NewGuid().ToString();
        var completion = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await WriteAsync(new { type = "request", requestId = id, sourceClientId = _clientId, version, method, @params = parameters, targetClientId = owner, timeoutMs = 8000 });
            var response = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), _stop.Token);
            if (response["resultType"]?.GetValue<string>() != "success") throw new IOException("Desktop request failed: " + SafeCode(response["error"]?.GetValue<string>()));
            return response;
        }
        finally { _pending.TryRemove(id, out _); }
    }
    static string SafeCode(string? code) => code is "no-client-found" or "request-version-mismatch" or "client-disconnected" or "request-timeout" ? code : "Open Codex to check this chat.";
    public async Task<string> FindOwnerAsync(string threadId)
    {
        ValidateId(threadId);
        var r = await RequestAsync("thread-owner-discovery", new { hostId = "local", conversationId = threadId }, 1);
        return r["handledByClientId"]?.GetValue<string>() ?? throw new IOException("Chat has no desktop owner.");
    }
    public Task FollowAsync(string threadId, string owner, bool following) => WriteAsync(new { type = "broadcast", method = "thread-stream-following-changed", sourceClientId = _clientId, version = 1, targetClientIds = new[] { owner }, @params = new { hostId = "local", conversationId = threadId, following } });
    public async Task<ChatModelSettings> ReadModelSettingsAsync(string threadId, string owner)
    {
        ValidateId(threadId);
        var response = await RequestAsync("thread-follower-read-model-settings", new { conversationId = threadId }, 1, owner);
        var settings = response["result"]?["settings"];
        string model = settings?["model"]?.ToString() ?? "";
        if (!ChatModels.ValidModel(model)) throw new IOException("Chat model settings are unavailable.");
        return new(model, settings?["reasoningEffort"]?.GetValue<string>(), settings?["modelProvider"]?.GetValue<string>());
    }
    // Explicit Apply click only. Conditional update preserves concurrent edits and never changes active-turn permissions.
    public async Task<ChatModelSettings> UpdateModelSettingsAsync(string threadId, string owner, ChatModelSettings expected, string model, string effort)
    {
        ValidateId(threadId); ChatModels.Validate(model, effort);
        if (expected.Provider is not (null or "openai")) throw new IOException("Change this provider's model in Codex.");
        var response = await RequestAsync("thread-follower-update-thread-settings", new
        {
            conversationId = threadId, threadSettings = new { model, effort },
            condition = new { ifModelEquals = expected.Model, ifEffortEquals = expected.Effort }
        }, 2, owner);
        if (response["result"]?["applied"]?.GetValue<bool>() != true) throw new IOException("Chat settings changed. Reload before applying.");
        var actual = await ReadModelSettingsAsync(threadId, owner);
        if (actual.Model != model || actual.Effort != effort) throw new IOException("Model change could not be confirmed. Reload or check Codex.");
        return actual;
    }
    // Explicit user click only. Never retry after timeout: the desktop may already have accepted the message.
    public async Task<JsonObject> SendAsync(string threadId, string owner, string text, string messageId)
    {
        ValidateId(threadId); ValidateId(messageId);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32000) throw new ArgumentException("Enter a message of 1–32,000 characters.");
        var response = await RequestAsync("thread-follower-start-turn", new { conversationId = threadId, turnStart = new { request = new { threadId, input = new[] { new { type = "text", text, text_elements = Array.Empty<object>() } }, clientUserMessageId = messageId }, context = new { inheritThreadSettings = true } } }, 2, owner);
        if (response["result"]?["result"]?["turn"]?["id"]?.ToString() is not { Length: > 0 }) throw new IOException("Message acceptance could not be confirmed.");
        return response;
    }
    public static Uri ThreadUri(string id) { ValidateId(id); return new Uri("codex://threads/" + id); }
    public async Task<JsonObject> SteerAsync(string threadId, string owner, string text, string messageId)
    {
        ValidateId(threadId); ValidateId(messageId);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32000) throw new ArgumentException("Enter a message of 1–32,000 characters.");
        // The desktop owner binds this request to its current active turn; no permission/model overrides.
        var response = await RequestAsync("thread-follower-steer-turn", new
        {
            conversationId = threadId, clientUserMessageId = messageId,
            input = new[] { new { type = "text", text, text_elements = Array.Empty<object>() } },
            restoreMessage = new { id = messageId, text, context = new { } }
        }, 1, owner);
        if (response["result"]?["result"]?["turnId"]?.ToString() is not { Length: > 0 }) throw new IOException("Steering acceptance could not be confirmed.");
        return response;
    }
    static void ValidateId(string id) { if (!Guid.TryParseExact(id, "D", out _)) throw new ArgumentException("Invalid local chat identifier."); }

    void VerifyDesktop()
    {
        try
        {
            if (!GetNamedPipeServerProcessId(_pipe.SafePipeHandle, out uint id)) throw new IOException("Cannot verify the desktop connection.");
            using var server = Process.GetProcessById((int)id);
            string path = server.MainModule?.FileName ?? "";
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string name = Path.GetFileName(path);
            bool trusted = path.StartsWith(Path.Combine(programFiles, "WindowsApps", "OpenAI.Codex_"), StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Path.Combine(local, "Programs", "OpenAI", "Codex") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Path.Combine(local, "OpenAI", "Codex") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!trusted || server.SessionId != Process.GetCurrentProcess().SessionId || !(name.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase))) throw new IOException("The pipe does not belong to a supported Codex desktop installation.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { throw new IOException("Cannot verify the Codex desktop process."); }
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    async Task WriteAsync(object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await _writer.WaitAsync(_stop.Token);
        try
        {
            byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            await _pipe.WriteAsync(header, _stop.Token); await _pipe.WriteAsync(bytes, _stop.Token); await _pipe.FlushAsync(_stop.Token);
        }
        finally { _writer.Release(); }
    }
    async Task ReadLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                byte[] header = new byte[4]; await _pipe.ReadExactlyAsync(header, _stop.Token);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length <= 0 || length > 32 * 1024 * 1024) throw new IOException("Desktop response exceeds the companion memory limit.");
                var body = new byte[length]; await _pipe.ReadExactlyAsync(body, _stop.Token);
                var message = JsonNode.Parse(body)?.AsObject() ?? throw new IOException("Invalid desktop response.");
                var type = message["type"]?.GetValue<string>();
                if (type == "response" && _pending.TryGetValue(message["requestId"]?.GetValue<string>() ?? "", out var request)) request.TrySetResult(message);
                else if (type == "broadcast") Broadcast?.Invoke(message);
                else if (type == "client-discovery-request") await WriteAsync(new { type = "client-discovery-response", requestId = message["requestId"]?.GetValue<string>(), response = new { canHandle = false } });
                else if (type == "request") await WriteAsync(new { type = "response", requestId = message["requestId"]?.GetValue<string>(), resultType = "error", error = "no-handler-for-request" });
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or InvalidOperationException)
        { /* No payloads, prompts or desktop errors are written to disk. */ }
        finally
        {
            Connected = false;
            foreach (var pending in _pending.Values) pending.TrySetException(new IOException("Codex desktop connection closed."));
            if (!_disposed) Disconnected?.Invoke();
        }
    }
    public void Dispose() { if (_disposed) return; _disposed = true; Connected = false; _stop.Cancel(); _pipe.Dispose(); }
}
