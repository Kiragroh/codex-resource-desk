using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class ChatTransportTests
{
    public static async Task<int> Run()
    {
        string pipeName = "ResourceDesk.fixture." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var connection = new DesktopChatConnection(pipeName, false);
        int sent = 0, steered = 0, modelUpdates = 0;
        string savedModel = "gpt-6-astra", savedEffort = "high";
        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            while (true)
            {
                byte[] h = new byte[4];
                try { await server.ReadExactlyAsync(h); } catch (EndOfStreamException) { break; }
                byte[] b = new byte[BinaryPrimitives.ReadInt32LittleEndian(h)]; await server.ReadExactlyAsync(b);
                var request = JsonNode.Parse(b)!;
                string method = request["method"]!.ToString();
                object result;
                if (method == "initialize") result = new { clientId = "fixture-client" };
                else if (method == "thread-owner-discovery") result = new { supportsUntrustedAppInput = true };
                else if (method == "thread-follower-read-model-settings") result = new { settings = new { model = savedModel, reasoningEffort = savedEffort, modelProvider = "openai" } };
                else if (method == "thread-follower-update-thread-settings")
                {
                    modelUpdates++;
                    var p = request["params"]!.AsObject(); var settings = p["threadSettings"]!.AsObject();
                    if (p.Count != 3 || settings.Count != 2 || settings["model"]!.ToString() != "gpt-6.1-sol" || settings["effort"]!.ToString() != "low" || request["version"]!.GetValue<int>() != 2 || request["targetClientId"]!.ToString() != "fixture-owner") throw new Exception("Model update altered unrelated settings");
                    bool applied = p["condition"]!["ifModelEquals"]!.ToString() == savedModel && p["condition"]!["ifEffortEquals"]!.ToString() == savedEffort;
                    if (applied) { savedModel = settings["model"]!.ToString(); savedEffort = settings["effort"]!.ToString(); }
                    result = new { applied };
                }
                else if (method == "thread-follower-start-turn")
                {
                    Interlocked.Increment(ref sent);
                    var parameters = request["params"]!["turnStart"]!;
                    var turn = parameters["request"]!;
                    if (turn["input"]![0]!["text"]!.ToString() != "A fixture message\nwith Unicode: ä 🔵" || turn["approvalPolicy"] != null || turn["sandboxPolicy"] != null || parameters["context"]!["inheritThreadSettings"]!.GetValue<bool>() != true) throw new Exception("Wrong send payload / changed permissions");
                    result = new { result = new { turn = new { id = "accepted-fixture-turn" } } };
                }
                else if (method == "thread-follower-steer-turn")
                {
                    Interlocked.Increment(ref steered);
                    var p = request["params"]!;
                    string text = p["input"]![0]!["text"]!.ToString();
                    if (request["version"]!.GetValue<int>() != 1 || request["targetClientId"]!.ToString() != "fixture-owner" || p["restoreMessage"]!["text"]!.ToString() != text || p["restoreMessage"]!["id"]!.ToString() != p["clientUserMessageId"]!.ToString() || p["restoreMessage"]!["context"]!.AsObject().Count != 0 || p["serviceTier"] != null || p["model"] != null || p["approvalPolicy"] != null) throw new Exception("Wrong steering payload / changed settings");
                    result = text == "Unconfirmed fixture" ? new { result = new { turnId = (string?)null } } : new { result = new { turnId = (string?)"active-fixture-turn" } };
                }
                else throw new Exception("Unexpected request");
                byte[] response = JsonSerializer.SerializeToUtf8Bytes(new { type = "response", requestId = request["requestId"]!.ToString(), resultType = "success", method, handledByClientId = "fixture-owner", result });
                BinaryPrimitives.WriteInt32LittleEndian(h, response.Length);
                // Real pipes can split header and payload at arbitrary boundaries.
                await server.WriteAsync(h.AsMemory(0, 1)); await server.WriteAsync(h.AsMemory(1));
                await server.WriteAsync(response.AsMemory(0, 9)); await server.WriteAsync(response.AsMemory(9));
            }
        });
        await connection.ConnectAsync();
        string id = "11111111-1111-1111-1111-111111111111";
        var owner = await connection.FindOwnerAsync(id);
        if (owner != "fixture-owner") throw new Exception("Wrong owner");
        await connection.SendAsync(id, owner, "A fixture message\nwith Unicode: ä 🔵", Guid.NewGuid().ToString());
        await connection.SteerAsync(id, owner, "Steer fixture only: ä 🔵", Guid.NewGuid().ToString());
        try { await connection.SteerAsync(id, owner, "Unconfirmed fixture", Guid.NewGuid().ToString()); throw new Exception("Missing acceptance was treated as delivered"); } catch (IOException) { }
        var original = await connection.ReadModelSettingsAsync(id, owner);
        var updated = await connection.UpdateModelSettingsAsync(id, owner, original, "gpt-6.1-sol", "low");
        if (updated.Model != "gpt-6.1-sol" || updated.Effort != "low") throw new Exception("Update readback failed");
        try { await connection.UpdateModelSettingsAsync(id, owner, original, "gpt-6.1-sol", "low"); throw new Exception("Stale model edit overwrote newer settings"); } catch (IOException) { }
        try { await connection.UpdateModelSettingsAsync(id, owner, original with { Provider = "custom" }, "gpt-6.1-sol", "low"); throw new Exception("Custom provider was overwritten"); } catch (IOException) { }
        if (modelUpdates != 2) throw new Exception("Model settings retried or sent before validation");
        connection.Dispose(); await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        if (sent != 1 || steered != 2) throw new Exception("Each explicit send/steer must be exactly once");
        return 10;
    }
}
