using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Communication.Modules;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>찾은 모듈 한 줄</summary>
/// <param name="Boards">이 모듈로 데이터를 보내는 보드 번호. 없으면 빈 글자</param>
public sealed record ModuleRow(NetworkModule Module, string Boards)
{
    public string Title => Boards.Length > 0 ? $"CRP {Boards}" : "수신 중인 CRP 없음";
    public string Detail => $"{Module.Ip} · {Module.Model} (펌웨어 {Module.Version})";
}

/// <summary>
/// 설정 › 통신 모듈: 보드에 달린 위즈넷 모듈을 찾아 네트워크 설정을 바꿉니다.
/// </summary>
/// <remarks>
/// 값은 이 프로그램이 아니라 모듈에 저장됩니다. 설정 화면의 [저장]과 따로 동작합니다.
/// 저장하면 모듈이 재시작해 그 보드의 수신이 잠시 끊기므로 한 번에 한 대만, 확인을 받고 저장합니다.
/// </remarks>
public sealed partial class ModuleSettingsViewModel : ObservableObject
{
    private readonly INetworkModuleService _service;
    private readonly IConnectedDeviceReader _connected;
    private readonly IMonitoringConfigService _config;
    private readonly IDialogService _dialogs;
    private readonly ILogger<ModuleSettingsViewModel> _logger;
    private readonly IReadOnlyList<ModuleSettingViewModel> _settings;

    public ModuleSettingsViewModel(
        INetworkModuleService service,
        IConnectedDeviceReader connected,
        IMonitoringConfigService config,
        IDialogService dialogs,
        ILogger<ModuleSettingsViewModel> logger)
    {
        _service = service;
        _connected = connected;
        _config = config;
        _dialogs = dialogs;
        _logger = logger;

        _settings = ModuleSettings.All.Select(d => new ModuleSettingViewModel(d)).ToList();
        foreach (var setting in _settings) setting.PropertyChanged += OnSettingChanged;
        NetworkSettings = _settings.Where(s => s.Group == ModuleSettingGroup.Network).ToList();
        ConnectionSettings = _settings.Where(s => s.Group == ModuleSettingGroup.Connection).ToList();
        ReadOnlySettings = _settings.Where(s => s.Group == ModuleSettingGroup.ReadOnly).ToList();
    }

    public ObservableCollection<ModuleRow> Modules { get; } = [];
    public IReadOnlyList<ModuleSettingViewModel> NetworkSettings { get; }
    public IReadOnlyList<ModuleSettingViewModel> ConnectionSettings { get; }
    public IReadOnlyList<ModuleSettingViewModel> ReadOnlySettings { get; }

    public int SearchIdMaxLength => WiznetProtocol.MaxSearchIdLength;

    [ObservableProperty]
    private string _searchIdText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    private ModuleRow? _selectedModule;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(ReloadCommand), nameof(RevertCommand), nameof(ConnectToThisPcCommand), nameof(SaveCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(ConnectToThisPcCommand))]
    private bool _isLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(RevertCommand), nameof(SaveCommand))]
    private bool _hasChanges;

    /// <summary>[이 PC로 연결]에 쓸 채널 (TCP 서버로 기다리는 채널만)</summary>
    [ObservableProperty]
    private IReadOnlyList<ChannelConfig> _channels = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectToThisPcCommand))]
    private ChannelConfig? _selectedChannel;

    [ObservableProperty]
    private string _statusMessage = "[모듈 찾기]를 누르면 같은 네트워크의 모듈을 찾습니다.";

    [ObservableProperty]
    private bool _isStatusError;

    /// <summary>모듈에 저장하고 확인하는 중</summary>
    public bool IsSaving { get; private set; }

    public bool HasSelection => SelectedModule != null;
    public bool CanEdit => IsLoaded && !IsBusy;

    /// <summary>고치던 값이 사라지지 않도록, 바꾼 값이 있으면 다른 모듈을 고를 수 없음</summary>
    public bool CanSelect => !IsBusy && !HasChanges;

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e) => HasChanges = _settings.Any(s => s.IsChanged);

    partial void OnSelectedModuleChanged(ModuleRow? value)
    {
        if (!IsBusy && value != null) ReloadCommand.Execute(null); // 작업 중에 바뀐 선택은 그 작업이 직접 읽는다
    }

    // ---------------------------------------------------------------- 찾기 / 읽기

    [RelayCommand(CanExecute = nameof(CanSelect))]
    private Task SearchAsync() => RunAsync(async () =>
    {
        string searchId = SearchIdText.Trim();
        if (searchId.Length > SearchIdMaxLength || searchId.Any(c => c is <= ' ' or > '~'))
        {
            Show("검색 ID는 영문과 숫자로 입력하세요.", isError: true);
            return;
        }

        SelectedModule = null;
        Modules.Clear();
        Fill(null);
        Show("모듈을 찾는 중입니다…");

        var found = await _service.SearchAsync(searchId);
        foreach (var module in found) Modules.Add(ToRow(module));

        if (found.Count == 0)
        {
            Show("모듈을 찾지 못했습니다. 모듈 전원과 랜선, 검색 ID, Windows 방화벽에서 이 프로그램이 허용됐는지 확인하세요.", isError: true);
            return;
        }

        if (found.Count > 1)
        {
            Show($"모듈 {found.Count}개를 찾았습니다. 설정할 모듈을 고르세요.");
            return;
        }

        SelectedModule = Modules[0];
        await LoadSelectedAsync();
    });

    [RelayCommand(CanExecute = nameof(CanReload))]
    private Task ReloadAsync() => RunAsync(LoadSelectedAsync);

    private bool CanReload() => !IsBusy && SelectedModule != null;

    private async Task LoadSelectedAsync()
    {
        Fill(null);
        if (SelectedModule is not { } row) return;

        Show("모듈 설정을 읽는 중입니다…");
        Fill(await _service.ReadAsync(row.Module));
        Show($"설정을 읽었습니다. PC 어댑터: {row.Module.Adapter.Name} ({row.Module.Adapter.Address})");
    }

    /// <summary>읽은 값을 화면에 채웁니다. null이면 비웁니다.</summary>
    private void Fill(IReadOnlyDictionary<string, string>? values)
    {
        foreach (var setting in _settings) setting.Load(values?.GetValueOrDefault(setting.Code));
        IsLoaded = values != null;

        int? selectedId = SelectedChannel?.Id;
        Channels = _config.Current.Channels.Where(c => c.IsEnabled && c.Transport == TransportKind.TcpServer).ToList();
        SelectedChannel = Channels.FirstOrDefault(c => c.Id == selectedId) ?? Channels.FirstOrDefault();
    }

    private ModuleRow ToRow(NetworkModule module)
    {
        var boards = IPAddress.TryParse(module.Ip, out var ip)
            ? _connected.GetConnectedDevices().Where(d => ip.Equals(d.Address)).Select(d => d.SourceId).Distinct().Order()
            : Enumerable.Empty<string>();
        return new ModuleRow(module, string.Join(", ", boards));
    }

    // ---------------------------------------------------------------- 고치기

    [RelayCommand(CanExecute = nameof(CanSaveOrRevert))]
    private void Revert()
    {
        foreach (var setting in _settings) setting.Revert();
        Show("바꾼 값을 되돌렸습니다.");
    }

    /// <summary>모듈이 이 PC의 채널로 접속하게 값을 채웁니다. 저장은 하지 않습니다.</summary>
    [RelayCommand(CanExecute = nameof(CanConnectToThisPc))]
    private void ConnectToThisPc()
    {
        if (SelectedModule is not { } row || SelectedChannel is not { } channel) return;

        Setting(ModuleSettings.Mode).Value = ModuleSettings.TcpClient;
        Setting(ModuleSettings.RemoteHost).Value = row.Module.Adapter.Address.ToString();
        Setting(ModuleSettings.RemotePort).Value = channel.Port.ToString();
        Show(HasChanges
            ? "이 PC로 접속하도록 값을 채웠습니다. [모듈에 저장]을 눌러야 적용됩니다."
            : "이미 이 PC로 접속하도록 설정되어 있습니다.");
    }

    private bool CanConnectToThisPc() => CanEdit && SelectedChannel != null;

    private ModuleSettingViewModel Setting(string code) => _settings.First(s => s.Code == code);

    // ---------------------------------------------------------------- 저장

    private bool CanSaveOrRevert() => !IsBusy && HasChanges;

    [RelayCommand(CanExecute = nameof(CanSaveOrRevert))]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (SelectedModule is not { } row) return;

        var values = _settings.Where(s => s.IsSupported).ToDictionary(s => s.Code, s => s.Trimmed);
        if (FindProblem(row, values) is { } problem)
        {
            Show(problem, isError: true);
            return;
        }

        var changed = _settings.Where(s => s.IsChanged).ToList();
        if (!await _dialogs.ShowConfirmAsync("모듈에 저장", ConfirmMessage(row, values, changed), confirmText: "저장 후 재시작", isDanger: true)) return;

        Show("저장하고 모듈을 재시작하는 중입니다. 30초쯤 걸릴 수 있습니다…");
        IsSaving = true;
        ModuleSaveResult result;
        try
        {
            result = await _service.SaveAsync(row.Module, changed.ToDictionary(s => s.Code, s => s.Trimmed));
        }
        finally
        {
            IsSaving = false;
        }

        ShowResult(row, result);
    });

    private void ShowResult(ModuleRow row, ModuleSaveResult result)
    {
        Fill(result.Values);
        if (result.Values == null)
        {
            Show("재시작한 모듈이 응답하지 않아 저장됐는지 확인하지 못했습니다. 잠시 뒤 [모듈 찾기]로 다시 확인하세요.", isError: true);
            return;
        }

        if (result.Values.GetValueOrDefault(ModuleSettings.Ip) is { } ip && ip != row.Module.Ip)
        {
            int index = Modules.IndexOf(row);
            var updated = row with { Module = row.Module with { Ip = ip } };
            if (index >= 0) Modules[index] = updated;
            SelectedModule = updated;
        }

        if (result.Errors.Count > 0)
            Show($"모듈이 일부 명령을 거부해 저장됐는지 확실하지 않습니다 ({string.Join(", ", result.Errors)}). 모듈 전원을 껐다 켠 뒤 다시 읽어 확인하세요.", isError: true);
        else if (result.Mismatched.Count > 0)
            Show($"저장되지 않은 항목이 있습니다: {string.Join(", ", result.Mismatched.Select(c => Setting(c).Label))}", isError: true);
        else
            Show("저장했습니다. 재시작한 모듈에서 다시 읽어 확인했습니다.");
    }

    /// <summary>저장하면 안 되는 이유. 없으면 null</summary>
    private string? FindProblem(ModuleRow row, IReadOnlyDictionary<string, string> values)
    {
        if (_settings.FirstOrDefault(s => s.Error != null) is { } invalid) return $"{invalid.Label}: {invalid.Error}";
        if (ModuleSettings.CheckTogether(values) is { } mismatch) return mismatch;
        if (values.GetValueOrDefault(ModuleSettings.IpMode) == ModuleSettings.Dhcp) return null;

        string? ip = values.GetValueOrDefault(ModuleSettings.Ip);
        if (_service.GetAdapters().Any(a => a.Address.ToString() == ip)) return $"모듈 IP {ip}는 이 PC가 쓰는 주소입니다. 다른 IP를 넣으세요.";
        if (Modules.FirstOrDefault(m => m.Module.Mac != row.Module.Mac && m.Module.Ip == ip) is { } other)
            return $"모듈 IP {ip}는 다른 모듈({other.Title}, {other.Module.MacText})이 쓰는 주소입니다. 다른 IP를 넣으세요.";
        return null;
    }

    private string ConfirmMessage(ModuleRow row, IReadOnlyDictionary<string, string> values, IReadOnlyList<ModuleSettingViewModel> changed)
    {
        string target = row.Boards.Length > 0 ? $"CRP {row.Boards}" : "이 모듈에 연결된 CRP";
        var lines = changed.Select(s => $"{s.Label}: {s.OriginalText} → {s.DisplayText}").ToList();
        lines.Add(string.Empty);
        lines.Add($"모듈이 재시작하는 동안 {target}의 감지기는 감시되지 않으며, 통신 두절이 표시될 수 있습니다.");
        lines.AddRange(Warnings(row.Module, values).Select(w => $"주의: {w}"));
        return string.Join("\n", lines);
    }

    /// <summary>저장은 할 수 있지만 이 프로그램에서 수신이 안 될 수 있는 값</summary>
    private IEnumerable<string> Warnings(NetworkModule module, IReadOnlyDictionary<string, string> values)
    {
        if (values.GetValueOrDefault(ModuleSettings.Mode) != ModuleSettings.TcpClient)
        {
            yield return "동작 모드가 TCP 클라이언트가 아니면 이 프로그램이 데이터를 받지 못합니다.";
        }
        else
        {
            string? host = values.GetValueOrDefault(ModuleSettings.RemoteHost);
            var adapter = _service.GetAdapters().FirstOrDefault(a => a.Address.ToString() == host);
            if (adapter == null) yield return $"보낼 곳({host})이 이 PC의 IP가 아닙니다.";
            else if (adapter.IsDhcp) yield return "이 PC의 IP가 자동 할당이라 바뀔 수 있습니다. PC를 고정 IP로 쓰는 것이 좋습니다.";

            string? port = values.GetValueOrDefault(ModuleSettings.RemotePort);
            if (Channels.All(c => c.Port.ToString() != port)) yield return $"보낼 포트({port})로 기다리는 통신 채널이 없습니다.";
        }

        if (values.GetValueOrDefault(ModuleSettings.IpMode) != ModuleSettings.Dhcp
            && IPAddress.TryParse(values.GetValueOrDefault(ModuleSettings.Ip), out var ip)
            && !module.Adapter.Contains(ip))
            yield return $"모듈 IP({ip})가 이 PC({module.Adapter.Address})와 다른 대역입니다.";
    }

    // ---------------------------------------------------------------- 공통

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "통신 모듈 작업 실패");
            Show(ex is TimeoutException ? "모듈이 응답하지 않습니다. 전원과 랜선을 확인하고 다시 찾으세요." : $"모듈과 통신하지 못했습니다. {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Show(string message, bool isError = false)
    {
        IsStatusError = isError;
        StatusMessage = message;
    }
}
