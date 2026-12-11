using System.Net;
using System.Text.Json;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class CentralMonitorTests
{
    public static int Run()
    {
        int count = 0;
        var now = new DateTime(2026, 10, 26, 10, 0, 0, DateTimeKind.Utc);
        long birth = now.AddDays(-1).ToFileTimeUtc() + 1234567;
        string Payload(double age = 0, int version = 1, bool duplicate = false) => JsonSerializer.Serialize(new
        {
            Service = "gpuqueue-resource-snapshot", SchemaVersion = version,
            CapturedUnixSeconds = (now - DateTime.UnixEpoch).TotalSeconds - age,
            Memory = new SystemMemory(10000, 4000, 8000, 12000, 100, 100),
            ScanMilliseconds = 12.5, Warnings = Array.Empty<string>(),
            Processes = Enumerable.Repeat(new { Id = 7, ParentId = 1, CreationFileTime = birth,
                Name = "Codex.exe", CommandLine = "Codex.exe", ExecutablePath = @"C:\OpenAI\Codex\Codex.exe",
                WorkingSetBytes = 300L, PrivateBytes = 900L, PrivateWorkingSetBytes = 100L, CpuTicks = 200L, SessionId = 1 }, duplicate ? 2 : 1)
        });
        void Check(bool condition) { if (!condition) throw new Exception("Central snapshot fixture failed"); count++; }
        void Refuses(Action action)
        { try { action(); } catch (CentralMonitorUnavailableException) { count++; return; } throw new Exception("Unsafe snapshot accepted"); }
        var snapshot = WindowsSampler.Parse(Payload(), now);
        Check(snapshot.Processes.Single().StartedUtc.ToFileTimeUtc() == birth);
        Check(snapshot.Processes[0].PrivateWorkingSetBytes == 100 && snapshot.Processes[0].PrivateBytes == 900);
        Refuses(() => WindowsSampler.Parse(Payload(age: 46), now));
        Refuses(() => WindowsSampler.Parse(Payload(age: -5), now));
        Refuses(() => WindowsSampler.Parse(Payload(version: 2), now));
        Refuses(() => WindowsSampler.Parse(Payload(duplicate: true), now));
        var transport = new FakeHandler(Payload());
        using var http = new HttpClient(transport);
        var sampler = new WindowsSampler(http, () => "fixture-token", () => now);
        Check(sampler.Capture().CapturedUtc == snapshot.CapturedUtc);
        Check(transport.Calls == 1 && transport.Token == "fixture-token" && transport.Url == "http://127.0.0.1:11437/v1/resource-snapshot");
        transport.Status = HttpStatusCode.ServiceUnavailable;
        Refuses(() => sampler.Capture());
        Check(transport.Calls == 2); // No retry or alternate endpoint.
        transport.Status = HttpStatusCode.Forbidden;
        Refuses(() => sampler.Capture());
        transport.Status = HttpStatusCode.Redirect;
        Refuses(() => sampler.Capture());
        Refuses(() => new WindowsSampler(http, () => throw new FileNotFoundException(), () => now).Capture());
        Check(transport.Calls == 4); // Missing token does not send an unauthenticated request.
        var root = snapshot.Processes[0];
        var child = root with { Id = 8, ParentId = 7, StartedUtc = root.StartedUtc.AddSeconds(1), Name = "node.exe", ExecutablePath = @"C:\node.exe" };
        var tree = snapshot with { Processes = [root, child] };
        Check(ProcessController.ValidateAncestry(tree, child, _ => true));
        Check(!ProcessController.ValidateAncestry(tree, child, p => p.Id != root.Id));
        Check(!ProcessController.ValidateAncestry(tree with { Processes = [child] }, child, _ => true));
        return count;
    }

    private sealed class FakeHandler(string payload) : HttpMessageHandler
    {
        public int Calls; public string? Token, Url;
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Token = request.Headers.GetValues("X-GPU-Token").Single(); Url = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(payload) });
        }
    }
}
