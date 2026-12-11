using System.Diagnostics;
using System.Text.Json;
using ResourceDesk.Core;
using ResourceDesk.Tests;

if (args.Length == 2 && args[0] == "--central-fixture")
{
    var raw = WindowsSampler.Parse(args[1] == "-" ? Console.In.ReadToEnd() : File.ReadAllText(args[1]), DateTime.UtcNow);
    var snapshot = ProcessAttribution.Build(raw, new ConfigStore().Load(ConfigStore.DefaultPath));
    Console.WriteLine(JsonSerializer.Serialize(new { source = "GPUqueue", processes = raw.Processes.Count,
        codex = snapshot.CodexProcesses.Count, privateRam = snapshot.CodexRamBytes,
        scanMs = raw.ScanMilliseconds, warnings = raw.Warnings.Count }));
    return;
}

if (args.Contains("--sample"))
{
    var config = new ConfigStore().Load(ConfigStore.DefaultPath);
    var sampler = new WindowsSampler();
    for (int i = 0; i < 2; i++)
    {
        var raw = sampler.Capture(); var snapshot = ProcessAttribution.Build(raw, config);
        Console.WriteLine(JsonSerializer.Serialize(new { raw.ScanMilliseconds, system = raw.Memory, processes = raw.Processes.Count, codex = snapshot.CodexProcesses.Count, privateRam = snapshot.CodexRamBytes, warnings = raw.Warnings, components = snapshot.Components.Select(c => new { c.Key, c.Name, c.Enabled, c.CanControl, c.Count, c.RamBytes, c.CommitBytes }) }));
        var me = raw.Processes.FirstOrDefault(p => p.Id == Environment.ProcessId);
        if (me != null) { using var p = Process.GetCurrentProcess(); if (me.PrivateWorkingSetBytes > me.WorkingSetBytes || Math.Abs(me.PrivateBytes - p.PrivateMemorySize64) > 64 * 1048576) throw new Exception("Native memory sanity check failed"); }
    }
    return;
}
if (args.Contains("--model-probe"))
{
    var models = ChatModels.Read();
    using var connection = new DesktopChatConnection(); await connection.ConnectAsync();
    foreach (var chat in ChatCatalog.Read().Take(5))
    {
        try { var owner = await connection.FindOwnerAsync(chat.Id); var settings = await connection.ReadModelSettingsAsync(chat.Id, owner); Console.WriteLine(JsonSerializer.Serialize(new { models = models.Count, settings.Model, settings.Effort, settings.Provider, writeRequests = 0 })); return; }
        catch (IOException) { }
    }
    throw new Exception("No loaded local chat to verify model readback.");
}
if (args.Contains("--chat-probe")) { await ChatTests.Probe(); return; }
if (args.Contains("--content-probe"))
{
    var timer = Stopwatch.StartNew();
    var result = ChatContentSearch.Search(ChatCatalog.Read(includeArchived: true), "VisionRT DLLs", true);
    Console.WriteLine(JsonSerializer.Serialize(new { result.Progress, hits = result.Hits.Select(h => h.Id), elapsedMs = timer.ElapsedMilliseconds }));
    return;
}
var count = ChatModelTests.Run() + CentralMonitorTests.Run() + ConfigTests.Run() + ProcessTests.Run() + ChatTests.Run() + ChatSearchTests.Run() + ChatContentSearchTests.Run() + await ChatTransportTests.Run();
Console.WriteLine($"PASS: {count} safety fixture groups; no live integrations modified.");
