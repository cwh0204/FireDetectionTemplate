using System.Net;
using FireDetectionTemplate.Services.Communication.Modules;
using FireDetectionTemplate.Services.Communication.Reception;

namespace FireDetectionTemplate.Tests.TestSupport;

public static class ModuleSamples
{
    public static readonly ModuleAdapter Lan = new("이더넷", IPAddress.Parse("192.168.0.10"), IPAddress.Parse("255.255.255.0"), IsDhcp: false);

    public static NetworkModule Module(string mac = "0008DC0D0A01", string ip = "192.168.0.101")
        => new(mac, "WIZ107SR", "4.06", ip, Lan, "");

    public static Dictionary<string, string> Values(string ip = "192.168.0.101") => new()
    {
        ["IM"] = "0", ["LI"] = ip, ["SM"] = "255.255.255.0", ["GW"] = "192.168.0.1", ["DS"] = "8.8.8.8",
        ["OP"] = "0", ["RH"] = "192.168.0.77", ["RP"] = "4000", ["LP"] = "5000", ["RI"] = "1000",
        ["KA"] = "1", ["KI"] = "7000", ["KE"] = "5000",
        ["BR"] = "12", ["DB"] = "1", ["PR"] = "0", ["SB"] = "0", ["FL"] = "0", ["IT"] = "0",
    };
}

public sealed class FakeConnectedDevices(params ConnectedDevice[] devices) : IConnectedDeviceReader
{
    public IReadOnlyList<ConnectedDevice> GetConnectedDevices() => devices;
}

public sealed class FakeModuleService : INetworkModuleService
{
    public List<ModuleAdapter> Adapters { get; } = [ModuleSamples.Lan];
    public List<NetworkModule> Found { get; } = [];
    public Dictionary<string, string> Values { get; set; } = ModuleSamples.Values();
    public Exception? ReadError { get; set; }
    public IReadOnlyDictionary<string, string>? Saved { get; private set; }
    public Func<IReadOnlyDictionary<string, string>, ModuleSaveResult>? OnSave { get; set; }

    public IReadOnlyList<ModuleAdapter> GetAdapters() => Adapters;

    public Task<IReadOnlyList<NetworkModule>> SearchAsync(string searchId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<NetworkModule>>(Found);

    public Task<IReadOnlyDictionary<string, string>> ReadAsync(NetworkModule module, CancellationToken cancellationToken = default)
        => ReadError == null ? Task.FromResult<IReadOnlyDictionary<string, string>>(Values) : Task.FromException<IReadOnlyDictionary<string, string>>(ReadError);

    public Task<ModuleSaveResult> SaveAsync(NetworkModule module, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
    {
        Saved = changes;
        if (OnSave != null) return Task.FromResult(OnSave(changes));
        foreach (var (code, value) in changes) Values[code] = value;
        return Task.FromResult(new ModuleSaveResult(Values, [], []));
    }
}
