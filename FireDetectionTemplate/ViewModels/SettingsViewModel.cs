using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Display;
using FireDetectionTemplate.Services.Navigation;
using FireDetectionTemplate.Services.Security;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.ViewModels.Display;
using FireDetectionTemplate.ViewModels.Settings;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels;

/// <summary>
/// 시스템 설정 화면입니다 (구역·통신 채널·통신 모듈·임계치·저장·시스템 정보·화면 표시).
/// </summary>
/// <remarks>
/// 들어올 때마다 현재 설정을 새로 읽도록 Transient로 등록합니다. 편집 내용은 [저장]을 눌러야 반영되며,
/// 저장하지 않고 나가려 하면 확인을 받습니다 (<see cref="INavigationGuard"/>).
/// 감시 설정(구역·채널·임계치)과 저장 설정은 따로 저장하며, 바뀐 쪽만 씁니다 (저장 설정만 바꾸면 채널을 다시 연결하지 않음).
/// 화면 표시(로고·시스템 이름)와 비밀번호는 [저장]과 따로 바로 저장합니다.
/// </remarks>
public sealed partial class SettingsViewModel : ObservableObject, INavigationGuard
{
    private const int DefaultBayCount = 16;
    private const int DefaultLevelCount = 16;
    private const int DefaultOfflineTimeoutSeconds = 12;

    private readonly IMonitoringConfigService _configService;
    private readonly IDialogService _dialogService;
    private readonly ISettingsPasswordService _passwordService;
    private readonly IStorageSettingsService _storageSettings;
    private readonly IStorageUsageReader _storageUsage;
    private readonly IDisplaySettingsService _display;
    private readonly IFilePickerService _filePicker;
    private readonly ISettingsFileService _settingsFile;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SettingsViewModel> _logger;

    private bool _isLoading;
    private bool _configEdited;
    private bool _storageEdited;
    private int _nextTemporaryChannelId = -1;

    public ObservableCollection<ChannelEditorViewModel> Channels { get; } = [];
    public ObservableCollection<ZoneEditorViewModel> Zones { get; } = [];
    public ObservableCollection<ConfigValidationError> Errors { get; } = [];

    [ObservableProperty]
    private SettingsSection _selectedSection = SettingsSection.Zones;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveZoneCommand), nameof(MoveZoneUpCommand), nameof(MoveZoneDownCommand))]
    private ZoneEditorViewModel? _selectedZone;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveChannelCommand), nameof(MoveChannelUpCommand), nameof(MoveChannelDownCommand))]
    private ChannelEditorViewModel? _selectedChannel;

    [ObservableProperty]
    private string _highTemperatureText = string.Empty;

    [ObservableProperty]
    private string _warningTemperatureText = string.Empty;

    [ObservableProperty]
    private string _deltaTemperatureText = string.Empty;

    // 저장
    [ObservableProperty]
    private string _telemetryRetentionText = string.Empty;

    [ObservableProperty]
    private string _summaryRetentionText = string.Empty;

    [ObservableProperty]
    private string _sampleRetentionText = string.Empty;

    [ObservableProperty]
    private string _minFreeSpaceText = string.Empty;

    [ObservableProperty]
    private string _dataSizeText = "-";

    [ObservableProperty]
    private string _freeSpaceText = "-";

    [ObservableProperty]
    private string _oldestTelemetryText = "-";

    [ObservableProperty]
    private string _oldestSummaryText = "-";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RevertCommand), nameof(ExportSettingsCommand))]
    private bool _hasChanges;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RevertCommand), nameof(ExportSettingsCommand), nameof(ImportSettingsCommand))]
    private bool _isSaving;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // 비밀번호 변경
    [ObservableProperty]
    private string _currentPassword = string.Empty;

    [ObservableProperty]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private string _passwordMessage = string.Empty;

    [ObservableProperty]
    private bool _isPasswordMessageError;

    // 화면 표시
    [ObservableProperty]
    private string _systemNameText = string.Empty;

    [ObservableProperty]
    private bool _logoOnWhite;

    [ObservableProperty]
    private string _displayMessage = string.Empty;

    [ObservableProperty]
    private bool _isDisplayMessageError;

    private bool _isDisplayLoading;

    public SettingsViewModel(
        IMonitoringConfigService configService,
        IDialogService dialogService,
        ISettingsPasswordService passwordService,
        IStorageSettingsService storageSettings,
        IStorageUsageReader storageUsage,
        IDisplaySettingsService display,
        IFilePickerService filePicker,
        ISettingsFileService settingsFile,
        BrandViewModel brand,
        ModuleSettingsViewModel modules,
        TimeProvider timeProvider,
        ILogger<SettingsViewModel> logger)
    {
        _configService = configService;
        _dialogService = dialogService;
        _passwordService = passwordService;
        _storageSettings = storageSettings;
        _storageUsage = storageUsage;
        _display = display;
        _filePicker = filePicker;
        _settingsFile = settingsFile;
        Brand = brand;
        Modules = modules;
        _timeProvider = timeProvider;
        _logger = logger;

        Channels.CollectionChanged += (_, _) =>
        {
            MoveChannelUpCommand.NotifyCanExecuteChanged();
            MoveChannelDownCommand.NotifyCanExecuteChanged();
            OnEditorChanged();
        };
        Zones.CollectionChanged += (_, _) =>
        {
            MoveZoneUpCommand.NotifyCanExecuteChanged();
            MoveZoneDownCommand.NotifyCanExecuteChanged();
            OnEditorChanged();
        };

        LoadFrom(_configService.Current, _storageSettings.Current);
        LoadDisplay();
    }

    public bool HasErrors => Errors.Count > 0;

    public string TotalSummary
    {
        get
        {
            int detectors = Zones.Sum(z => z.ToConfig([]).DetectorCount);
            return $"구역 {Zones.Count}개 · 감지기 {detectors:N0}개 · 채널 {Channels.Count}개";
        }
    }

    public string AppVersion { get; } = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "알 수 없음";
    public string RuntimeVersion { get; } = Environment.Version.ToString();
    public string DatabasePath { get; } = AppPaths.AppDatabasePath;
    public string LogDirectory { get; } = AppPaths.LogDirectory;
    public int PasswordMinLength => SettingsPasswordService.MinLength;

    /// <summary>상단 바 미리보기 (저장된 값)</summary>
    public BrandViewModel Brand { get; }

    /// <summary>통신 모듈 설정. 모듈에 바로 저장하므로 이 화면의 [저장]과 관계없습니다.</summary>
    public ModuleSettingsViewModel Modules { get; }

    public int SystemNameMaxLength => Models.Display.DisplaySettings.MaxSystemNameLength;
    public string DefaultSystemName => Models.Display.DisplaySettings.Default.SystemName;
    public string SystemNameHint => $"{SystemNameMaxLength}자까지. 비우고 저장하면 기본 이름({DefaultSystemName})으로 돌아갑니다.";

    // ---------------------------------------------------------------- 불러오기 / 변경 추적

    private void LoadFrom(MonitoringConfig config, StorageSettings storage)
    {
        _isLoading = true;
        try
        {
            foreach (var channel in Channels)
            {
                channel.PropertyChanged -= OnChannelPropertyChanged;
            }

            Channels.Clear();
            Zones.Clear();

            var channelsById = new Dictionary<int, ChannelEditorViewModel>();
            foreach (var channelConfig in config.Channels)
            {
                var editor = CreateChannelEditor(channelConfig);
                channelsById[channelConfig.Id] = editor;
                Channels.Add(editor);
            }

            foreach (var zoneConfig in config.Zones)
            {
                Zones.Add(CreateZoneEditor(zoneConfig, channelsById.GetValueOrDefault(zoneConfig.ChannelId)));
            }

            HighTemperatureText = NumberText.Format(config.Thresholds.HighTemperature);
            WarningTemperatureText = NumberText.Format(config.Thresholds.WarningTemperature);
            DeltaTemperatureText = NumberText.Format(config.Thresholds.DeltaTemperature);

            TelemetryRetentionText = NumberText.Format(storage.TelemetryRetentionDays);
            SummaryRetentionText = NumberText.Format(storage.SummaryRetentionDays);
            SampleRetentionText = NumberText.Format(storage.SampleRetentionDays);
            MinFreeSpaceText = NumberText.Format(storage.MinFreeSpaceGb);

            SelectedZone = Zones.FirstOrDefault();
            SelectedChannel = Channels.FirstOrDefault();
        }
        finally
        {
            _isLoading = false;
        }

        HasChanges = false;
        _configEdited = false;
        _storageEdited = false;
        Revalidate();
    }

    private ChannelEditorViewModel CreateChannelEditor(ChannelConfig config)
    {
        var editor = new ChannelEditorViewModel(config);
        editor.PropertyChanged += OnChannelPropertyChanged;
        return editor;
    }

    private ZoneEditorViewModel CreateZoneEditor(ZoneConfig config, ChannelEditorViewModel? channel)
        => new(config, channel, SuggestFirstBoardId, OnEditorChanged);

    private void OnChannelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChannelEditorViewModel.Summary) or nameof(ChannelEditorViewModel.TransportOptions))
            return; // 다른 속성 변경에 딸려 오는 계산 속성

        OnEditorChanged();
    }

    partial void OnHighTemperatureTextChanged(string value) => OnEditorChanged();
    partial void OnWarningTemperatureTextChanged(string value) => OnEditorChanged();
    partial void OnDeltaTemperatureTextChanged(string value) => OnEditorChanged();

    partial void OnTelemetryRetentionTextChanged(string value) => OnStorageChanged();
    partial void OnSummaryRetentionTextChanged(string value) => OnStorageChanged();
    partial void OnSampleRetentionTextChanged(string value) => OnStorageChanged();
    partial void OnMinFreeSpaceTextChanged(string value) => OnStorageChanged();

    private void OnEditorChanged()
    {
        if (_isLoading) return;

        _configEdited = true;
        MarkChanged();
    }

    private void OnStorageChanged()
    {
        if (_isLoading) return;

        _storageEdited = true;
        MarkChanged();
    }

    private void MarkChanged()
    {
        HasChanges = true;
        StatusMessage = string.Empty;
        Revalidate();
    }

    private void Revalidate()
    {
        BuildConfig(out var errors);
        BuildStorage(out var storageErrors);

        Errors.Clear();
        foreach (var error in errors.Concat(storageErrors))
        {
            Errors.Add(error);
        }

        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(TotalSummary));
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 편집 내용으로 설정을 만듭니다. 숫자 칸 입력 오류가 있으면 그것만, 없으면 저장 전 검사 결과를 돌려줍니다.
    /// </summary>
    private MonitoringConfig BuildConfig(out IReadOnlyList<ConfigValidationError> errors)
    {
        var inputErrors = new List<ConfigValidationError>();

        var channels = Channels.Select(c => c.ToConfig(inputErrors)).ToList();
        var zones = Zones.Select(z => z.ToConfig(inputErrors)).ToList();
        var thresholds = new ThresholdSettings(
            NumberText.ParseDouble(HighTemperatureText, "임계치", "고온 화재 온도", inputErrors),
            NumberText.ParseDouble(WarningTemperatureText, "임계치", "주의 온도", inputErrors),
            NumberText.ParseDouble(DeltaTemperatureText, "임계치", "평균 대비 편차", inputErrors));

        var config = new MonitoringConfig(channels, zones, thresholds);

        // 숫자 입력 오류가 있으면 0으로 채운 값 때문에 범위 오류가 같이 나오므로, 입력 오류부터 고치게 한다.
        errors = inputErrors.Count > 0 ? inputErrors : MonitoringConfigValidator.Validate(config);
        return config;
    }

    private StorageSettings BuildStorage(out IReadOnlyList<ConfigValidationError> errors)
    {
        var inputErrors = new List<ConfigValidationError>();
        const string section = StorageSettingsValidator.Section;
        var storage = new StorageSettings(
            NumberText.ParseInt(TelemetryRetentionText, section, "측정값 보관", inputErrors),
            NumberText.ParseInt(SummaryRetentionText, section, "구역 요약 보관", inputErrors),
            NumberText.ParseInt(SampleRetentionText, section, "경보 정밀 기록 보관", inputErrors),
            NumberText.ParseInt(MinFreeSpaceText, section, "최소 여유 공간", inputErrors));

        errors = inputErrors.Count > 0 ? inputErrors : StorageSettingsValidator.Validate(storage);
        return storage;
    }

    // ---------------------------------------------------------------- 저장 사용량

    partial void OnSelectedSectionChanged(SettingsSection value)
    {
        if (value == SettingsSection.Storage) RefreshStorageUsageCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RefreshStorageUsageAsync()
    {
        try
        {
            var usage = await Task.Run(_storageUsage.Read);
            DataSizeText = Size(usage.DataBytes);
            FreeSpaceText = usage.FreeBytes is long free ? Size(free) : "알 수 없음";
            OldestTelemetryText = usage.OldestTelemetryMonth ?? "없음";
            OldestSummaryText = usage.OldestSummaryMonth ?? "없음";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "저장 사용량을 읽지 못했습니다");
            DataSizeText = FreeSpaceText = OldestTelemetryText = OldestSummaryText = "읽기 실패";
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):N1} MB",
        _ => $"{bytes / 1024d:N0} KB",
    };

    // ---------------------------------------------------------------- 구역

    [RelayCommand]
    private void AddZone()
    {
        var channel = Channels.FirstOrDefault(c => c.Protocol == ProtocolCatalog.ProtocolFor(DetectorKind.SmokeTemperature));
        var config = new ZoneConfig(
            0,
            UniqueName("구역", Zones.Select(z => z.Name)),
            DetectorKind.SmokeTemperature,
            DefaultBayCount,
            DefaultLevelCount,
            channel?.Id ?? 0,
            [SuggestFirstBoardId(channel)]);

        var editor = CreateZoneEditor(config, channel);
        Zones.Add(editor);
        SelectedZone = editor;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedZone))]
    private async Task RemoveZoneAsync()
    {
        if (SelectedZone is not { } zone) return;

        bool confirmed = await _dialogService.ShowConfirmAsync(
            "구역 삭제",
            $"'{zone.Name}' 구역을 삭제할까요?\n[저장]을 눌러야 반영됩니다.",
            confirmText: "삭제",
            isDanger: true);
        if (!confirmed) return;

        int index = Zones.IndexOf(zone);
        Zones.Remove(zone);
        SelectedZone = Zones.Count == 0 ? null : Zones[Math.Min(index, Zones.Count - 1)];
    }

    private bool HasSelectedZone() => SelectedZone != null;

    [RelayCommand(CanExecute = nameof(CanMoveZoneUp))]
    private void MoveZoneUp() => MoveSelected(Zones, SelectedZone, -1, z => SelectedZone = z);

    [RelayCommand(CanExecute = nameof(CanMoveZoneDown))]
    private void MoveZoneDown() => MoveSelected(Zones, SelectedZone, +1, z => SelectedZone = z);

    private bool CanMoveZoneUp() => SelectedZone != null && Zones.IndexOf(SelectedZone) > 0;
    private bool CanMoveZoneDown() => SelectedZone != null && Zones.IndexOf(SelectedZone) < Zones.Count - 1;

    /// <summary>채널에서 아직 쓰지 않은 가장 작은 다음 보드 ID ("001"부터)</summary>
    private string SuggestFirstBoardId(ChannelEditorViewModel? channel)
    {
        int max = Zones
            .Where(z => z.Channel == channel)
            .SelectMany(z => z.Boards)
            .Select(b => int.TryParse(b.BoardId, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();

        return max < 999 ? (max + 1).ToString("D3", CultureInfo.InvariantCulture) : string.Empty;
    }

    // ---------------------------------------------------------------- 통신 채널

    [RelayCommand]
    private void AddChannel()
    {
        var protocol = ProtocolCatalog.SupportedProtocols[0];
        var transport = ProtocolCatalog.TransportsFor(protocol)[0];
        int port = Channels
            .Select(c => int.TryParse(c.PortText, out int p) ? p : 0)
            .DefaultIfEmpty(4999)
            .Max() + 1;

        var config = new ChannelConfig(
            _nextTemporaryChannelId--,
            UniqueName("채널", Channels.Select(c => c.Name)),
            transport,
            protocol,
            port,
            null,
            null,
            null,
            DefaultOfflineTimeoutSeconds,
            IsEnabled: true);

        var editor = CreateChannelEditor(config);
        Channels.Add(editor);
        SelectedChannel = editor;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedChannel))]
    private async Task RemoveChannelAsync()
    {
        if (SelectedChannel is not { } channel) return;

        var usedBy = Zones.Where(z => z.Channel == channel).Select(z => $"'{z.Name}'").ToList();
        if (usedBy.Count > 0)
        {
            await _dialogService.ShowAlertAsync(
                "채널 삭제 불가",
                $"{string.Join(", ", usedBy)} 구역에서 사용 중인 채널입니다.\n구역의 채널을 먼저 바꾸세요.");
            return;
        }

        bool confirmed = await _dialogService.ShowConfirmAsync(
            "채널 삭제",
            $"'{channel.Name}' 채널을 삭제할까요?\n[저장]을 눌러야 반영됩니다.",
            confirmText: "삭제",
            isDanger: true);
        if (!confirmed) return;

        int index = Channels.IndexOf(channel);
        channel.PropertyChanged -= OnChannelPropertyChanged;
        Channels.Remove(channel);
        SelectedChannel = Channels.Count == 0 ? null : Channels[Math.Min(index, Channels.Count - 1)];
    }

    private bool HasSelectedChannel() => SelectedChannel != null;

    [RelayCommand(CanExecute = nameof(CanMoveChannelUp))]
    private void MoveChannelUp() => MoveSelected(Channels, SelectedChannel, -1, c => SelectedChannel = c);

    [RelayCommand(CanExecute = nameof(CanMoveChannelDown))]
    private void MoveChannelDown() => MoveSelected(Channels, SelectedChannel, +1, c => SelectedChannel = c);

    private bool CanMoveChannelUp() => SelectedChannel != null && Channels.IndexOf(SelectedChannel) > 0;
    private bool CanMoveChannelDown() => SelectedChannel != null && Channels.IndexOf(SelectedChannel) < Channels.Count - 1;

    // ---------------------------------------------------------------- 저장 / 되돌리기

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var config = BuildConfig(out var errors);
        var storage = BuildStorage(out var storageErrors);
        if (errors.Count > 0 || storageErrors.Count > 0) return;

        var current = _storageSettings.Current;
        bool shortened = storage.TelemetryRetentionDays < current.TelemetryRetentionDays
            || storage.SummaryRetentionDays < current.SummaryRetentionDays
            || storage.SampleRetentionDays < current.SampleRetentionDays;

        var message = new List<string> { "저장하면 바로 적용됩니다." };
        if (_configEdited) message.Add("바뀐 채널은 다시 연결되며, 그동안 수신이 잠시 끊깁니다.");
        if (_storageEdited && shortened) message.Add("보관 기간을 줄이면 기간이 지난 기록이 1분 안에 삭제되며 되돌릴 수 없습니다.");

        bool confirmed = await _dialogService.ShowConfirmAsync(
            "설정 저장",
            string.Join("\n", message),
            confirmText: "저장",
            isDanger: _storageEdited && shortened);
        if (!confirmed) return;

        IsSaving = true;
        try
        {
            // 감시 설정을 먼저 저장한다 (저장 설정 저장이 실패해도 감시 설정은 반영되도록)
            var saved = _configEdited ? await _configService.SaveAsync(config) : _configService.Current;
            if (_storageEdited) await _storageSettings.SaveAsync(storage);

            LoadFrom(saved, _storageSettings.Current);
            StatusMessage = $"저장했습니다 ({_timeProvider.GetLocalNow():HH:mm:ss})";
        }
        catch (ConfigValidationException ex)
        {
            await _dialogService.ShowAlertAsync("저장할 수 없습니다", string.Join("\n", ex.Errors.Take(5)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "감시 설정 저장 실패");
            await _dialogService.ShowAlertAsync("저장 실패", $"설정을 저장하지 못했습니다. 이전 설정이 그대로 유지됩니다.\n\n{ex.Message}");
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanSave() => HasChanges && !IsSaving && !HasErrors;

    [RelayCommand(CanExecute = nameof(CanRevert))]
    private async Task RevertAsync()
    {
        bool confirmed = await _dialogService.ShowConfirmAsync(
            "변경 취소",
            "저장하지 않은 변경 사항을 모두 버리고 저장된 설정으로 되돌릴까요?",
            confirmText: "되돌리기",
            isDanger: true);
        if (!confirmed) return;

        LoadFrom(_configService.Current, _storageSettings.Current);
    }

    private bool CanRevert() => HasChanges && !IsSaving;

    public async Task<bool> CanLeaveAsync()
    {
        if (Modules.IsSaving)
        {
            return await _dialogService.ShowConfirmAsync(
                "모듈에 저장하는 중",
                "통신 모듈에 저장하는 중입니다.\n지금 나가면 저장 결과를 볼 수 없습니다. 나갈까요?",
                confirmText: "나가기",
                isDanger: true);
        }

        if (Modules.HasChanges && !await _dialogService.ShowConfirmAsync(
                "모듈에 저장하지 않은 변경",
                "통신 모듈에서 바꾼 값을 모듈에 저장하지 않았습니다.\n저장하지 않고 나갈까요?",
                confirmText: "나가기",
                isDanger: true))
        {
            return false;
        }

        if (!HasChanges) return true;

        return await _dialogService.ShowConfirmAsync(
            "저장하지 않은 변경 사항",
            "저장하지 않은 변경 사항이 있습니다.\n저장하지 않고 나갈까요?",
            confirmText: "나가기",
            isDanger: true);
    }

    // ---------------------------------------------------------------- 설정 내보내기 / 불러오기

    /// <summary>저장된 설정을 파일로 씁니다. 화면과 파일이 달라지지 않도록 저장하지 않은 변경이 있으면 막습니다.</summary>
    [RelayCommand(CanExecute = nameof(CanExportSettings))]
    private async Task ExportSettingsAsync()
    {
        string? path = _filePicker.PickSettingsFileToSave($"화재감지설정_{_timeProvider.GetLocalNow():yyyy-MM-dd}.json");
        if (path == null) return;

        try
        {
            await _settingsFile.ExportAsync(path, _configService.Current, _storageSettings.Current);
            _logger.LogInformation("설정 내보내기: {Path}", path);
            StatusMessage = $"'{Path.GetFileName(path)}' 파일로 내보냈습니다.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "설정 내보내기 실패 ({Path})", path);
            await _dialogService.ShowAlertAsync("내보내기 실패", $"설정 파일을 만들지 못했습니다.\n\n{ex.Message}");
        }
    }

    private bool CanExportSettings() => !HasChanges && !IsSaving;

    /// <summary>파일 내용을 화면에만 채웁니다. [저장]을 눌러야 적용되고 [되돌리기]로 취소할 수 있습니다.</summary>
    [RelayCommand(CanExecute = nameof(CanImportSettings))]
    private async Task ImportSettingsAsync()
    {
        string? path = _filePicker.PickSettingsFileToOpen();
        if (path == null) return;

        try
        {
            var imported = await _settingsFile.ImportAsync(path, _configService.Current);

            bool confirmed = await _dialogService.ShowConfirmAsync(
                "설정 불러오기", ImportMessage(imported.Config), confirmText: "불러오기");
            if (!confirmed) return;

            LoadFrom(imported.Config, imported.Storage);
            _nextTemporaryChannelId = Channels.Select(c => c.Id).Append(0).Min() - 1; // 불러온 새 채널의 임시 id와 겹치지 않게
            _configEdited = true;
            _storageEdited = imported.Storage != _storageSettings.Current;
            HasChanges = true;
            StatusMessage = HasErrors ? string.Empty : "파일을 불러왔습니다. [저장]을 눌러야 적용됩니다.";
            _logger.LogInformation("설정 불러오기 (저장 전): {Path}", path);
        }
        catch (SettingsFileException ex)
        {
            _logger.LogWarning(ex, "설정 파일을 불러올 수 없음 ({Path})", path);
            await _dialogService.ShowAlertAsync("불러올 수 없습니다", $"{ex.Message}\n현재 설정은 그대로입니다.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "설정 불러오기 실패 ({Path})", path);
            await _dialogService.ShowAlertAsync("불러오기 실패", $"설정 파일을 읽지 못했습니다. 현재 설정은 그대로입니다.\n\n{ex.Message}");
        }
    }

    private bool CanImportSettings() => !IsSaving;

    private string ImportMessage(MonitoringConfig imported)
    {
        const int maxNames = 5;

        var lines = new List<string>
        {
            $"파일 내용: 구역 {imported.Zones.Count}개 · 채널 {imported.Channels.Count}개",
            "화면의 구역, 채널, 임계치, 보관 기간을 파일 내용으로 모두 바꿉니다.",
        };

        var keptIds = imported.Zones.Select(z => z.Id).ToHashSet();
        var removed = _configService.Current.Zones.Where(z => !keptIds.Contains(z.Id)).Select(z => $"'{z.Name}'").ToList();
        if (removed.Count > 0)
        {
            string more = removed.Count > maxNames ? $" 외 {removed.Count - maxNames}개" : string.Empty;
            lines.Add($"파일에 없어 빠지는 구역: {string.Join(", ", removed.Take(maxNames))}{more}");
        }

        if (HasChanges) lines.Add("저장하지 않은 변경 사항은 사라집니다.");
        lines.Add("[저장]을 눌러야 적용됩니다.");
        return string.Join("\n", lines);
    }

    // ---------------------------------------------------------------- 비밀번호

    [RelayCommand]
    private void ChangePassword()
    {
        string? error = _passwordService.TryChange(CurrentPassword, NewPassword, ConfirmPassword);

        IsPasswordMessageError = error != null;
        PasswordMessage = error ?? "비밀번호를 변경했습니다.";

        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
    }

    // ---------------------------------------------------------------- 화면 표시 (바로 저장)

    private void LoadDisplay()
    {
        _isDisplayLoading = true;
        try
        {
            var current = _display.Current;
            SystemNameText = current.SystemName == DefaultSystemName ? string.Empty : current.SystemName;
            LogoOnWhite = current.LogoOnWhite;
        }
        finally
        {
            _isDisplayLoading = false;
        }
    }

    [RelayCommand]
    private async Task SaveSystemNameAsync()
    {
        try
        {
            string? error = await _display.SaveSystemNameAsync(SystemNameText);
            ShowDisplayMessage(error ?? $"시스템 이름을 '{_display.Current.SystemName}'(으)로 바꿨습니다.", error != null);
            if (error == null) LoadDisplay();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "시스템 이름 저장 실패");
            ShowDisplayMessage($"시스템 이름을 저장하지 못했습니다. {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private async Task ChooseLogoAsync()
    {
        string? path = _filePicker.PickImageFile("회사 로고 선택");
        if (path == null) return;

        try
        {
            string? error = await _display.ImportLogoAsync(path);
            ShowDisplayMessage(error ?? "로고를 바꿨습니다.", error != null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "로고 저장 실패 ({Path})", path);
            ShowDisplayMessage($"로고를 저장하지 못했습니다. 기존 로고가 그대로 유지됩니다. {ex.Message}", isError: true);
        }
        finally
        {
            RemoveLogoCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveLogo))]
    private async Task RemoveLogoAsync()
    {
        bool confirmed = await _dialogService.ShowConfirmAsync(
            "로고 지우기", "상단 바에서 회사 로고를 지울까요?", confirmText: "지우기", isDanger: true);
        if (!confirmed) return;

        try
        {
            await _display.RemoveLogoAsync();
            ShowDisplayMessage("로고를 지웠습니다.", isError: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "로고 삭제 실패");
            ShowDisplayMessage($"로고를 지우지 못했습니다. {ex.Message}", isError: true);
        }
        finally
        {
            RemoveLogoCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanRemoveLogo() => _display.LogoPath != null;

    partial void OnLogoOnWhiteChanged(bool value)
    {
        if (_isDisplayLoading) return;
        _ = SaveLogoOnWhiteAsync(value);
    }

    private async Task SaveLogoOnWhiteAsync(bool value)
    {
        try
        {
            await _display.SetLogoOnWhiteAsync(value);
            ShowDisplayMessage(value ? "로고 뒤에 흰 바탕을 깔았습니다." : "로고 흰 바탕을 껐습니다.", isError: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "로고 흰 바탕 저장 실패");
            ShowDisplayMessage($"저장하지 못했습니다. {ex.Message}", isError: true);
        }
    }

    private void ShowDisplayMessage(string message, bool isError)
    {
        IsDisplayMessageError = isError;
        DisplayMessage = message;
    }

    // ---------------------------------------------------------------- 공통

    private static void MoveSelected<T>(ObservableCollection<T> items, T? selected, int offset, Action<T> reselect)
        where T : class
    {
        if (selected == null) return;

        int index = items.IndexOf(selected);
        int target = index + offset;
        if (index < 0 || target < 0 || target >= items.Count) return;

        items.Move(index, target);
        reselect(selected);
    }

    private static string UniqueName(string prefix, IEnumerable<string> existing)
    {
        var used = new HashSet<string>(existing.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        for (int n = 1; ; n++)
        {
            string candidate = $"{prefix} {n}";
            if (!used.Contains(candidate)) return candidate;
        }
    }

    partial void OnSelectedZoneChanged(ZoneEditorViewModel? value)
    {
        MoveZoneUpCommand.NotifyCanExecuteChanged();
        MoveZoneDownCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedChannelChanged(ChannelEditorViewModel? value)
    {
        MoveChannelUpCommand.NotifyCanExecuteChanged();
        MoveChannelDownCommand.NotifyCanExecuteChanged();
    }
}
