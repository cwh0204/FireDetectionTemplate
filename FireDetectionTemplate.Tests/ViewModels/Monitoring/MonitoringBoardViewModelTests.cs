using System.Text;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Monitoring;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels;
using FireDetectionTemplate.ViewModels.Monitoring;
using Microsoft.Extensions.Logging;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.ViewModels.Monitoring;

/// <summary>
/// 실제 상태 엔진에 값을 넣고, 화면 쪽이 1초 갱신(<see cref="MonitoringBoardViewModel.Refresh"/>)으로 바뀐 칸만 반영하는지 봅니다.
/// 구역 1: 32연 × 4단 (보드 001·002), 구역 2: 16연 × 2단 (보드 101).
/// </summary>
public class MonitoringBoardViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly MonitoringStateEngine _engine = new(new DetectorEvaluator());
    private readonly FixedTimeProvider _time = new(T0);
    private readonly ListLogger _log = new();
    private readonly FakeResets _resets = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakePicker _picker = new();

    private static MonitoringConfig Config(params ZoneConfig[] zones)
        => new([CrpChannel()], zones.Length > 0 ? zones : [Zone1(), Zone2()], ThresholdSettings.Default);

    private static ZoneConfig Zone1(int bays = 32, string name = "1라인") => Zone(1, name, bays, 4, 1, "001", "002");

    private static ZoneConfig Zone2() => Zone(2, "2라인", 16, 2, 1, "101");

    private void Apply(MonitoringConfig config) => _engine.ApplyConfig(config, new CrpLocationMapper(config).Devices, _time.GetUtcNow());

    private MonitoringBoardViewModel CreateBoard() => new(_engine, _time, new Logger<MonitoringBoardViewModel>(_log));

    /// <summary>구역 1 보드 001(1~16연 × 4단)을 25℃ 정상으로 보내고 일부 칸만 바꾼다.</summary>
    private void Send(params (int Bay, int Level, ReportedCondition Condition, double? Temperature)[] overrides)
    {
        var readings = new List<DetectorReading>();
        for (int bay = 1; bay <= 16; bay++)
        {
            for (int level = 0; level < 4; level++)
            {
                var o = overrides.FirstOrDefault(x => x.Bay == bay && x.Level == level);
                readings.Add(o.Bay == 0
                    ? new DetectorReading(new DetectorLocation(1, bay, level), 25.0, null, null, ReportedCondition.Normal)
                    : new DetectorReading(new DetectorLocation(1, bay, level), o.Temperature, null, null, o.Condition));
            }
        }
        var at = _time.GetUtcNow();
        _engine.Process(new ReceivedBatch(1, "001", 1, at, readings, 25.0, new RawFrame(1, "test", at, Encoding.ASCII.GetBytes("()"))));
    }

    [Fact]
    public void 구역이_없으면_빈_상태판이다()
    {
        var board = CreateBoard();

        Assert.True(board.IsEmpty);
        Assert.Empty(board.Zones);
    }

    [Fact]
    public void 처음에는_설정_순서대로_모든_칸이_수신_전이다()
    {
        Apply(Config());
        var board = CreateBoard();

        Assert.Equal([1, 2], board.Zones.Select(z => z.ZoneId));
        var zone = board.Zones[0];
        Assert.Equal(128, zone.Cells.Length);
        Assert.All(zone.Cells, c => Assert.Equal(DetectorStatus.Unknown, c.Status));
        Assert.Equal(DetectorStatus.Unknown, zone.HeadlineStatus);
        Assert.Equal("수신 전", Assert.Single(zone.Badges).Text);
    }

    [Fact]
    public void 받은_값을_연_단_위치에_반영한다()
    {
        Apply(Config());
        var board = CreateBoard();

        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();

        var zone = board.Zones[0];
        var cell = zone.Cells[zone.IndexOf(5, 3)];
        Assert.Equal((5, 3, DetectorStatus.Alarm, 27.5), (cell.Bay, cell.Level, cell.Status, cell.Temperature));
        Assert.Equal(DetectorStatus.Normal, zone.Cells[zone.IndexOf(1, 0)].Status);
        Assert.Equal(DetectorStatus.Unknown, zone.Cells[zone.IndexOf(17, 0)].Status); // 보드 002는 아직 안 보냄
        Assert.Equal(1, board.AlarmZoneCount);
    }

    [Fact]
    public void 상태_수는_급한_순서로_보여준다()
    {
        Apply(Config());
        var board = CreateBoard();

        Send((5, 3, ReportedCondition.SmokeDetected, 27.5), (6, 0, ReportedCondition.Normal, 50.0), (7, 0, ReportedCondition.Fault, null));
        board.Refresh();

        var zone = board.Zones[0];
        Assert.Equal(["화재 1", "주의 1", "고장 1", "수신 전 64"], zone.Badges.Select(b => b.Text));
        Assert.Equal(DetectorStatus.Alarm, zone.HeadlineStatus);
        Assert.Equal("50.0℃", zone.MaxText);
    }

    [Fact]
    public void 모두_정상이면_정상_하나만_보여준다()
    {
        Apply(Config(Zone(1, "1라인", 16, 4, 1, "001")));
        var board = CreateBoard();

        Send();
        board.Refresh();

        var badge = Assert.Single(board.Zones[0].Badges);
        Assert.Equal((DetectorStatus.Normal, "정상"), (badge.Status, badge.Text));
        Assert.Equal("25.0℃", board.Zones[0].AverageText);
    }

    [Fact]
    public void 바뀐_칸이_없으면_다시_그리지_않는다()
    {
        Apply(Config());
        var board = CreateBoard();
        var zone = board.Zones[0];
        Send();
        board.Refresh();
        int version = zone.RenderVersion;

        board.Refresh();
        board.Refresh();

        Assert.Equal(version, zone.RenderVersion);
    }

    [Fact]
    public void 화재_칸이_있으면_갱신마다_깜빡임을_위해_다시_그린다()
    {
        Apply(Config());
        var board = CreateBoard();
        var zone = board.Zones[0];
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();
        int version = zone.RenderVersion;
        bool blink = zone.BlinkOn;

        board.Refresh();

        Assert.Equal(version + 1, zone.RenderVersion);
        Assert.NotEqual(blink, zone.BlinkOn);
    }

    [Fact]
    public void 이름만_바뀌면_같은_구역_객체와_칸을_유지한다()
    {
        Apply(Config());
        var board = CreateBoard();
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();
        var zone = board.Zones[0];

        Apply(Config(Zone1(name: "새 이름"), Zone2()));
        board.Refresh();

        Assert.Same(zone, board.Zones[0]);
        Assert.Equal("새 이름", zone.Name);
        Assert.Equal(DetectorStatus.Alarm, zone.Cells[zone.IndexOf(5, 3)].Status);
    }

    [Fact]
    public void 크기가_바뀌면_격자를_다시_만든다()
    {
        Apply(Config());
        var board = CreateBoard();
        Send();
        board.Refresh();
        var zone = board.Zones[0];

        Apply(Config(Zone1(bays: 20), Zone2()));
        board.Refresh();

        Assert.Same(zone, board.Zones[0]);
        Assert.Equal(80, zone.Cells.Length);
        Assert.All(zone.Cells, c => Assert.Equal(DetectorStatus.Unknown, c.Status));
    }

    [Fact]
    public void 구역을_지우거나_순서를_바꾸면_목록을_맞춘다()
    {
        Apply(Config());
        var board = CreateBoard();
        var zone2 = board.Zones[1];

        Apply(Config(Zone2(), Zone(3, "3라인", 16, 2, 1, "201")));
        board.Refresh();

        Assert.Equal([2, 3], board.Zones.Select(z => z.ZoneId));
        Assert.Same(zone2, board.Zones[0]);
    }

    [Fact]
    public void 엔진이_아직_옛_크기일_때_받은_칸은_버린다()
    {
        Apply(Config());
        var zone = new ZoneMonitorViewModel(_engine.GetZoneSummaries()[0] with { Zone = Zone1(bays: 8) });

        zone.Update(_engine.GetZoneSummaries()[0] with { Zone = Zone1(bays: 8) }, _engine, blinkOn: true);

        Assert.Equal(32, zone.Cells.Length);
    }

    // ------------------------------------------------------------------ 상태판 화면

    [Fact]
    public void 구역을_열고_칸을_고르면_상세를_보여준다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();
        var zone = board.Zones[0];

        overview.OpenZone(zone);
        overview.SelectedIndex = zone.IndexOf(5, 3);

        Assert.True(overview.IsDetailOpen);
        var info = overview.SelectedCell!;
        Assert.Equal(("5연 3단", "화재", "연기", "27.5℃"), (info.Title, info.StatusText, info.CauseText, info.TemperatureText));
        Assert.Equal("CRP 001 (1~16연)", info.DeviceText);
    }

    [Fact]
    public void 보드_줄을_누르면_그_보드를_표시하고_다른_칸을_고르면_끈다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        _engine.CheckDevices(_time.GetUtcNow().AddSeconds(13)); // 보드 001·002 모두 두절 (화재 칸은 화재로 남음)
        board.Refresh();
        var zone = board.Zones[0];

        overview.OpenZone(zone);
        Assert.Equal(-1, overview.HighlightedBoard); // 가장 급한 것은 화재 칸 하나
        Assert.Equal("5연 3단", Assert.Single(overview.DetailIssues, r => r.IsSelected).Issue.Place);

        overview.OpenIssue(overview.DetailIssues.Single(r => r.Issue.Place == "CRP 002"));
        Assert.Equal(1, overview.HighlightedBoard);
        Assert.Equal("CRP 002", Assert.Single(overview.DetailIssues, r => r.IsSelected).Issue.Place);

        overview.SelectedIndex = zone.IndexOf(5, 3);
        Assert.Equal(-1, overview.HighlightedBoard);

        overview.GoBackCommand.Execute(null);
        Assert.False(overview.IsDetailOpen);
    }

    [Fact]
    public void 전체_현황과_확인할_곳은_모든_구역을_합친다()
    {
        Apply(Config());
        var board = CreateBoard();
        Assert.StartsWith("감지기 160개", board.IssueEmptyText);

        Send((6, 0, ReportedCondition.Normal, 50.0), (7, 0, ReportedCondition.Fault, null));
        board.Refresh();
        _time.Advance(TimeSpan.FromMinutes(3));
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5), (6, 0, ReportedCondition.Normal, 50.0), (7, 0, ReportedCondition.Fault, null));
        board.Refresh();

        Assert.Equal(["화재 1", "주의 1", "고장 1", "두절 0", "수신 전 96", "정상 61"], board.Totals.Select(t => $"{t.Name} {t.Count}"));
        Assert.Equal(["1라인, 5연 3단", "1라인, 6연 0단", "1라인, 7연 0단"], board.Issues.Select(i => i.Title));
        Assert.EndsWith("방금", board.Issues[0].SubText);
        Assert.EndsWith("3분 전", board.Issues[1].SubText);
        Assert.Equal("", board.IssueEmptyText);
    }

    [Fact]
    public void 구역을_열면_가장_급한_칸을_고르고_목록을_누르면_그_칸으로_간다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5), (2, 0, ReportedCondition.Fault, null));
        board.Refresh();
        var zone = board.Zones[0];

        overview.OpenZone(zone);
        Assert.Equal(zone.IndexOf(5, 3), overview.SelectedIndex);
        Assert.Equal(2, overview.DetailIssues.Count);

        overview.OpenZone(board.Zones[1]);
        overview.OpenIssue(board.Issues[1]);
        Assert.Same(zone, overview.DetailZone);
        Assert.Equal(zone.IndexOf(2, 0), overview.SelectedIndex);
    }

    [Fact]
    public void 연기_화재만_있으면_최고_온도를_화재로_표시하지_않는다()
    {
        Apply(Config());
        var board = CreateBoard();

        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();
        Assert.Equal(DetectorStatus.Normal, board.Zones[0].HottestStatus);

        Send((5, 3, ReportedCondition.Normal, 90.0));
        board.Refresh();
        Assert.Equal(DetectorStatus.Alarm, board.Zones[0].HottestStatus);
    }

    [Theory]
    [InlineData("32", "3", true)]
    [InlineData(" 1 ", "0", true)]
    [InlineData("0", "0", false)]
    [InlineData("33", "0", false)]
    [InlineData("1", "4", false)]
    [InlineData("", "1", false)]
    [InlineData("a", "1", false)]
    public void 연_단을_입력하면_그_칸을_고른다(string bay, string level, bool found)
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        overview.OpenZone(board.Zones[0]);
        (overview.GotoBay, overview.GotoLevel) = (bay, level);

        overview.GotoCell();

        Assert.Equal(found, overview.SelectedIndex >= 0);
        Assert.Equal(found ? "" : "1~32연, 0~3단", overview.GotoError);
        if (found) Assert.Equal($"{bay.Trim()}연 {level}단", overview.SelectedCell!.Title);
    }

    [Theory]
    [InlineData(DetectorStatus.Normal, false, "85연 3단 · 28.4℃ · 정상")]
    [InlineData(DetectorStatus.Offline, true, "85연 3단 · 두절")]
    [InlineData(DetectorStatus.Alarm, true, "85연 3단 · 28.4℃ · 화재 · 통신 두절")]
    public void 칸_설명은_위치와_온도와_상태를_보여준다(DetectorStatus status, bool deviceOffline, string expected)
        => Assert.Equal(expected, ZoneMonitorViewModel.CellText(new DetectorCellView(85, 3, status, DetectorCause.None, 28.4, T0, deviceOffline)));

    // ------------------------------------------------------------------ 감지기 리셋

    private (MonitoringBoardViewModel Board, OverviewViewModel Overview) OpenFire()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        Send((5, 3, ReportedCondition.SmokeDetected, 27.5));
        board.Refresh();
        overview.OpenZone(board.Zones[0]);
        return (board, overview);
    }

    [Fact]
    public async Task 감지기_리셋은_확인을_받고_보내며_화재_표시는_그대로_둔다()
    {
        var (board, overview) = OpenFire();

        await overview.ResetDetectorCommand.ExecuteAsync(null);

        Assert.Equal([new DetectorLocation(1, 5, 3)], _resets.Requests);
        Assert.Contains("1라인, 5연 3단", _dialogs.LastMessage);
        Assert.Contains("지금 화재 상태", _dialogs.LastMessage);
        Assert.StartsWith("5연 3단: CRP가 리셋 명령을 받았습니다", overview.ResetStatusText);
        board.Refresh();
        Assert.Equal(DetectorStatus.Alarm, overview.SelectedCell!.Status);

        overview.SelectedIndex = 0;
        Assert.Null(overview.ResetStatusText);
    }

    [Fact]
    public async Task 리셋_확인을_취소하면_보내지_않는다()
    {
        var (_, overview) = OpenFire();
        _dialogs.OnConfirm = () => false;

        await overview.ResetDetectorCommand.ExecuteAsync(null);

        Assert.Empty(_resets.Requests);
        Assert.Null(overview.ResetStatusText);
    }

    [Fact]
    public async Task 확인하는_동안_다른_칸을_골라도_처음_고른_감지기만_리셋한다()
    {
        var (_, overview) = OpenFire();
        _dialogs.OnConfirm = () =>
        {
            overview.SelectedIndex = 0;
            return true;
        };

        await overview.ResetDetectorCommand.ExecuteAsync(null);

        Assert.Equal([new DetectorLocation(1, 5, 3)], _resets.Requests);
        Assert.StartsWith("5연 3단:", overview.ResetStatusText);
    }

    [Fact]
    public async Task 확인하는_동안_구역_배치가_바뀌면_보내지_않는다()
    {
        var (board, overview) = OpenFire();
        _dialogs.OnConfirm = () =>
        {
            Apply(Config(Zone1(bays: 20), Zone2()));
            board.Refresh();
            return true;
        };

        await overview.ResetDetectorCommand.ExecuteAsync(null);

        Assert.Empty(_resets.Requests);
        Assert.Contains("설정이 바뀌어", overview.ResetStatusText);
    }

    [Theory]
    [InlineData(DeviceCommandOutcome.NoResponse, "응답하지 않습니다")]
    [InlineData(DeviceCommandOutcome.NotConnected, "연결되어 있지 않아")]
    [InlineData(DeviceCommandOutcome.Failed, "보내지 못했습니다")]
    public async Task 리셋이_안_되면_이유를_보여준다(DeviceCommandOutcome outcome, string expected)
    {
        var (_, overview) = OpenFire();
        _resets.Outcome = outcome;

        await overview.ResetDetectorCommand.ExecuteAsync(null);

        Assert.Contains(expected, overview.ResetStatusText);
    }

    [Fact]
    public void 수신_전이거나_보드가_끊긴_감지기는_리셋할_수_없다()
    {
        var (board, overview) = OpenFire();
        Assert.True(overview.ResetDetectorCommand.CanExecute(null));

        overview.SelectedIndex = board.Zones[0].IndexOf(17, 0); // 보드 002는 아직 안 보냄
        Assert.False(overview.ResetDetectorCommand.CanExecute(null));

        overview.SelectedIndex = board.Zones[0].IndexOf(5, 3);
        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.CheckDevices(_time.GetUtcNow());
        board.Refresh();
        Assert.False(overview.ResetDetectorCommand.CanExecute(null));
    }

    // ------------------------------------------------------------------ 여러 개 리셋

    /// <summary>화재 5연 3단, 주의 6연 0단, 고장 7연 0단·8연 1단, 감지기 두절 9연 0단 (모두 보드 001)</summary>
    private (MonitoringBoardViewModel Board, OverviewViewModel Overview) OpenManyIssues()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        SendManyIssues();
        board.Refresh();
        overview.OpenZone(board.Zones[0]);
        return (board, overview);
    }

    private void SendManyIssues(ReportedCondition at7 = ReportedCondition.Fault) => Send(
        (5, 3, ReportedCondition.SmokeDetected, 27.5),
        (6, 0, ReportedCondition.Normal, 50.0),
        (7, 0, at7, null),
        (8, 1, ReportedCondition.Fault, null),
        (9, 0, ReportedCondition.Offline, null));

    [Fact]
    public async Task 여러_개_리셋은_화재_주의_고장만_급한_순서로_보여준다()
    {
        var (_, overview) = OpenManyIssues();
        _picker.OnPick = _ => [];

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Equal(["5연 3단 연기 001", "6연 0단 50.0℃ 001", "7연 0단 감지기 고장 001", "8연 1단 감지기 고장 001"],
            _picker.Choices.Select(c => $"{c.Place} {c.Detail} {c.Device}"));
        Assert.Empty(_resets.Requests); // 고르지 않으면 확인 창도 없이 끝난다
        Assert.Equal("", _dialogs.LastMessage);
        Assert.Null(overview.ResetManyStatusText);
    }

    [Fact]
    public async Task 고른_감지기만_차례로_리셋하고_화재가_있으면_먼저_알린다()
    {
        var (board, overview) = OpenManyIssues();
        _picker.OnPick = c => [c[0], c[2]];
        var progress = new List<string?>();
        _resets.OnReset = _ =>
        {
            progress.Add(overview.ResetManyStatusText);
            Assert.False(overview.ResetDetectorCommand.CanExecute(null)); // 보내는 동안 하나씩 리셋도 막는다
            Assert.False(overview.ResetManyCommand.CanExecute(null));
            return DeviceCommandOutcome.Acknowledged;
        };

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Equal([new DetectorLocation(1, 5, 3), new DetectorLocation(1, 7, 0)], _resets.Requests);
        Assert.Contains("감지기 2개를", _dialogs.LastMessage);
        Assert.Contains("화재 상태인 감지기가 1개", _dialogs.LastMessage);
        Assert.Contains("2개 중 1번째, 5연 3단", progress[0]);
        Assert.Contains("2개 중 2번째, 7연 0단", progress[1]);
        Assert.StartsWith("1라인: 2개 중 2개를 CRP가 받았습니다.", overview.ResetManyStatusText);
        Assert.True(overview.ResetManyCommand.CanExecute(null));
        board.Refresh();
        Assert.Equal(1, board.Zones[0].Alarm); // 화면 상태는 그대로 둔다
    }

    [Fact]
    public async Task 화재가_없으면_화재_경고를_붙이지_않는다()
    {
        var (_, overview) = OpenManyIssues();
        _picker.OnPick = c => [c[1]];

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.DoesNotContain("화재 상태", _dialogs.LastMessage);
    }

    [Fact]
    public async Task 여러_개_리셋_확인을_취소하면_보내지_않는다()
    {
        var (_, overview) = OpenManyIssues();
        _dialogs.OnConfirm = () => false;

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Empty(_resets.Requests);
        Assert.Null(overview.ResetManyStatusText);
    }

    [Theory]
    [InlineData(DeviceCommandOutcome.NoResponse, "응답 없음 1개: 6연 0단")]
    [InlineData(DeviceCommandOutcome.NotConnected, "CRP 연결 안 됨 1개: 6연 0단")]
    [InlineData(DeviceCommandOutcome.Failed, "전송 실패 1개: 6연 0단")]
    public async Task 응답이_없는_보드는_남은_감지기를_건너뛴다(DeviceCommandOutcome outcome, string expected)
    {
        var (_, overview) = OpenManyIssues();
        _resets.OnReset = l => l.Bay == 6 ? outcome : DeviceCommandOutcome.Acknowledged;

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Equal([5, 6], _resets.Requests.Select(r => r.Bay));
        Assert.Contains("4개 중 1개를", overview.ResetManyStatusText);
        Assert.Contains(expected, overview.ResetManyStatusText);
        Assert.Contains("건너뜀 2개: 7연 0단, 8연 1단", overview.ResetManyStatusText);
    }

    [Fact]
    public async Task 다른_보드의_감지기는_계속_리셋한다()
    {
        var (_, overview) = OpenManyIssues();
        _picker.OnPick = c => [c[0], c[1] with { Location = new DetectorLocation(1, 20, 0), Device = "002" }];
        _resets.OnReset = l => l.Bay == 5 ? DeviceCommandOutcome.NoResponse : DeviceCommandOutcome.Acknowledged;

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Equal([5, 20], _resets.Requests.Select(r => r.Bay));
    }

    [Theory]
    [InlineData(ReportedCondition.SmokeDetected)] // 고장으로 골랐는데 그사이 화재
    [InlineData(ReportedCondition.Normal)]        // 이미 정상
    public async Task 고른_뒤에_상태가_바뀐_감지기는_보내지_않는다(ReportedCondition changed)
    {
        var (board, overview) = OpenManyIssues();
        _picker.OnPick = c => [c[2], c[3]];
        _dialogs.OnConfirm = () =>
        {
            SendManyIssues(at7: changed);
            board.Refresh();
            return true;
        };

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Equal([new DetectorLocation(1, 8, 1)], _resets.Requests);
        Assert.Contains("상태가 바뀌어 보내지 않음 1개: 7연 0단", overview.ResetManyStatusText);
    }

    [Fact]
    public async Task 보내는_도중_구역_배치가_바뀌면_남은_감지기는_보내지_않는다()
    {
        var (board, overview) = OpenManyIssues();
        _resets.OnReset = _ =>
        {
            Apply(Config(Zone1(bays: 20), Zone2()));
            board.Refresh();
            return DeviceCommandOutcome.Acknowledged;
        };

        await overview.ResetManyCommand.ExecuteAsync(null);

        Assert.Single(_resets.Requests);
        Assert.Contains("구역 설정이 바뀌어 보내지 않음 3개", overview.ResetManyStatusText);
        Assert.False(overview.IsResetting);
    }

    [Fact]
    public void 고를_감지기가_없거나_보드가_끊기면_여러_개_리셋을_누를_수_없다()
    {
        var (board, overview) = OpenManyIssues();
        Assert.True(overview.ResetManyCommand.CanExecute(null));

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.CheckDevices(_time.GetUtcNow());
        board.Refresh();
        Assert.False(overview.ResetManyCommand.CanExecute(null));

        overview.OpenZone(board.Zones[1]);
        Assert.False(overview.ResetManyCommand.CanExecute(null));
    }

    private sealed class FakePicker : IDetectorPickerService
    {
        public Func<IReadOnlyList<DetectorChoice>, IReadOnlyList<DetectorChoice>> OnPick { get; set; } = c => c;
        public IReadOnlyList<DetectorChoice> Choices { get; private set; } = [];

        public Task<IReadOnlyList<DetectorChoice>> PickForResetAsync(string zoneName, IReadOnlyList<DetectorChoice> choices)
        {
            Choices = choices;
            return Task.FromResult(OnPick(choices));
        }
    }

    private sealed class FakeResets : IDetectorResetService
    {
        public List<DetectorLocation> Requests { get; } = [];
        public DeviceCommandOutcome Outcome { get; set; } = DeviceCommandOutcome.Acknowledged;
        public Func<DetectorLocation, DeviceCommandOutcome>? OnReset { get; set; }

        public Task<DeviceCommandOutcome> ResetAsync(DetectorLocation location, CancellationToken cancellationToken = default)
        {
            Requests.Add(location);
            return Task.FromResult(OnReset?.Invoke(location) ?? Outcome);
        }
    }

    private sealed class FakeDialogs : IDialogService
    {
        public Func<bool> OnConfirm { get; set; } = () => true;
        public string LastMessage { get; private set; } = "";

        public Task ShowAlertAsync(string title, string message, string confirmText = "확인") => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false)
        {
            LastMessage = message;
            return Task.FromResult(OnConfirm());
        }
    }

    [Fact]
    public void 다른_구역을_열면_칸_선택을_지운다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        overview.OpenZone(board.Zones[0]);
        overview.SelectedIndex = 3;

        overview.TabZone = board.Zones[1];

        Assert.Same(board.Zones[1], overview.DetailZone);
        Assert.Equal(-1, overview.SelectedIndex);
        Assert.Null(overview.SelectedCell);
    }

    [Fact]
    public void 탭_목록이_선택을_지워도_상세는_닫히지_않는다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        overview.OpenZone(board.Zones[0]);

        overview.TabZone = null;

        Assert.Same(board.Zones[0], overview.DetailZone);
    }

    [Fact]
    public void 보고_있던_구역을_지우면_상태판으로_돌아간다()
    {
        Apply(Config());
        var board = CreateBoard();
        var overview = new OverviewViewModel(board, _time, _resets, _dialogs, _picker);
        overview.OpenZone(board.Zones[0]);

        Apply(Config(Zone2()));
        board.Refresh();

        Assert.False(overview.IsDetailOpen);
    }

    [Fact]
    public void 선택한_칸의_마지막_수신은_경과_시간과_함께_보여준다()
    {
        var zone = Zone1();
        var cell = new DetectorCellView(20, 1, DetectorStatus.Offline, DetectorCause.None, 25.0, T0, DeviceOffline: true);

        var info = OverviewViewModel.Describe(zone, cell, T0.AddSeconds(42));

        Assert.EndsWith("(42초 전)", info.LastReceivedText);
        Assert.Equal("CRP 002 (17~32연) · 통신 두절", info.DeviceText);
        Assert.Equal("-", info.CauseText);
        Assert.Equal(("-", "마지막 값 25.0℃"), (info.TemperatureText, info.DeltaText)); // 오래된 온도를 크게 보이지 않음
    }

    [Fact]
    public void 통신이_끊긴_화재_칸은_온도를_남기고_오래된_값임을_알린다()
    {
        var cell = new DetectorCellView(20, 1, DetectorStatus.Alarm, DetectorCause.HighTemperature, 72.0, T0, DeviceOffline: true);

        var info = OverviewViewModel.Describe(Zone1(), cell, T0.AddSeconds(42), 25);

        Assert.Equal(("72.0℃", "통신이 끊기기 전 마지막 값"), (info.TemperatureText, info.DeltaText));
    }
}
