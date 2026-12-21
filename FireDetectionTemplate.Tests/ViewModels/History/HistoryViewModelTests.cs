using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.History;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels;
using FireDetectionTemplate.ViewModels.History;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.ViewModels.History;

/// <summary>조회 화면의 조건 → 조회 변환, 안내 문구, 삭제 절차 (저장소는 가짜, 현지 = UTC).</summary>
public class HistoryViewModelTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 15, 30, 0);

    private readonly FixedTimeProvider _time = new(new DateTimeOffset(Now, TimeSpan.Zero));
    private readonly ListLogger _log = new();
    private readonly FakeEvents _events = new();
    private readonly FakeTrend _trend = new();
    private readonly FakeConfig _config = new();
    private readonly FakeDialogs _dialogs = new();

    private EventHistoryViewModel Events() => new(_events, _config, _dialogs, _dialogs, _time, new Logger<EventHistoryViewModel>(_log));

    private TrendHistoryViewModel Trend() => new(_trend, _config, _time, new Logger<TrendHistoryViewModel>(_log));

    private static StoredEvent Fire(long id = 1, string change = "Raised", string message = "[화재 발생] 1라인, 3연 1단, 원인 고온, 온도 61.0℃")
        => new(id, Now, "Alarm", change, 1, "1라인", 3, 1, message);

    // ------------------------------------------------------------------ 이벤트

    [Fact]
    public void 저장된_문구에서_종류_구역_위치를_나눠_보여_준다()
    {
        var row = EventHistoryViewModel.ToRow(Fire());

        Assert.Equal(("화재 발생", "1라인", "3연 1단", "원인 고온, 온도 61.0℃"), (row.Badge.Text, row.ZoneText, row.LocationText, row.Content));
        Assert.Equal(DetectorStatus.Alarm, row.Badge.Status);
        Assert.True(row.CanShowTrend);
    }

    [Fact]
    public void 해제는_정상_색이고_위치_없는_이벤트는_추이로_갈_수_없다()
    {
        Assert.Equal(DetectorStatus.Normal, EventHistoryViewModel.ToRow(Fire(change: "Cleared")).Badge.Status);

        var device = EventHistoryViewModel.ToRow(new StoredEvent(2, Now, "DeviceOffline", "Raised", 1, "1라인", null, null, "[장비 통신 두절] 1라인, 장비 001"));
        Assert.Equal((DetectorStatus.Offline, "-", "장비 001", false), (device.Badge.Status, device.LocationText, device.Content, device.CanShowTrend));
    }

    [Fact]
    public async Task 기간은_오늘을_포함한_날짜로_바꾼다()
    {
        var vm = Events();
        await vm.ReloadAsync();
        Assert.Equal((Now.Date, Now.Date.AddDays(1)), (_events.Last!.From, _events.Last.To));

        vm.Period = EventPeriod.Week;
        await vm.ReloadAsync();
        Assert.Equal(new DateTime(2026, 12, 12), _events.Last.From);

        vm.Period = EventPeriod.Custom;
        vm.FromDate = new DateTime(2026, 12, 1);
        vm.ToDate = new DateTime(2026, 12, 3);
        await vm.ReloadAsync();
        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2026, 12, 4)), (_events.Last.From, _events.Last.To));
    }

    [Fact]
    public async Task 날짜가_거꾸로면_조회하지_않고_알린다()
    {
        var vm = Events();
        vm.Period = EventPeriod.Custom;
        vm.FromDate = new DateTime(2026, 12, 5);
        vm.ToDate = new DateTime(2026, 12, 3);

        await vm.ReloadAsync();

        Assert.Equal("시작 날짜가 끝 날짜보다 늦습니다", vm.EmptyText);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task 더_보기는_이어서_붙인다()
    {
        var cursor = new EventCursor(Now, 2);
        _events.Pages = after => after == null ? new EventPage([Fire(3), Fire(2)], cursor) : new EventPage([Fire(1)], null);
        var vm = Events();
        await vm.ReloadAsync();
        Assert.True(vm.HasMore);

        await vm.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal([3L, 2L, 1L], vm.Rows.Select(r => r.Event.Id));
        Assert.Equal((false, "모두 3건"), (vm.HasMore, vm.StatusText));
    }

    [Fact]
    public async Task 조회가_실패하면_안내하고_다음_조회는_된다()
    {
        _events.Pages = _ => throw new InvalidOperationException("DB 오류");
        var vm = Events();
        await vm.ReloadAsync();
        Assert.Contains("읽지 못했습니다", vm.EmptyText);
        Assert.False(vm.IsLoading);

        _events.Pages = _ => new EventPage([Fire()], null);
        await vm.ReloadAsync();
        Assert.Null(vm.EmptyText);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public async Task 구역_목록은_설정_구역과_지운_구역을_보여_준다()
    {
        _events.Zones = [new EventZone(1, "옛 1라인"), new EventZone(9, "창고")];
        var vm = Events();

        await vm.ActivateAsync();

        Assert.Equal(["전체 구역", "1라인", "2라인", "창고 (지운 구역)"], vm.Zones.Select(z => z.Name));
        Assert.Null(vm.SelectedZone!.Value);
    }

    [Theory]
    [InlineData(false, true, 0)] // 비밀번호 취소
    [InlineData(true, false, 0)] // 확인 창 취소
    [InlineData(true, true, 1)]
    public async Task 삭제는_비밀번호와_확인을_모두_거친다(bool password, bool confirm, int expectedDeletes)
    {
        (_dialogs.Password, _dialogs.Confirm, _events.Count) = (password, confirm, 5);
        var vm = Events();
        vm.DeleteBeforeDate = new DateTime(2026, 12, 1);

        await vm.DeleteOldCommand.ExecuteAsync(null);

        Assert.Equal(expectedDeletes, _events.Deleted.Count);
    }

    [Fact]
    public async Task 오늘_이벤트는_삭제할_수_없다()
    {
        (_dialogs.Password, _dialogs.Confirm, _events.Count) = (true, true, 5);
        var vm = Events();
        Assert.False(vm.DeleteOldCommand.CanExecute(null)); // 날짜를 고르기 전

        vm.DeleteBeforeDate = Now.Date.AddDays(1);
        await vm.DeleteOldCommand.ExecuteAsync(null);

        Assert.Empty(_events.Deleted);
        Assert.Contains("오늘 이벤트는 삭제할 수 없습니다", _dialogs.Alerts.Single());
    }

    // ------------------------------------------------------------------ 추이

    [Fact]
    public async Task 처음에는_첫_구역_전체의_하루를_본다()
    {
        var vm = Trend();

        await vm.ActivateAsync();

        Assert.Equal(new TrendQuery(1, null, null, Now.AddDays(-1), Now), _trend.Last);
        Assert.Equal("1라인 · 구역 전체", vm.TitleText);
        Assert.Equal(60, vm.HighTemperature);
    }

    [Theory]
    [InlineData("0", "0", "연은 1~70 사이로 입력하세요")]
    [InlineData("71", "0", "연은 1~70 사이로 입력하세요")]
    [InlineData("70", "13", "단은 0~12 사이로 입력하세요")]
    [InlineData("70", "-1", "단은 0~12 사이로 입력하세요")]
    [InlineData("가", "0", "연은 1~70 사이로 입력하세요")]
    [InlineData("70", "12", null)]
    public async Task 연과_단은_구역_크기_안이어야_한다(string bay, string level, string? expected)
    {
        var vm = Trend();
        await vm.ActivateAsync();
        (vm.IsDetectorTarget, vm.BayText, vm.LevelText) = (true, bay, level);

        await vm.ReloadAsync();

        Assert.Equal(expected, vm.EmptyText);
    }

    [Fact]
    public async Task 이벤트에서_오면_발생_전후_30분을_본다()
    {
        var at = new DateTime(2026, 12, 17, 3, 0, 0);
        var history = new HistoryViewModel(Events(), Trend(), new Logger<HistoryViewModel>(_log));
        _events.Pages = _ => new EventPage([Fire() with { Time = at }], null);
        await history.Events.ReloadAsync();

        history.Events.ShowTrendCommand.Execute(history.Events.Rows[0]);
        await history.Trend.ReloadAsync();

        Assert.Equal(HistoryTab.Trend, history.SelectedTab);
        Assert.Equal(new TrendQuery(1, 3, 1, at.AddMinutes(-30), at.AddMinutes(30)), _trend.Last);
        Assert.Equal("1라인 · 3연 1단", history.Trend.TitleText);
    }

    [Fact]
    public async Task 지운_구역의_감지기도_볼_수_있다()
    {
        var vm = Trend();

        await vm.ShowDetectorAsync(9, "창고", 5, 2, Now.AddDays(-1));

        Assert.Equal((9, 5, 2), (_trend.Last!.ZoneId, _trend.Last.Bay!.Value, _trend.Last.Level!.Value));
        Assert.Equal("창고 (지운 구역) · 5연 2단", vm.TitleText);
    }

    [Fact]
    public async Task 구역_상세에서_오면_발생_전후_기간을_이어_쓰지_않는다()
    {
        var vm = Trend();
        await vm.ShowDetectorAsync(1, "1라인", 3, 1, Now.AddDays(-1));

        await vm.ShowDetectorAsync(1, "1라인", 4, 1, null);

        Assert.Equal((TrendPeriod.Day, false), (vm.Period, vm.HasEventTime));
        Assert.Equal(Now, _trend.Last!.To);
    }

    [Fact]
    public async Task 새_조회는_진행_중인_조회를_취소하고_늦게_온_결과를_버린다()
    {
        var vm = Trend();
        await vm.ActivateAsync();
        using var started = new ManualResetEventSlim();
        _trend.Handler = (_, token) =>
        {
            started.Set();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("취소되지 않음");
        };
        var slow = vm.ReloadAsync();
        started.Wait(TimeSpan.FromSeconds(10));

        _trend.Handler = null;
        await vm.ReloadAsync();
        await slow;

        Assert.NotNull(vm.Series);
        Assert.False(vm.IsLoading);
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task 기록이_없으면_그래프_대신_안내하고_없는_달을_알린다()
    {
        _trend.Handler = (q, _) => new TrendSeries(q, TimeSpan.FromMinutes(30), [], [], ["2026-11"], ["2026-12"]);
        var vm = Trend();

        await vm.ActivateAsync();

        Assert.Null(vm.Series);
        Assert.Equal("이 기간에 저장된 온도 기록이 없습니다", vm.EmptyText);
        Assert.Equal("2026-11 기록 파일이 없습니다 · 2026-12 기록 파일을 읽지 못했습니다", vm.NoticeText);
    }

    [Fact]
    public void 요약의_최고값은_정밀_기록이_있으면_초까지_보여_준다()
    {
        var query = new TrendQuery(1, 3, 1, Now, Now.AddHours(1));
        var series = new TrendSeries(query, TimeSpan.FromMinutes(1), [new TrendPoint(Now, null, 61.0), new TrendPoint(Now.AddMinutes(1), null, 30)],
            [new TrendSample(Now.AddSeconds(25), 61.0, DetectorStatus.Alarm)], [], []);

        Assert.Equal("기간 중 최고 61.0℃ (12-18 15:30:25)  ·  1분마다 최고 온도", TrendHistoryViewModel.BuildSummary(series));
        Assert.Equal("기간 중 최고 61.0℃ (12-18 15:30)  ·  1분마다 최고 온도", TrendHistoryViewModel.BuildSummary(series with { Samples = [] }));
    }

    // ------------------------------------------------------------------ 가짜

    private sealed class FakeEvents : IEventHistoryService
    {
        public Func<EventCursor?, EventPage> Pages { get; set; } = _ => new EventPage([], null);
        public IReadOnlyList<EventZone> Zones { get; set; } = [];
        public long Count { get; set; }
        public EventQuery? Last { get; private set; }
        public List<DateTime> Deleted { get; } = [];

        public EventPage Query(EventQuery query, EventCursor? after, int limit)
        {
            Last = query;
            return Pages(after);
        }

        public IReadOnlyList<EventZone> GetZones() => Zones;

        public long CountBefore(DateTime before) => Count;

        public int DeleteBefore(DateTime before)
        {
            Deleted.Add(before);
            return (int)Count;
        }
    }

    private sealed class FakeTrend : ITrendHistoryService
    {
        public Func<TrendQuery, CancellationToken, TrendSeries>? Handler { get; set; }
        public TrendQuery? Last { get; private set; }

        public TrendSeries Query(TrendQuery query, CancellationToken cancellationToken)
        {
            Last = query;
            return Handler?.Invoke(query, cancellationToken)
                   ?? new TrendSeries(query, TimeSpan.FromMinutes(1), [new TrendPoint(query.From, 25, 30)], [], [], []);
        }
    }

    private sealed class FakeConfig : IMonitoringConfigService
    {
        public MonitoringConfig Current { get; } = ConfigSamples.TwoLines();
        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged { add { } remove { } }
        public void Load() { }
        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config) => throw new NotSupportedException();
    }

    private sealed class FakeDialogs : IDialogService, IPasswordPromptService
    {
        public bool Password { get; set; }
        public bool Confirm { get; set; }
        public List<string> Alerts { get; } = [];

        public Task ShowAlertAsync(string title, string message, string confirmText = "확인")
        {
            Alerts.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false)
            => Task.FromResult(Confirm);

        public Task<bool> RequestSettingsAccessAsync() => Task.FromResult(Password);

        public Task<bool> RequestAsync(string title, string message) => Task.FromResult(Password);
    }
}
