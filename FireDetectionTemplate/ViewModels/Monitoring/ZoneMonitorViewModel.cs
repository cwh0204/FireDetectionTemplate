using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Services.Monitoring;

namespace FireDetectionTemplate.ViewModels.Monitoring;

/// <summary>상태 수 표시 하나 (예: "화재 1")</summary>
public sealed record StatusBadge(DetectorStatus Status, int Count, string Text);

/// <summary>
/// 화면에 보여 줄 구역 하나입니다. 상태 엔진에서 바뀐 칸만 받아 [연, 단] 배열에 반영합니다.
/// </summary>
/// <remarks>
/// 칸 배열은 화면 격자 컨트롤이 직접 그립니다 (칸마다 바인딩 객체를 만들지 않음, Docs/설계.md 6절).
/// 칸이 바뀌거나 화재 칸이 깜빡일 차례가 되면 <see cref="RenderVersion"/>이 올라가 다시 그립니다.
/// </remarks>
public sealed partial class ZoneMonitorViewModel : ObservableObject
{
    private readonly List<DetectorCellView> _buffer = [];
    private long _since;

    public ZoneMonitorViewModel(ZoneStatusSummary summary)
    {
        ZoneId = summary.ZoneId;
        Reset(summary);
    }

    public int ZoneId { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(BayCount), nameof(LevelCount), nameof(DetectorCount))]
    private ZoneConfig _config = null!; // 생성자의 Reset에서 정함

    public string Name => Config.Name;

    public int BayCount => Config.BayCount;

    public int LevelCount => Config.LevelCount;

    public int DetectorCount => Config.DetectorCount;

    /// <summary>격자를 새로 만든 엔진 버전 (바뀌면 칸 배열을 다시 만듦)</summary>
    public long LayoutVersion { get; private set; }

    /// <summary>칸 상태. 인덱스는 (연-1) × 단 수 + 단</summary>
    public DetectorCellView[] Cells { get; private set; } = [];

    /// <summary>다시 그려야 할 때마다 올라가는 번호 (격자 컨트롤이 바인딩)</summary>
    [ObservableProperty]
    private int _renderVersion;

    /// <summary>화재 칸 깜빡임 단계 (true = 진하게)</summary>
    [ObservableProperty]
    private bool _blinkOn = true;

    [ObservableProperty]
    private int _normal;

    [ObservableProperty]
    private int _warning;

    [ObservableProperty]
    private int _alarm;

    [ObservableProperty]
    private int _fault;

    [ObservableProperty]
    private int _offline;

    [ObservableProperty]
    private int _unknown;

    [ObservableProperty]
    private string _averageText = "-";

    [ObservableProperty]
    private string _maxText = "-";

    /// <summary>0이 아닌 상태 수 (화재 → 주의 → 고장 → 두절 → 수신 전 순서). 모두 정상이면 "정상" 하나.</summary>
    [ObservableProperty]
    private IReadOnlyList<StatusBadge> _badges = [];

    /// <summary>구역에서 가장 급한 상태 (카드·칩 강조색)</summary>
    [ObservableProperty]
    private DetectorStatus _headlineStatus;

    public int IndexOf(int bay, int level) => (bay - 1) * LevelCount + level;

    /// <summary>
    /// 엔진의 최신 상태를 반영합니다. UI 스레드에서 부릅니다.
    /// </summary>
    public void Update(ZoneStatusSummary summary, IMonitoringStateReader reader, bool blinkOn)
    {
        if (summary.LayoutVersion != LayoutVersion
            || summary.Zone.BayCount != BayCount
            || summary.Zone.LevelCount != LevelCount)
        {
            Reset(summary);
        }
        else if (!ReferenceEquals(summary.Zone, Config))
        {
            Config = summary.Zone; // 이름만 바뀐 경우
        }

        bool changed = false;
        _buffer.Clear();
        long next = reader.CopyChanges(ZoneId, _since, _buffer);
        if (next >= 0)
        {
            foreach (var cell in _buffer)
            {
                // 설정 변경 직후 엔진이 아직 옛 크기 격자를 갖고 있을 수 있다 (다음 갱신에서 맞춰짐).
                if (cell.Bay < 1 || cell.Bay > BayCount || cell.Level < 0 || cell.Level >= LevelCount) continue;
                Cells[IndexOf(cell.Bay, cell.Level)] = cell;
                changed = true;
            }
            _since = next;
        }

        ApplyCounts(summary);

        bool blinkChanged = BlinkOn != blinkOn;
        BlinkOn = blinkOn;
        if (changed || (blinkChanged && Alarm > 0))
        {
            RenderVersion++;
        }
    }

    private void Reset(ZoneStatusSummary summary)
    {
        Config = summary.Zone;
        LayoutVersion = summary.LayoutVersion;
        var cells = new DetectorCellView[summary.Zone.DetectorCount];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = new DetectorCellView(i / LevelCount + 1, i % LevelCount, DetectorStatus.Unknown, DetectorCause.None, null, null, false);
        }
        Cells = cells;
        _since = 0;
        RenderVersion++;
    }

    private void ApplyCounts(ZoneStatusSummary s)
    {
        bool countsChanged = Normal != s.Normal || Warning != s.Warning || Alarm != s.Alarm
                             || Fault != s.Fault || Offline != s.Offline || Unknown != s.Unknown;
        Normal = s.Normal;
        Warning = s.Warning;
        Alarm = s.Alarm;
        Fault = s.Fault;
        Offline = s.Offline;
        Unknown = s.Unknown;
        AverageText = TemperatureText(s.AverageTemperature);
        MaxText = TemperatureText(s.MaxTemperature);

        if (countsChanged || Badges.Count == 0)
        {
            Badges = BuildBadges(s);
            HeadlineStatus = Badges[0].Status;
        }
    }

    public static IReadOnlyList<StatusBadge> BuildBadges(ZoneStatusSummary s)
    {
        var badges = new List<StatusBadge>(5);
        Add(DetectorStatus.Alarm, s.Alarm);
        Add(DetectorStatus.Warning, s.Warning);
        Add(DetectorStatus.Fault, s.Fault);
        Add(DetectorStatus.Offline, s.Offline);
        Add(DetectorStatus.Unknown, s.Unknown);

        if (badges.Count == 0)
        {
            badges.Add(new StatusBadge(DetectorStatus.Normal, s.Normal, StatusNames.Of(DetectorStatus.Normal)));
        }
        else if (badges.Count == 1 && badges[0].Status == DetectorStatus.Unknown && s.Unknown == s.Total)
        {
            badges[0] = badges[0] with { Text = StatusNames.Of(DetectorStatus.Unknown) }; // 아직 아무것도 못 받음
        }
        return badges;

        void Add(DetectorStatus status, int count)
        {
            if (count > 0) badges.Add(new StatusBadge(status, count, $"{StatusNames.Of(status)} {count:N0}"));
        }
    }

    public static string TemperatureText(double? value) => value is double t ? $"{t:0.0}℃" : "-";
}
