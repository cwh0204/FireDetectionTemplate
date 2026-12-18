using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels.Alarms;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.ViewModels.Alarms;

public class AlarmPanelViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeAlarmService _alarms = new();
    private readonly AlarmPanelViewModel _panel;

    public AlarmPanelViewModelTests()
    {
        _panel = new AlarmPanelViewModel(_alarms, new Logger<AlarmPanelViewModel>(new ListLogger()));
    }

    private static FireAlarmEntry Fire(long id, DateTimeOffset? cleared = null, DateTimeOffset? acked = null, int occurrences = 1)
        => new(id, 1, "1라인", new DetectorLocation(1, 5, 3), "001", DetectorCause.Smoke | DetectorCause.HighTemperature, 65.0,
            T0, cleared, acked, occurrences, null);

    private void Set(long raiseCount, params FireAlarmEntry[] fires)
    {
        _alarms.Current = AlarmSnapshot.Empty with { Fires = fires, FireRaiseCount = raiseCount, BuzzerOn = fires.Any(f => !f.IsAcknowledged) };
        _panel.Refresh();
    }

    [Fact]
    public void 화재가_없으면_팝업도_띠도_없다()
    {
        Assert.False(_panel.IsFirePopupVisible);
        Assert.False(_panel.IsFireBannerVisible);
    }

    [Fact]
    public void 화재가_나면_팝업을_펼친다()
    {
        Set(1, Fire(1));

        Assert.True(_panel.IsFirePopupVisible);
        Assert.Equal("화재 1건", _panel.FireTitle);
        Assert.Equal(1, _panel.UnacknowledgedFireCount);
        Assert.True(_panel.IsBuzzerOn);
    }

    [Fact]
    public void 접으면_띠로_남고_새_화재가_나면_다시_펼친다()
    {
        Set(1, Fire(1));
        _panel.CollapseFireCommand.Execute(null);
        Assert.True(_panel.IsFireBannerVisible);

        Set(1, Fire(1, cleared: T0.AddSeconds(5))); // 복귀만으로는 펼치지 않음
        Assert.True(_panel.IsFireBannerVisible);

        Set(2, Fire(1, cleared: T0.AddSeconds(5)), Fire(2));
        Assert.True(_panel.IsFirePopupVisible);
        Assert.Equal("화재 2건 (발생 중 1건)", _panel.FireTitle);
    }

    [Fact]
    public void 줄_상태_문구()
    {
        Assert.Equal(("발생 중", FireRowState.Active), Row(Fire(1)));
        Assert.Equal(("확인됨 · 발생 중", FireRowState.AcknowledgedActive), Row(Fire(1, acked: T0)));
        Assert.Equal(("발생 중 · 3회째", FireRowState.Active), Row(Fire(1, occurrences: 3)));

        var cleared = AlarmPanelViewModel.ToRow(Fire(1, cleared: T0.AddSeconds(30)));
        Assert.StartsWith("복귀됨 ", cleared.StateText);
        Assert.Equal(FireRowState.Cleared, cleared.State);

        var row = AlarmPanelViewModel.ToRow(Fire(1));
        Assert.Equal(("1라인, 5연 3단", "연기+고온", "65.0℃"), (row.LocationText, row.CauseText, row.TemperatureText));

        static (string, FireRowState) Row(FireAlarmEntry e)
        {
            var r = AlarmPanelViewModel.ToRow(e);
            return (r.StateText, r.State);
        }
    }

    [Fact]
    public void 구역_보기는_팝업을_접고_구역을_요청한다()
    {
        Set(1, Fire(1));
        ZoneRequestedEventArgs? requested = null;
        _panel.ZoneRequested += (_, e) => requested = e;

        _panel.ShowFireZoneCommand.Execute(_panel.Fires[0]);

        Assert.Equal((1, new DetectorLocation(1, 5, 3)), (requested!.ZoneId, requested.Location!.Value));
        Assert.True(_panel.IsFireBannerVisible);
    }

    [Fact]
    public void 확인과_부저_정지를_서비스에_넘긴다()
    {
        Set(1, Fire(7));

        _panel.AcknowledgeFireCommand.Execute(_panel.Fires[0]);
        _panel.SilenceBuzzerCommand.Execute(null);
        _panel.AcknowledgeAllNoticesCommand.Execute(null);

        Assert.Equal(["fire 7", "silence", "notices"], _alarms.Calls);
    }

    [Fact]
    public void 알림_수는_확인_안_한_것만_센다()
    {
        _alarms.Current = AlarmSnapshot.Empty with
        {
            Notices =
            [
                new NoticeEntry(1, NoticeKind.DeviceOffline, "CRP 수신 · 장비 통신 두절 1대", "001", 1, 1, null, T0, T0, null, false),
                new NoticeEntry(2, NoticeKind.Fault, "1라인 · 장비 001 감지기 고장 1개", "3연 0단", 1, 1, new DetectorLocation(1, 3, 0), T0, T0, null, true),
            ],
        };
        _panel.Refresh();

        Assert.Equal(1, _panel.UnacknowledgedNoticeCount);
        Assert.Equal(["발생 중", "확인됨 · 계속 중"], _panel.Notices.Select(n => n.StateText));
    }

    private sealed class FakeAlarmService : IAlarmService
    {
        public AlarmSnapshot Current { get; set; } = AlarmSnapshot.Empty;
        public List<string> Calls { get; } = [];

        public event EventHandler? Changed { add { } remove { } }

        public void AcknowledgeFire(long id) => Calls.Add($"fire {id}");
        public void AcknowledgeAllFires() => Calls.Add("fires");
        public void SilenceBuzzer() => Calls.Add("silence");
        public void AcknowledgeNotice(long id) => Calls.Add($"notice {id}");
        public void AcknowledgeAllNotices() => Calls.Add("notices");
    }
}
