using System.IO;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Display;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Display;
using FireDetectionTemplate.Services.Security;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels;
using FireDetectionTemplate.ViewModels.Display;
using FireDetectionTemplate.ViewModels.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.ViewModels.Settings;

/// <summary>설정 화면의 내보내기·불러오기 동작</summary>
public sealed class SettingsTransferTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fdt-settings-").FullName;
    private readonly FakeConfig _config = new();
    private readonly FakeStorage _storage = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakePicker _picker = new();
    private readonly SettingsViewModel _vm;

    public SettingsTransferTests()
    {
        var display = new FakeDisplay();
        _picker.Path = Path.Combine(_directory, "settings.json");
        _vm = new SettingsViewModel(
            _config, _dialogs, new FakePassword(), _storage, new FakeUsage(), display, _picker,
            new SettingsFileService(new FixedTime()),
            new BrandViewModel(display, NullLogger<BrandViewModel>.Instance),
            new ModuleSettingsViewModel(new FakeModuleService(), new FakeConnectedDevices(), _config, _dialogs, NullLogger<ModuleSettingsViewModel>.Instance),
            new FixedTime(), NullLogger<SettingsViewModel>.Instance);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>다른 PC에서 내보낸 파일: '1라인'은 이름이 같고 '새 라인'과 '새 채널'은 없던 항목</summary>
    private void WriteOtherPcFile(StorageSettings? storage = null, int levels = 10)
    {
        var other = new MonitoringConfig(
            [
                new ChannelConfig(80, "CRP 수신", TransportKind.TcpServer, ProtocolKind.Crp, 6000, null, null, null, 15, true),
                new ChannelConfig(81, "새 채널", TransportKind.TcpServer, ProtocolKind.Crp, 6001, null, null, null, 15, true),
            ],
            [
                new ZoneConfig(90, "1라인", DetectorKind.SmokeTemperature, 16, levels, 80, ["011"]),
                new ZoneConfig(91, "새 라인", DetectorKind.SmokeTemperature, 16, 10, 81, ["012"]),
            ],
            new ThresholdSettings(70, 50, 12));
        File.WriteAllText(_picker.Path!, SettingsFile.Serialize(other, storage ?? StorageSettings.Default, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task 내보낸_파일을_다시_읽으면_저장된_설정과_같다()
    {
        await _vm.ExportSettingsCommand.ExecuteAsync(null);

        Assert.Equal("화재감지설정_2026-12-23.json", _picker.DefaultName);
        var read = SettingsFile.Parse(await File.ReadAllTextAsync(_picker.Path!), _config.Current);
        Assert.Equal(_config.Current.Channels, read.Config.Channels);
        Assert.Equal([1, 2], read.Config.Zones.Select(z => z.Id));
        Assert.Contains("내보냈습니다", _vm.StatusMessage);
        Assert.False(_vm.HasChanges);
    }

    [Fact]
    public void 저장하지_않은_변경이_있으면_내보낼_수_없다()
    {
        Assert.True(_vm.ExportSettingsCommand.CanExecute(null));

        _vm.HighTemperatureText = "65";

        Assert.False(_vm.ExportSettingsCommand.CanExecute(null));
        Assert.True(_vm.ImportSettingsCommand.CanExecute(null));
    }

    [Fact]
    public async Task 불러오면_화면에만_채우고_저장해야_적용된다()
    {
        WriteOtherPcFile();

        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        Assert.Equal(["1라인", "새 라인"], _vm.Zones.Select(z => z.Name));
        Assert.Equal("70", _vm.HighTemperatureText);
        Assert.True(_vm.HasChanges);
        Assert.Null(_config.Saved);
        Assert.True(_vm.SaveCommand.CanExecute(null));

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(_config.Saved);
        Assert.Equal([1, 0], _config.Saved.Zones.Select(z => z.Id));      // 이름이 같은 구역은 기록이 이어진다
        Assert.Equal([1, -1], _config.Saved.Channels.Select(c => c.Id));
        Assert.Equal([1, -1], _config.Saved.Zones.Select(z => z.ChannelId));
        Assert.Null(_storage.Saved);                                       // 보관 기간이 같으면 다시 쓰지 않는다
    }

    [Fact]
    public async Task 보관_기간이_다르면_함께_저장된다()
    {
        var storage = StorageSettings.Default with { TelemetryRetentionDays = 30 };
        WriteOtherPcFile(storage);

        await _vm.ImportSettingsCommand.ExecuteAsync(null);
        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(storage, _storage.Saved);
        Assert.Contains("되돌릴 수 없습니다", _dialogs.Messages[^1]); // 기간이 줄면 삭제 경고
    }

    [Fact]
    public async Task 빠지는_구역을_확인_창에_보여주고_취소하면_그대로다()
    {
        WriteOtherPcFile();
        _vm.HighTemperatureText = "65";
        _dialogs.Answer = false;

        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        string message = Assert.Single(_dialogs.Messages);
        Assert.Contains("빠지는 구역: '2라인'", message);
        Assert.Contains("저장하지 않은 변경 사항은 사라집니다", message);
        Assert.Equal("65", _vm.HighTemperatureText);
        Assert.Equal(["1라인", "2라인"], _vm.Zones.Select(z => z.Name));
    }

    [Fact]
    public async Task 되돌리기로_불러오기를_취소한다()
    {
        WriteOtherPcFile();
        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        await _vm.RevertCommand.ExecuteAsync(null);

        Assert.Equal(["1라인", "2라인"], _vm.Zones.Select(z => z.Name));
        Assert.False(_vm.HasChanges);
    }

    [Fact]
    public async Task 불러온_뒤_추가한_채널은_임시_id가_겹치지_않는다()
    {
        WriteOtherPcFile();
        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        _vm.AddChannelCommand.Execute(null);

        Assert.Equal(3, _vm.Channels.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public async Task 값이_범위를_벗어나면_오류로_보여주고_저장을_막는다()
    {
        WriteOtherPcFile(levels: 17);

        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        Assert.True(_vm.HasErrors);
        Assert.False(_vm.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("깨진 내용")]
    [InlineData(null)] // 파일이 없음
    public async Task 읽을_수_없는_파일이면_알리고_설정을_바꾸지_않는다(string? content)
    {
        if (content != null) await File.WriteAllTextAsync(_picker.Path!, content);

        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        Assert.Contains("현재 설정은 그대로입니다", Assert.Single(_dialogs.Messages));
        Assert.False(_vm.HasChanges);
        Assert.Equal(2, _vm.Zones.Count);
    }

    [Fact]
    public async Task 너무_큰_파일은_거부한다()
    {
        using (var file = File.Create(_picker.Path!)) file.SetLength(SettingsFileService.MaxFileBytes + 1);

        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        Assert.Contains("너무 큽니다", Assert.Single(_dialogs.Messages));
    }

    [Fact]
    public async Task 파일_선택을_취소하면_아무_일도_없다()
    {
        _picker.Path = null;

        await _vm.ExportSettingsCommand.ExecuteAsync(null);
        await _vm.ImportSettingsCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Messages);
        Assert.Empty(_vm.StatusMessage);
    }

    [Fact]
    public async Task 내보낼_수_없는_위치면_알린다()
    {
        _picker.Path = Path.Combine(_directory, "없는 폴더", "a.json");

        await _vm.ExportSettingsCommand.ExecuteAsync(null);

        Assert.Contains("만들지 못했습니다", Assert.Single(_dialogs.Messages));
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakePicker : IFilePickerService
    {
        public string? Path { get; set; }
        public string? DefaultName { get; private set; }
        public string? PickImageFile(string title) => null;
        public string? PickSettingsFileToOpen() => Path;

        public string? PickSettingsFileToSave(string defaultFileName)
        {
            DefaultName = defaultFileName;
            return Path;
        }
    }

    private sealed class FakeDialogs : IDialogService
    {
        public bool Answer { get; set; } = true;
        public List<string> Messages { get; } = [];

        public Task ShowAlertAsync(string title, string message, string confirmText = "확인")
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false)
        {
            Messages.Add(message);
            return Task.FromResult(Answer);
        }
    }

    private sealed class FakeConfig : IMonitoringConfigService
    {
        public MonitoringConfig? Saved { get; private set; }

        public MonitoringConfig Current { get; private set; } = new(
            [new ChannelConfig(1, "CRP 수신", TransportKind.TcpServer, ProtocolKind.Crp, 5000, null, null, null, 12, true)],
            [
                new ZoneConfig(1, "1라인", DetectorKind.SmokeTemperature, 16, 13, 1, ["001"]),
                new ZoneConfig(2, "2라인", DetectorKind.SmokeTemperature, 16, 13, 1, ["002"]),
            ],
            ThresholdSettings.Default);

        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged { add { } remove { } }

        public void Load() { }

        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config)
        {
            Saved = Current = config;
            return Task.FromResult(config);
        }
    }

    private sealed class FakeStorage : IStorageSettingsService
    {
        public StorageSettings? Saved { get; private set; }
        public StorageSettings Current { get; private set; } = StorageSettings.Default;
        public event EventHandler? Changed { add { } remove { } }
        public void Load() { }

        public Task SaveAsync(StorageSettings settings)
        {
            Saved = Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUsage : IStorageUsageReader
    {
        public StorageUsage Read() => new(string.Empty, 0, null, null, null);
    }

    private sealed class FakePassword : ISettingsPasswordService
    {
        public bool Verify(string password) => true;
        public string? TryChange(string currentPassword, string newPassword, string confirmPassword) => null;
    }

    private sealed class FakeDisplay : IDisplaySettingsService
    {
        public DisplaySettings Current => DisplaySettings.Default;
        public string? LogoPath => null;
        public event EventHandler? Changed { add { } remove { } }
        public void Load() { }
        public Task<string?> SaveSystemNameAsync(string name) => Task.FromResult<string?>(null);
        public Task SetLogoOnWhiteAsync(bool value) => Task.CompletedTask;
        public Task<string?> ImportLogoAsync(string sourcePath) => Task.FromResult<string?>(null);
        public Task RemoveLogoAsync() => Task.CompletedTask;
    }
}
