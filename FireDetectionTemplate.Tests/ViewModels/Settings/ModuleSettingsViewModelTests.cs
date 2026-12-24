using System.Net;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Communication.Modules;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.ViewModels.Settings;

public class ModuleSettingsViewModelTests
{
    private readonly FakeModuleService _service = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly ModuleSettingsViewModel _vm;

    public ModuleSettingsViewModelTests()
    {
        _service.Found.Add(ModuleSamples.Module());
        _vm = new ModuleSettingsViewModel(
            _service,
            new FakeConnectedDevices(
                new ConnectedDevice(1, "007", IPAddress.Parse("192.168.0.101")),
                new ConnectedDevice(1, "008", IPAddress.Parse("192.168.0.102"))),
            new FakeConfig(), _dialogs, NullLogger<ModuleSettingsViewModel>.Instance);
    }

    private ModuleSettingViewModel Field(string code)
        => _vm.NetworkSettings.Concat(_vm.ConnectionSettings).Concat(_vm.ReadOnlySettings).Single(s => s.Code == code);

    [Fact]
    public async Task 하나만_찾으면_바로_읽고_IP가_같은_보드_번호를_보여_준다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);

        Assert.Equal("CRP 007", _vm.SelectedModule!.Title);
        Assert.True(_vm.CanEdit);
        Assert.Equal("192.168.0.101", Field("LI").Value);
        Assert.Equal("115200", Field("BR").DisplayText);
        Assert.False(_vm.HasChanges);
    }

    [Fact]
    public async Task 여러_개면_고른_모듈만_읽는다()
    {
        _service.Found.Add(ModuleSamples.Module("0008DC000002", "192.168.0.150"));

        await _vm.SearchCommand.ExecuteAsync(null);
        Assert.Null(_vm.SelectedModule);
        Assert.False(_vm.IsLoaded);

        _vm.SelectedModule = _vm.Modules[1];
        Assert.True(_vm.IsLoaded);
        Assert.Equal("수신 중인 CRP 없음", _vm.SelectedModule.Title);
    }

    [Fact]
    public async Task 못_찾으면_확인할_것을_알린다()
    {
        _service.Found.Clear();
        await _vm.SearchCommand.ExecuteAsync(null);
        Assert.True(_vm.IsStatusError);
        Assert.Contains("방화벽", _vm.StatusMessage);
    }

    [Fact]
    public async Task 이_PC로_연결은_값만_채우고_저장하면_바뀐_항목만_보낸다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);
        _vm.ConnectToThisPcCommand.Execute(null);

        Assert.Null(_service.Saved);
        Assert.True(_vm.HasChanges);

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new Dictionary<string, string> { ["RH"] = "192.168.0.10", ["RP"] = "5000" }, _service.Saved);
        string message = Assert.Single(_dialogs.Messages);
        Assert.Contains("보낼 포트: 4000 → 5000", message);
        Assert.Contains("CRP 007의 감지기는 감시되지 않으며", message);
        Assert.DoesNotContain("주의:", message);
        Assert.False(_vm.HasChanges);
        Assert.False(_vm.IsStatusError);
    }

    [Fact]
    public async Task 취소하면_보내지_않고_고친_값을_유지한다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);
        Field("RI").Value = "1500";
        _dialogs.Answer = false;

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(_service.Saved);
        Assert.Equal("1500", Field("RI").Value);
    }

    [Theory]
    [InlineData("LI", "192.168.0.10", "이 PC가 쓰는 주소")]
    [InlineData("LI", "192.168.0.102", "다른 모듈")]
    [InlineData("LI", "192.168.0", "쓸 수 있는 IP")]
    [InlineData("LI", "192.168.0.255", "쓸 수 없는 주소")]
    [InlineData("SM", "255.0.255.0", "서브넷 마스크")]
    [InlineData("RP", "0", "1~65535")]
    [InlineData("RP", "65536", "1~65535")]
    [InlineData("RH", "", "이 PC의 IP")]
    public async Task 잘못된_값은_확인_창_없이_막는다(string code, string value, string expected)
    {
        _service.Found.Add(ModuleSamples.Module("0008DC000002", "192.168.0.102"));
        await _vm.SearchCommand.ExecuteAsync(null);
        _vm.SelectedModule = _vm.Modules.Single(m => m.Module.Ip == "192.168.0.101");
        Field(code).Value = value;

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Messages);
        Assert.Null(_service.Saved);
        Assert.True(_vm.IsStatusError);
        Assert.Contains(expected, _vm.StatusMessage);
    }

    [Theory]
    [InlineData("OP", "1", "TCP 클라이언트가 아니면")]
    [InlineData("RH", "192.168.0.55", "이 PC의 IP가 아닙니다")]
    [InlineData("RP", "5999", "통신 채널이 없습니다")]
    [InlineData("LI", "10.0.0.5", "다른 대역")]
    public async Task 수신이_끊길_수_있는_값은_확인_창에서_경고한다(string code, string value, string expected)
    {
        await _vm.SearchCommand.ExecuteAsync(null);
        _vm.ConnectToThisPcCommand.Execute(null);
        Field(code).Value = value;

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains(expected, Assert.Single(_dialogs.Messages));
    }

    [Fact]
    public async Task PC가_자동_IP면_경고한다()
    {
        _service.Adapters[0] = ModuleSamples.Lan with { IsDhcp = true };
        await _vm.SearchCommand.ExecuteAsync(null);
        _vm.ConnectToThisPcCommand.Execute(null);
        await _vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("고정 IP", Assert.Single(_dialogs.Messages));
    }

    [Fact]
    public async Task 고친_값이_있으면_다른_모듈을_고르거나_찾을_수_없다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);
        Field("RI").Value = "1500";
        Assert.False(_vm.CanSelect);
        Assert.False(_vm.SearchCommand.CanExecute(null));

        _vm.RevertCommand.Execute(null);
        Assert.True(_vm.CanSelect);
        Assert.Equal("1000", Field("RI").Value);
    }

    [Fact]
    public async Task IP를_바꾸면_목록에도_새_IP가_나온다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);
        Field("LI").Value = "192.168.0.120";
        await _vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("192.168.0.120", Assert.Single(_vm.Modules).Module.Ip);
        Assert.Same(_vm.Modules[0], _vm.SelectedModule);
    }

    [Fact]
    public async Task 저장을_확인하지_못하면_성공으로_말하지_않는다()
    {
        await _vm.SearchCommand.ExecuteAsync(null);

        _service.OnSave = _ => new ModuleSaveResult(null, [], []);
        Field("RI").Value = "1500";
        await _vm.SaveCommand.ExecuteAsync(null);
        Assert.True(_vm.IsStatusError);
        Assert.False(_vm.IsLoaded);

        await _vm.ReloadCommand.ExecuteAsync(null);
        _service.OnSave = _ => new ModuleSaveResult(_service.Values, ["RI"], []);
        Field("RI").Value = "1500";
        await _vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("재접속 간격", _vm.StatusMessage);

        _service.OnSave = _ => new ModuleSaveResult(_service.Values, [], ["ERNOCOMMAND:RI"]);
        Field("RI").Value = "1500";
        await _vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("거부", _vm.StatusMessage);
        Assert.True(_vm.IsStatusError);
    }

    [Fact]
    public async Task 응답이_없으면_오류를_보여_주고_다시_할_수_있다()
    {
        _service.ReadError = new TimeoutException();
        await _vm.SearchCommand.ExecuteAsync(null);
        Assert.True(_vm.IsStatusError);
        Assert.False(_vm.IsBusy);
        Assert.True(_vm.ReloadCommand.CanExecute(null));
    }

    [Fact]
    public async Task 모듈이_모르는_항목은_고칠_수_없다()
    {
        _service.Values.Remove("KA");
        await _vm.SearchCommand.ExecuteAsync(null);
        Field("KA").Value = "1";
        Assert.False(Field("KA").IsSupported);
        Assert.False(_vm.HasChanges);
    }

    private sealed class FakeDialogs : IDialogService
    {
        public bool Answer { get; set; } = true;
        public List<string> Messages { get; } = [];
        public Task ShowAlertAsync(string title, string message, string confirmText = "확인") => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false)
        {
            Messages.Add(message);
            return Task.FromResult(Answer);
        }
    }

    private sealed class FakeConfig : IMonitoringConfigService
    {
        public MonitoringConfig Current { get; } = ConfigSamples.TwoLines();
        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged { add { } remove { } }
        public void Load() { }
        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config) => throw new NotSupportedException();
    }
}
