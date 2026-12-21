using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Models.Monitoring;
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
    private Dictionary<string, DateTimeOffset> _issueSince = [];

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

    /// <summary>구역이 하나뿐 (상태판에서 바로 칸별 온도를 보여 줌)</summary>
    [ObservableProperty]
    private bool _isSingleZone;

    /// <summary>모든 구역의 확인할 곳 (급한 순서, 같은 급이면 먼저 생긴 것부터)</summary>
    public ObservableCollection<IssueRow> Issues { get; } = [];

    [ObservableProperty]
    private string _issueTitle = "";

    /// <summary>확인할 곳이 없을 때의 안내 (있으면 빈 문자열)</summary>
    [ObservableProperty]
    private string _issueEmptyText = "";

    [ObservableProperty]
    private string _detectorCountText = "";

    /// <summary>전체 현황 (화재·주의·고장·두절·정상, 수신 전은 있을 때만)</summary>
    [ObservableProperty]
    private IReadOnlyList<StatusTotal> _totals = [];

    /// <summary>모든 구역을 합친 상태 수 (조회·설정 화면의 상단 표시)</summary>
    [ObservableProperty]
    private IReadOnlyList<StatusBadge> _totalBadges = [];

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
            IsSingleZone = Zones.Count == 1;
            UpdateTotals();
            UpdateIssues();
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

    private void UpdateTotals()
    {
        int normal = Zones.Sum(z => z.Normal), warning = Zones.Sum(z => z.Warning), alarm = Zones.Sum(z => z.Alarm);
        int fault = Zones.Sum(z => z.Fault), offline = Zones.Sum(z => z.Offline), unknown = Zones.Sum(z => z.Unknown);

        var totals = new List<StatusTotal>(6)
        {
            Total(DetectorStatus.Alarm, alarm),
            Total(DetectorStatus.Warning, warning),
            Total(DetectorStatus.Fault, fault),
            Total(DetectorStatus.Offline, offline),
        };
        if (unknown > 0) totals.Add(Total(DetectorStatus.Unknown, unknown));
        totals.Add(Total(DetectorStatus.Normal, normal));

        if (totals.SequenceEqual(Totals)) return;
        Totals = totals;
        TotalBadges = ZoneMonitorViewModel.BuildBadges(normal, warning, alarm, fault, offline, unknown);
        DetectorCountText = $"감지기 {totals.Sum(t => t.Count):N0}개";

        static StatusTotal Total(DetectorStatus status, int count) => new(status, StatusNames.Of(status), count);
    }

    private void UpdateIssues()
    {
        var now = _timeProvider.GetUtcNow();
        var since = new Dictionary<string, DateTimeOffset>();
        foreach (var issue in Zones.SelectMany(z => z.Issues))
        {
            since[issue.Key] = _issueSince.TryGetValue(issue.Key, out var first) ? first : now;
        }
        _issueSince = since;

        var rows = Zones
            .SelectMany(z => z.Issues, (z, issue) => (Zone: z, Issue: issue))
            .OrderBy(x => x.Issue.Rank)
            .ThenBy(x => since[x.Issue.Key])
            .Select(x => new IssueRow(x.Issue, $"{x.Zone.Name}, {x.Issue.Place}", $"{x.Issue.Detail} · {IssueRow.AgoText(now - since[x.Issue.Key])}"))
            .ToList();
        IssueRow.Sync(Issues, rows);

        IssueTitle = rows.Count == 0 ? "확인할 곳" : $"확인할 곳 {rows.Count:N0}건";
        int unknown = Zones.Sum(z => z.Unknown);
        IssueEmptyText = rows.Count > 0 ? ""
            : unknown > 0 ? $"감지기 {unknown:N0}개의 첫 수신을 기다리고 있습니다."
            : "모든 감지기가 정상입니다.";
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
