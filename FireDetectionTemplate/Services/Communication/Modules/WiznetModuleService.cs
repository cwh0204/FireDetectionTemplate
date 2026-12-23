using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Modules;

/// <param name="Response">요청 하나의 응답을 기다리는 시간</param>
/// <param name="Reboot">저장 명령을 보낸 뒤 다시 읽기 전까지 기다리는 시간</param>
/// <param name="Retry">재시작한 모듈이 아직 응답하지 않을 때 다시 시도하는 간격</param>
public sealed record ModuleTiming(TimeSpan Response, TimeSpan Reboot, TimeSpan Retry)
{
    public static ModuleTiming Default { get; } =
        new(TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
}

/// <summary>위즈넷 WIZ107SR·WIZ750SR 구현 (<see cref="WiznetProtocol"/>)</summary>
public sealed class WiznetModuleService(
    Func<IReadOnlyList<ModuleAdapter>> adapters,
    Func<IPAddress, IModuleSocket> openSocket,
    ModuleTiming timing,
    ILogger<WiznetModuleService> logger) : INetworkModuleService
{
    private const int SearchAttempts = 3;
    private const int ReadChunk = 8;
    private const int MaxSilentReads = 4;
    private const int RebootAttempts = 6;
    private static readonly string[] SearchCommands = ["MC", "VR", "MN", "LI", "ST"];

    public IReadOnlyList<ModuleAdapter> GetAdapters() => adapters();

    public async Task<IReadOnlyList<NetworkModule>> SearchAsync(string searchId, CancellationToken cancellationToken = default)
    {
        var results = await Task.WhenAll(adapters().Select(a => SearchOnAsync(a, searchId, cancellationToken))).ConfigureAwait(false);

        // 같은 모듈이 여러 어댑터로 답하면 IP 대역이 맞는 어댑터를 쓴다.
        var modules = results.SelectMany(r => r)
            .GroupBy(m => m.Mac)
            .Select(g => g.OrderByDescending(m => IPAddress.TryParse(m.Ip, out var ip) && m.Adapter.Contains(ip)).First())
            .OrderBy(m => m.Mac, StringComparer.Ordinal)
            .ToList();
        logger.LogInformation("통신 모듈 검색: {Count}개 찾음", modules.Count);
        return modules;
    }

    private async Task<IReadOnlyList<NetworkModule>> SearchOnAsync(ModuleAdapter adapter, string searchId, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, NetworkModule>();
        try
        {
            using var socket = openSocket(adapter.Address);
            for (int i = 0; i < SearchAttempts; i++)
            {
                await SendAsync(socket, WiznetProtocol.BroadcastMac, searchId, SearchCommands, cancellationToken).ConfigureAwait(false);
                await ReceiveAsync(socket, reply =>
                {
                    found[reply.Mac] = new NetworkModule(
                        reply.Mac, reply.Get("MN") ?? "알 수 없음", reply.Get("VR") ?? "-", reply.Get("LI") ?? "-", adapter, searchId);
                    return false;
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SocketException ex)
        {
            // 어댑터 하나를 못 써도 나머지에서는 계속 찾는다.
            logger.LogWarning("통신 모듈 검색: 어댑터 {Adapter}({Address})를 쓸 수 없음 - {Message}", adapter.Name, adapter.Address, ex.Message);
        }

        return [.. found.Values];
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(NetworkModule module, CancellationToken cancellationToken = default)
    {
        using var socket = openSocket(module.Adapter.Address);
        var pending = ModuleSettings.All.Select(s => s.Code).ToList();
        var values = new Dictionary<string, string>();
        int silent = 0;

        while (pending.Count > 0)
        {
            var chunk = pending.Take(ReadChunk).ToList();
            WiznetReply? reply = null;
            await SendAsync(socket, module.Mac, module.SearchId, chunk, cancellationToken).ConfigureAwait(false);
            await ReceiveAsync(socket, r =>
            {
                // 앞서 보낸 요청의 늦은 응답은 넘긴다.
                if (r.Mac != module.Mac || !(chunk.Any(c => r.Get(c) != null) || r.Errors.Count > 0)) return false;
                reply = r;
                return true;
            }, cancellationToken).ConfigureAwait(false);

            if (reply == null)
            {
                if (++silent == MaxSilentReads) throw new TimeoutException("모듈이 응답하지 않습니다.");
                continue;
            }

            silent = 0;
            foreach (string code in chunk)
            {
                if (reply.Get(code) is not { } value) continue;
                values[code] = value;
                pending.Remove(code);
            }

            // 모듈은 모르는 명령을 만나면 그 뒤로는 답하지 않는다. 그 명령만 빼고 나머지를 다시 묻는다.
            if (reply.Errors.FirstOrDefault() is { } error)
            {
                string? rejected = chunk.FirstOrDefault(c => error.EndsWith(":" + c, StringComparison.Ordinal))
                    ?? chunk.FirstOrDefault(pending.Contains);
                if (rejected != null) pending.Remove(rejected);
            }
        }

        return values;
    }

    public async Task<ModuleSaveResult> SaveAsync(
        NetworkModule module, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("통신 모듈 {Mac}({Ip}) 설정 저장: {Changes}",
            module.MacText, module.Ip, string.Join(", ", changes.Select(c => $"{c.Key}={c.Value}")));

        var errors = new List<string>();
        using (var socket = openSocket(module.Adapter.Address))
        {
            // 한 번에 보내 일부만 저장되는 일을 막는다. SV = 저장, RT = 재시작
            string[] commands = [.. changes.Select(c => c.Key + c.Value), "SV", "RT"];
            await SendAsync(socket, module.Mac, module.SearchId, commands, cancellationToken).ConfigureAwait(false);
            await ReceiveAsync(socket, reply =>
            {
                if (reply.Mac == module.Mac) errors.AddRange(reply.Errors);
                return false;
            }, cancellationToken).ConfigureAwait(false);
        }

        // 실제로 저장된 값인지 보려고 재시작한 뒤에 읽는다.
        await Task.Delay(timing.Reboot, cancellationToken).ConfigureAwait(false);
        var actual = await ReadAfterRebootAsync(module, cancellationToken).ConfigureAwait(false);
        if (actual == null)
        {
            logger.LogWarning("통신 모듈 {Mac}: 재시작 후 응답이 없어 저장을 확인하지 못함", module.MacText);
            return new ModuleSaveResult(null, [], errors);
        }

        bool dhcp = actual.GetValueOrDefault(ModuleSettings.IpMode) == ModuleSettings.Dhcp;
        var mismatched = changes
            .Where(c => !(dhcp && ModuleSettings.AddressCodes.Contains(c.Key))
                && !string.Equals(actual.GetValueOrDefault(c.Key), c.Value, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Key)
            .ToList();

        if (mismatched.Count == 0 && errors.Count == 0)
            logger.LogInformation("통신 모듈 {Mac}: 저장 확인됨", module.MacText);
        else
            logger.LogWarning("통신 모듈 {Mac}: 반영 안 된 항목 [{Mismatched}], 모듈 오류 [{Errors}]",
                module.MacText, string.Join(", ", mismatched), string.Join(", ", errors));

        return new ModuleSaveResult(actual, mismatched, errors);
    }

    private async Task<IReadOnlyDictionary<string, string>?> ReadAfterRebootAsync(NetworkModule module, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= RebootAttempts; attempt++)
        {
            try
            {
                return await ReadAsync(module, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or TimeoutException)
            {
                // PC와 바로 연결된 모듈이 재시작하면 어댑터 주소도 잠시 사라진다.
                if (attempt < RebootAttempts) await Task.Delay(timing.Retry, cancellationToken).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task SendAsync(
        IModuleSocket socket, string mac, string searchId, IReadOnlyCollection<string> commands, CancellationToken cancellationToken)
    {
        logger.LogDebug("통신 모듈 {Mac} 요청: {Commands}", mac, string.Join(' ', commands));
        await socket.SendAsync(WiznetProtocol.BuildFrame(mac, searchId, commands), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>응답 시간이 끝나거나 <paramref name="onReply"/>가 true를 돌려줄 때까지 받습니다.</summary>
    private async Task ReceiveAsync(IModuleSocket socket, Func<WiznetReply, bool> onReply, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timing.Response);
        try
        {
            while (true)
            {
                byte[] data = await socket.ReceiveAsync(limit.Token).ConfigureAwait(false);
                if (WiznetProtocol.ParseReply(data) is not { } reply) continue;
                logger.LogDebug("통신 모듈 {Mac} 응답: {Lines}", reply.Mac, string.Join(' ', reply.Lines));
                if (onReply(reply)) return;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 응답을 기다리는 시간이 끝남
        }
    }
}
