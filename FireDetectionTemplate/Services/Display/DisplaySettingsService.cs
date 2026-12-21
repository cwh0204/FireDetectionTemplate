using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FireDetectionTemplate.Models.Display;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Display;

/// <summary>
/// 상단 바의 시스템 이름과 회사 로고를 읽고 씁니다. 설정 화면의 [저장]과 따로, 바꾸는 즉시 저장합니다.
/// </summary>
public interface IDisplaySettingsService
{
    DisplaySettings Current { get; }

    /// <summary>저장된 로고 파일 경로. 로고가 없으면 null</summary>
    string? LogoPath { get; }

    /// <summary>이름·로고·흰 바탕 중 하나라도 바뀌면 발생합니다 (호출한 스레드에서).</summary>
    event EventHandler? Changed;

    void Load();

    /// <returns>저장하지 못한 이유. 저장했으면 null</returns>
    Task<string?> SaveSystemNameAsync(string name);

    Task SetLogoOnWhiteAsync(bool value);

    /// <summary>이미지를 PNG로 바꿔 데이터 폴더에 복사합니다. 실패하면 기존 로고는 그대로입니다.</summary>
    /// <returns>가져오지 못한 이유. 가져왔으면 null</returns>
    Task<string?> ImportLogoAsync(string sourcePath);

    Task RemoveLogoAsync();
}

public sealed class DisplaySettingsService : IDisplaySettingsService
{
    public const string LogoFileName = "logo.png";

    private readonly MonitoringConfigRepository _repository;
    private readonly ILogger<DisplaySettingsService> _logger;
    private readonly string _logoPath;
    private readonly string _dataDirectory;
    private volatile DisplaySettings _current = DisplaySettings.Default;

    public DisplaySettingsService(MonitoringConfigRepository repository, string dataDirectory, ILogger<DisplaySettingsService> logger)
    {
        _repository = repository;
        _dataDirectory = dataDirectory;
        _logoPath = Path.Combine(dataDirectory, LogoFileName);
        _logger = logger;
    }

    public DisplaySettings Current => _current;

    public string? LogoPath => File.Exists(_logoPath) ? _logoPath : null;

    public event EventHandler? Changed;

    public void Load()
    {
        var values = _repository.GetSettings();
        string name = values.GetValueOrDefault(SettingKeys.DisplaySystemName, string.Empty).Trim();
        if (DisplayRules.CheckSystemName(name) != null)
        {
            _logger.LogWarning("저장된 시스템 이름이 규칙에 맞지 않아 기본 이름을 씁니다: {Name}", name);
            name = string.Empty;
        }

        bool onWhite = values.GetValueOrDefault(SettingKeys.DisplayLogoOnWhite) == "1";
        _current = new DisplaySettings(name.Length == 0 ? DisplaySettings.Default.SystemName : name, onWhite);
        _logger.LogInformation("화면 표시: 이름 {Name}, 로고 {Logo}, 흰 바탕 {OnWhite}",
            _current.SystemName, LogoPath ?? "없음", onWhite);
    }

    public async Task<string?> SaveSystemNameAsync(string name)
    {
        name = (name ?? string.Empty).Trim();
        if (DisplayRules.CheckSystemName(name) is { } error) return error;

        // 비우면 기본 이름 (빈 값으로 저장해 템플릿 기본 이름이 바뀌어도 따라가게)
        await Task.Run(() => _repository.SetSetting(SettingKeys.DisplaySystemName, name));
        _current = _current with { SystemName = name.Length == 0 ? DisplaySettings.Default.SystemName : name };
        _logger.LogInformation("시스템 이름 변경: {Name}", _current.SystemName);
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task SetLogoOnWhiteAsync(bool value)
    {
        if (_current.LogoOnWhite == value) return;

        await Task.Run(() => _repository.SetSetting(SettingKeys.DisplayLogoOnWhite, value ? "1" : "0"));
        _current = _current with { LogoOnWhite = value };
        _logger.LogInformation("로고 흰 바탕: {OnWhite}", value);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string?> ImportLogoAsync(string sourcePath)
    {
        string? error = await Task.Run(() => Import(sourcePath));
        if (error != null)
        {
            _logger.LogWarning("로고를 가져오지 못했습니다 ({Path}): {Error}", sourcePath, error);
            return error;
        }

        _logger.LogInformation("로고 변경: {Path}", sourcePath);
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task RemoveLogoAsync()
    {
        await Task.Run(() => File.Delete(_logoPath));
        _logger.LogInformation("로고 삭제");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string? Import(string sourcePath)
    {
        var file = new FileInfo(sourcePath);
        if (!file.Exists) return "파일을 찾을 수 없습니다.";
        if (DisplayRules.CheckLogoFile(file.Extension, file.Length) is { } error) return error;

        BitmapSource image;
        try
        {
            using var stream = file.OpenRead();
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            image = decoder.Frames[0];
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "로고 이미지 해석 실패");
            return "이미지를 열 수 없습니다. 다른 파일을 골라 주세요.";
        }

        // 상단 바는 32px이므로 고해상도 화면까지 충분한 크기로 줄여 저장
        double scale = DisplayRules.LogoScale(image.PixelWidth, image.PixelHeight);
        if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        Directory.CreateDirectory(_dataDirectory);
        string temp = _logoPath + ".tmp";
        using (var output = File.Create(temp))
        {
            encoder.Save(output);
        }

        File.Move(temp, _logoPath, overwrite: true);
        return null;
    }
}

/// <summary>
/// 화면 표시 입력 검사 (파일·DB 없이 확인할 수 있게 분리).
/// </summary>
public static class DisplayRules
{
    public const long MaxLogoBytes = 2 * 1024 * 1024;

    /// <summary>저장하는 로고 최대 크기 (px). 넘으면 비율을 유지해 줄입니다.</summary>
    public const int MaxLogoHeight = 160;
    public const int MaxLogoWidth = 800;

    private static readonly string[] s_extensions = [".png", ".jpg", ".jpeg", ".bmp"];

    /// <returns>쓸 수 없는 이유. 빈 이름(기본 이름으로 되돌림)은 허용</returns>
    public static string? CheckSystemName(string name)
    {
        if (name.Length > DisplaySettings.MaxSystemNameLength)
            return $"시스템 이름은 {DisplaySettings.MaxSystemNameLength}자 이하로 입력하세요.";
        if (name.Any(char.IsControl))
            return "시스템 이름에 줄바꿈이나 제어 문자는 쓸 수 없습니다.";
        return null;
    }

    public static string? CheckLogoFile(string extension, long length)
    {
        if (!s_extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return "PNG, JPG, BMP 파일만 쓸 수 있습니다.";
        if (length > MaxLogoBytes)
            return "2MB 이하 파일만 쓸 수 있습니다.";
        if (length == 0)
            return "빈 파일입니다.";
        return null;
    }

    /// <returns>저장할 때 곱할 배율 (1이면 그대로)</returns>
    public static double LogoScale(int width, int height)
    {
        if (width <= 0 || height <= 0) return 1;
        return Math.Min(1, Math.Min(MaxLogoHeight / (double)height, MaxLogoWidth / (double)width));
    }
}
