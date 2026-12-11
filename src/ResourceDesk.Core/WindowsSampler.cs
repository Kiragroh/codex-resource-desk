using System.Net.Http;
using System.Text.Json;

namespace ResourceDesk.Core;

public sealed class CentralMonitorUnavailableException : Exception
{
    public CentralMonitorUnavailableException() : base("GPUqueue central monitor is paused, unavailable or stale. No local fallback queries are made.") { }
}

/// <summary>Reads GPUqueue's cached snapshot. Never inventories the machine or calls WMI.</summary>
public sealed class WindowsSampler
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(2)
    }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
    private readonly HttpClient http;
    private readonly Func<string> readToken;
    private readonly Func<DateTime> utcNow;

    public WindowsSampler() : this(Http, () => File.ReadAllText(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "STR", "GPUCoordinator", "control.token")).Trim(), () => DateTime.UtcNow) { }

    // Injectable transport for offline protocol fixtures, not a user-configurable remote endpoint.
    public WindowsSampler(HttpClient http, Func<string> readToken, Func<DateTime> utcNow)
    { this.http = http; this.readToken = readToken; this.utcNow = utcNow; }

    public ProcessSnapshot Capture()
    {
        try
        {
            string token = readToken();
            if (string.IsNullOrWhiteSpace(token)) throw new CentralMonitorUnavailableException();
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:11437/v1/resource-snapshot");
            request.Headers.Add("X-GPU-Token", token);
            using var response = http.SendAsync(request).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode) throw new CentralMonitorUnavailableException();
            var payload = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return Parse(payload, utcNow());
        }
        catch (CentralMonitorUnavailableException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or
            TaskCanceledException or JsonException or ArgumentException or InvalidOperationException or OverflowException)
        { throw new CentralMonitorUnavailableException(); }
    }

    public static ProcessSnapshot Parse(string payload, DateTime now)
    {
        var wire = JsonSerializer.Deserialize<WireSnapshot>(payload) ?? throw new CentralMonitorUnavailableException();
        if (wire.Service != "gpuqueue-resource-snapshot" || wire.SchemaVersion != 1 ||
            !double.IsFinite(wire.CapturedUnixSeconds) || !double.IsFinite(wire.ScanMilliseconds) || wire.ScanMilliseconds < 0 ||
            wire.Memory is not { TotalBytes: > 0, AvailableBytes: >= 0 } || wire.Memory.AvailableBytes > wire.Memory.TotalBytes ||
            wire.Processes is null || wire.Processes.Length > 100000)
            throw new CentralMonitorUnavailableException();
        var captured = DateTime.UnixEpoch.AddSeconds(wire.CapturedUnixSeconds);
        double age = (now - captured).TotalSeconds;
        if (age < -1 || age > 45) throw new CentralMonitorUnavailableException();
        var seen = new HashSet<int>();
        var processes = wire.Processes.Select(p =>
        {
            if (p.Id <= 0 || !seen.Add(p.Id) || p.ParentId < 0 || p.SessionId < 0 || p.CreationFileTime <= 0 ||
                p.WorkingSetBytes < 0 || p.PrivateBytes < 0 || p.PrivateWorkingSetBytes < 0 || p.CpuTicks < 0 ||
                p.Name is null || p.CommandLine is null || p.ExecutablePath is null)
                throw new CentralMonitorUnavailableException();
            return new ProcessInfo(p.Id, p.ParentId, DateTime.FromFileTimeUtc(p.CreationFileTime), p.Name,
                p.CommandLine, p.ExecutablePath, p.WorkingSetBytes, p.PrivateBytes, p.PrivateWorkingSetBytes, p.CpuTicks, p.SessionId);
        }).ToArray();
        return new ProcessSnapshot(captured, wire.Memory, processes, wire.ScanMilliseconds, wire.Warnings ?? []);
    }

    private sealed record WireSnapshot(string Service, int SchemaVersion, double CapturedUnixSeconds,
        SystemMemory? Memory, WireProcess[]? Processes, double ScanMilliseconds, string[]? Warnings);
    private sealed record WireProcess(int Id, int ParentId, long CreationFileTime, string Name, string CommandLine,
        string ExecutablePath, long WorkingSetBytes, long PrivateBytes, long PrivateWorkingSetBytes, long CpuTicks, int SessionId);
}
