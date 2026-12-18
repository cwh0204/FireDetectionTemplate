using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>
/// 설정 화면에서 편집 중인 통신 채널 하나입니다.
/// </summary>
public sealed partial class ChannelEditorViewModel : ObservableObject
{
    /// <summary>저장된 채널은 DB id, 새 채널은 음수 임시 id (구역이 새 채널을 참조할 수 있게)</summary>
    public int Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransportOptions), nameof(Summary))]
    private ProtocolKind _protocol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesPort), nameof(IsTcpClient), nameof(IsSerial), nameof(Summary))]
    private TransportKind _transport;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string _portText;

    [ObservableProperty]
    private string _remoteHost;

    [ObservableProperty]
    private string _serialPortName;

    [ObservableProperty]
    private string _baudRateText;

    [ObservableProperty]
    private string _offlineTimeoutText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _isEnabled;

    public ChannelEditorViewModel(ChannelConfig config)
    {
        Id = config.Id;
        _name = config.Name;
        _protocol = config.Protocol;
        _transport = config.Transport;
        _portText = NumberText.Format(config.Port);
        _remoteHost = config.RemoteHost ?? string.Empty;
        _serialPortName = config.SerialPortName ?? string.Empty;
        _baudRateText = config.BaudRate is int baud ? NumberText.Format(baud) : string.Empty;
        _offlineTimeoutText = NumberText.Format(config.OfflineTimeoutSeconds);
        _isEnabled = config.IsEnabled;
    }

    public static IReadOnlyList<OptionItem<ProtocolKind>> ProtocolOptions { get; } =
        ProtocolCatalog.SupportedProtocols.Select(p => new OptionItem<ProtocolKind>(p, DisplayNames.Of(p))).ToList();

    public IReadOnlyList<OptionItem<TransportKind>> TransportOptions =>
        ProtocolCatalog.TransportsFor(Protocol).Select(t => new OptionItem<TransportKind>(t, DisplayNames.Of(t))).ToList();

    public bool UsesPort => ProtocolCatalog.UsesPort(Transport);
    public bool IsTcpClient => Transport == TransportKind.TcpClient;
    public bool IsSerial => Transport == TransportKind.Serial;

    /// <summary>목록에 표시하는 한 줄 요약</summary>
    public string Summary
    {
        get
        {
            string address = UsesPort ? $"포트 {PortText}" : SerialPortName;
            string state = IsEnabled ? string.Empty : " · 사용 안 함";
            return $"{DisplayNames.Of(Protocol)} · {DisplayNames.Of(Transport)} · {address}{state}";
        }
    }

    partial void OnProtocolChanged(ProtocolKind value)
    {
        // 프로토콜이 바뀌면 그 프로토콜이 지원하는 전송 방식으로 맞춘다.
        var transports = ProtocolCatalog.TransportsFor(value);
        if (transports.Count > 0 && !transports.Contains(Transport))
        {
            Transport = transports[0];
        }
    }

    /// <summary>
    /// 입력값으로 설정을 만듭니다. 숫자 칸에 숫자가 아닌 글자가 있으면 <paramref name="inputErrors"/>에 추가합니다.
    /// </summary>
    public ChannelConfig ToConfig(List<ConfigValidationError> inputErrors)
    {
        string at = $"채널 '{(string.IsNullOrWhiteSpace(Name) ? "(이름 없음)" : Name.Trim())}'";

        int port = UsesPort ? NumberText.ParseInt(PortText, at, "포트", inputErrors) : 0;
        int? baudRate = IsSerial ? NumberText.ParseInt(BaudRateText, at, "통신 속도", inputErrors) : null;
        int timeout = NumberText.ParseInt(OfflineTimeoutText, at, "통신 두절 판정 시간", inputErrors);

        return new ChannelConfig(
            Id,
            Name.Trim(),
            Transport,
            Protocol,
            port,
            IsTcpClient ? RemoteHost.Trim() : null,
            IsSerial ? SerialPortName.Trim() : null,
            baudRate,
            timeout,
            IsEnabled);
    }
}
