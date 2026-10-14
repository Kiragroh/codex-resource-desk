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
        int sent = 0;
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
                else if (method == "thread-follower-start-turn")
                {
                    Interlocked.Increment(ref sent);
                    var parameters = request["params"]!["turnStart"]!;
                    var turn = parameters["request"]!;
                    if (turn["input"]![0]!["text"]!.ToString() != "A fixture message\nwith Unicode: ä 🔵" || turn["approvalPolicy"] != null || turn["sandboxPolicy"] != null || parameters["context"]!["inheritThreadSettings"]!.GetValue<bool>() != true) throw new Exception("Wrong send payload / changed permissions");
                    result = new { result = new { turn = new { id = "accepted-fixture-turn" } } };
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
        connection.Dispose(); await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        if (sent != 1) throw new Exception("Send must be exactly once");
        return 3;
    }
}
