using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Services.Monitoring;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.Monitoring;

/// <summary>
/// 상태판·구역 상세·상단 요약이 같이 쓰는 구역 목록입니다. 1초마다 상태 엔진에서 바뀐 칸만 읽어 반영합니다.
/// </summary>
/// <remarks>
/// <para>
/// 수신 스레드가 화면을 직접 건드리지 않고, 이 타이머가 1초에 한 번 UI 스레드에서 읽어 갑니다 (AGENTS.md 4절).
/// 구역 목록·크기는 설정이 아니라 엔진이 지금 판정하고 있는 구역을 따릅니다 (설정 저장 직후 엔진 반영 전까지 어긋나지 않게).
/// </para>
/// <para>
/// 1초 갱신은 <see cref="Start"/>를 UI 스레드에서 불러야 시작합니다 (App 시작 시). 테스트는 <see cref="Refresh"/>를 직접 부릅니다.
/// </para>
/// </remarks>
public sealed partial class MonitoringBoardViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IMonitoringStateReader _reader;
    private readonly ILogger<MonitoringBoardViewModel> _logger;
    private readonly TimeProvider _timeProvider;
    private SynchronizationContext? _uiContext;
    private ITimer? _timer;
    private int _posted;
    private bool _blinkOn = true;
    private bool _errorLogged;

    public MonitoringBoardViewModel(IMonitoringStateReader reader, TimeProvider timeProvider, ILogger<MonitoringBoardViewModel> logger)
    {
        _reader = reader;
        _timeProvider = timeProvider;
        _logger = logger;
        Refresh();
    }

    /// <summary>1초 갱신을 시작합니다. 갱신은 이 메서드를 부른 스레드(UI 스레드)에서 합니다.</summary>
    public void Start()
    {
        if (_timer != null) return;
        _uiContext = SynchronizationContext.Current
                     ?? throw new InvalidOperationException("UI 스레드에서 시작해야 합니다");
        _timer = _timeProvider.CreateTimer(_ => PostRefresh(), null, RefreshInterval, RefreshInterval);
    }

    /// <summary>설정 순서의 구역 목록</summary>
    public ObservableCollection<ZoneMonitorViewModel> Zones { get; } = [];

    /// <summary>구역이 하나도 없음 (설정 안내 표시용)</summary>
    [ObservableProperty]
    private bool _isEmpty = true;

    /// <summary>화재 칸이 있는 구역 수</summary>
    [ObservableProperty]
    private int _alarmZoneCount;

    /// <summary>갱신이 끝날 때마다 발생합니다 (선택한 칸 정보 갱신용). UI 스레드에서 발생합니다.</summary>
    public event EventHandler? Refreshed;

    public ZoneMonitorViewModel? Find(int zoneId) => Zones.FirstOrDefault(z => z.ZoneId == zoneId);

    private void PostRefresh()
    {
        // UI 스레드가 바쁠 때 갱신 요청이 쌓이지 않게 하나만 걸어 둔다.
        if (Interlocked.Exchange(ref _posted, 1) == 1) return;
        _uiContext!.Post(_ =>
        {
            Volatile.Write(ref _posted, 0);
            Refresh();
        }, null);
    }

    /// <summary>엔진의 최신 상태를 반영합니다. UI 스레드에서 부릅니다.</summary>
    public void Refresh()
    {
        try
        {
            _blinkOn = !_blinkOn;
            var summaries = _reader.GetZoneSummaries();

            SyncZones(summaries);

            int alarmZones = 0;
            for (int i = 0; i < summaries.Count; i++)
            {
                Zones[i].Update(summaries[i], _reader, _blinkOn);
                if (Zones[i].Alarm > 0) alarmZones++;
            }
            AlarmZoneCount = alarmZones;
            IsEmpty = Zones.Count == 0;
            _errorLogged = false;

            Refreshed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // 화면 갱신 오류가 1초마다 로그를 채우지 않게 연달아 난 오류는 한 번만 남긴다.
            if (!_errorLogged) _logger.LogError(ex, "감시 화면 갱신 중 오류 (다음 주기에 다시 시도)");
            _errorLogged = true;
        }
    }

    /// <summary>구역 목록을 엔진 순서에 맞춥니다. 남아 있는 구역은 같은 객체를 그대로 씁니다 (선택·스크롤 유지).</summary>
    private void SyncZones(IReadOnlyList<Models.Monitoring.ZoneStatusSummary> summaries)
    {
        bool same = summaries.Count == Zones.Count;
        for (int i = 0; same && i < summaries.Count; i++)
        {
            same = summaries[i].ZoneId == Zones[i].ZoneId;
        }
        if (same) return;

        var existing = Zones.ToDictionary(z => z.ZoneId);
        Zones.Clear();
        foreach (var summary in summaries)
        {
            Zones.Add(existing.TryGetValue(summary.ZoneId, out var zone) ? zone : new ZoneMonitorViewModel(summary));
        }
    }

    public void Dispose() => _timer?.Dispose();
}
