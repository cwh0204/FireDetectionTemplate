using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Services.Display;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.Display;

/// <summary>
/// 상단 바의 로고와 시스템 이름입니다. 상단 바와 설정 화면 미리보기가 같은 인스턴스를 씁니다.
/// </summary>
public sealed partial class BrandViewModel : ObservableObject
{
    private readonly IDisplaySettingsService _display;
    private readonly ILogger<BrandViewModel> _logger;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    private ImageSource? _logo;

    [ObservableProperty]
    private bool _logoOnWhite;

    public BrandViewModel(IDisplaySettingsService display, ILogger<BrandViewModel> logger)
    {
        _display = display;
        _logger = logger;
        _display.Changed += (_, _) => Refresh();
        Refresh();
    }

    public bool HasLogo => Logo != null;

    private void Refresh()
    {
        var current = _display.Current;
        Name = current.SystemName;
        LogoOnWhite = current.LogoOnWhite;
        Logo = LoadLogo(_display.LogoPath);
    }

    /// <summary>파일을 잠그지 않도록 메모리로 읽습니다. 깨진 파일이면 로고 없이 표시합니다.</summary>
    private ImageSource? LoadLogo(string? path)
    {
        if (path == null) return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            // StreamSource에는 IgnoreImageCache를 주지 않는다 (WPF가 캐시 키 null로 ArgumentNullException을 냄).
            // 메모리 스트림이라 캐시에 남지 않아 로고를 바꿔도 새 그림이 보인다.
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "로고 파일을 읽지 못해 로고 없이 표시합니다 ({Path})", path);
            return null;
        }
    }
}
