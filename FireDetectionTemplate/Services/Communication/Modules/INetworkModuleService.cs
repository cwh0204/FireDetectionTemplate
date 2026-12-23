using System.Net;

namespace FireDetectionTemplate.Services.Communication.Modules;

/// <summary>이 PC의 네트워크 어댑터 주소 하나</summary>
/// <param name="IsDhcp">IP를 자동으로 받는지 (바뀔 수 있음)</param>
public sealed record ModuleAdapter(string Name, IPAddress Address, IPAddress Mask, bool IsDhcp)
{
    public bool Contains(IPAddress other) => ModuleSettings.SameSubnet(Address, other, Mask);
}

/// <summary>검색으로 찾은 통신 모듈</summary>
/// <param name="Mac">MAC 주소 (16진수 12자리). 모듈을 구분하는 값</param>
/// <param name="Adapter">이 모듈이 응답한 PC 쪽 어댑터</param>
/// <param name="SearchId">검색할 때 쓴 검색 ID (설정을 읽고 쓸 때도 필요)</param>
public sealed record NetworkModule(string Mac, string Model, string Version, string Ip, ModuleAdapter Adapter, string SearchId)
{
    public string MacText => string.Join(':', Mac.Chunk(2).Select(c => new string(c)));
}

/// <summary>모듈에 저장한 결과</summary>
/// <param name="Values">재시작 뒤 다시 읽은 값. 모듈이 응답하지 않으면 null</param>
/// <param name="Mismatched">보낸 값과 다르게 읽힌 항목 코드</param>
/// <param name="Errors">모듈이 거부한 명령. 하나라도 있으면 그 뒤의 저장 명령까지 실행되지 않았을 수 있음</param>
public sealed record ModuleSaveResult(
    IReadOnlyDictionary<string, string>? Values,
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Errors);

/// <summary>
/// 보드에 달린 위즈넷 시리얼-이더넷 모듈을 찾아 설정을 읽고 씁니다. 감지기 수신과는 따로 동작합니다.
/// </summary>
public interface INetworkModuleService
{
    IReadOnlyList<ModuleAdapter> GetAdapters();

    /// <summary>모든 어댑터에서 모듈을 찾습니다. 쓸 수 없는 어댑터는 건너뜁니다.</summary>
    Task<IReadOnlyList<NetworkModule>> SearchAsync(string searchId, CancellationToken cancellationToken = default);

    /// <summary>설정을 읽습니다. 모듈이 지원하지 않는 항목은 결과에서 빠집니다.</summary>
    /// <exception cref="TimeoutException">모듈이 응답하지 않음</exception>
    Task<IReadOnlyDictionary<string, string>> ReadAsync(NetworkModule module, CancellationToken cancellationToken = default);

    /// <summary>바꿀 값만 저장하고 모듈을 재시작한 뒤, 다시 읽어 비교합니다.</summary>
    Task<ModuleSaveResult> SaveAsync(
        NetworkModule module, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default);
}
