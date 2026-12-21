using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FireDetectionTemplate.Models.Display;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Display;
using FireDetectionTemplate.Tests.TestSupport;
using FireDetectionTemplate.ViewModels.Display;
using FireDetectionTemplate.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.Services.Display;

public sealed class DisplaySettingsServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly TempDirectory _files = new();
    private readonly string _dataDirectory;

    public DisplaySettingsServiceTests()
    {
        _dataDirectory = _files.Combine("Data");
    }

    public void Dispose()
    {
        _db.Dispose();
        _files.Dispose();
    }

    private DisplaySettingsService CreateService()
    {
        var service = new DisplaySettingsService(
            new MonitoringConfigRepository(_db.Factory), _dataDirectory, NullLogger<DisplaySettingsService>.Instance);
        service.Load();
        return service;
    }

    private string WritePng(string name, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)0x80);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        string path = _files.Combine(name);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static (int Width, int Height) ImageSize(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    [Fact]
    public void 저장된_값이_없으면_기본_이름과_로고_없음()
    {
        var service = CreateService();

        Assert.Equal(DisplaySettings.Default, service.Current);
        Assert.Null(service.LogoPath);
    }

    [Fact]
    public async Task 시스템_이름을_저장하면_다시_시작해도_유지된다()
    {
        var service = CreateService();
        int changed = 0;
        service.Changed += (_, _) => changed++;

        Assert.Null(await service.SaveSystemNameAsync("  1공장 화재 관제  "));

        Assert.Equal("1공장 화재 관제", service.Current.SystemName);
        Assert.Equal(1, changed);
        Assert.Equal("1공장 화재 관제", CreateService().Current.SystemName);
    }

    [Fact]
    public async Task 이름을_비우고_저장하면_기본_이름으로_돌아간다()
    {
        var service = CreateService();
        await service.SaveSystemNameAsync("임시 이름");

        Assert.Null(await service.SaveSystemNameAsync("   "));

        Assert.Equal(DisplaySettings.Default.SystemName, service.Current.SystemName);
        Assert.Equal(DisplaySettings.Default.SystemName, CreateService().Current.SystemName);
    }

    [Fact]
    public async Task 너무_긴_이름은_저장하지_않는다()
    {
        var service = CreateService();
        string tooLong = new('가', DisplaySettings.MaxSystemNameLength + 1);

        Assert.NotNull(await service.SaveSystemNameAsync(tooLong));
        Assert.Null(await service.SaveSystemNameAsync(new string('가', DisplaySettings.MaxSystemNameLength)));
        Assert.Equal(DisplaySettings.MaxSystemNameLength, CreateService().Current.SystemName.Length);
    }

    [Fact]
    public void DB를_직접_고친_잘못된_이름은_기본_이름으로_읽는다()
    {
        new MonitoringConfigRepository(_db.Factory).SetSetting(SettingKeys.DisplaySystemName, "줄\n바꿈");

        Assert.Equal(DisplaySettings.Default.SystemName, CreateService().Current.SystemName);
    }

    [Fact]
    public async Task 흰_바탕_설정이_저장된다()
    {
        var service = CreateService();

        await service.SetLogoOnWhiteAsync(true);

        Assert.True(service.Current.LogoOnWhite);
        Assert.True(CreateService().Current.LogoOnWhite);
    }

    [Fact]
    public async Task 로고를_가져오면_데이터_폴더에_PNG로_복사된다()
    {
        var service = CreateService();
        string source = WritePng("logo-source.png", 120, 40);
        int changed = 0;
        service.Changed += (_, _) => changed++;

        Assert.Null(await service.ImportLogoAsync(source));

        Assert.Equal(Path.Combine(_dataDirectory, DisplaySettingsService.LogoFileName), service.LogoPath);
        Assert.Equal((120, 40), ImageSize(service.LogoPath!));
        Assert.Equal(1, changed);

        File.Delete(source); // 원본을 지워도 로고는 남는다
        Assert.NotNull(CreateService().LogoPath);
    }

    [Fact]
    public async Task 큰_로고는_비율을_유지해_줄여서_저장한다()
    {
        var service = CreateService();

        Assert.Null(await service.ImportLogoAsync(WritePng("big.png", 1200, 400)));

        // 가로 800 제한 → 2/3 배 (800 x 267), 세로 160 제한 → 0.4배 (480 x 160): 더 작은 배율
        Assert.Equal((480, 160), ImageSize(service.LogoPath!));
    }

    [Fact]
    public async Task 이미지가_아닌_파일이면_거부하고_기존_로고를_유지한다()
    {
        var service = CreateService();
        await service.ImportLogoAsync(WritePng("good.png", 64, 32));
        string broken = _files.Combine("broken.png");
        File.WriteAllText(broken, "이미지 아님");
        int changed = 0;
        service.Changed += (_, _) => changed++;

        Assert.NotNull(await service.ImportLogoAsync(broken));

        Assert.Equal((64, 32), ImageSize(service.LogoPath!));
        Assert.Equal(0, changed);
        Assert.False(File.Exists(service.LogoPath + ".tmp"));
    }

    [Fact]
    public async Task 없는_파일이면_거부한다()
    {
        var service = CreateService();

        Assert.NotNull(await service.ImportLogoAsync(_files.Combine("없음.png")));
        Assert.Null(service.LogoPath);
    }

    [Fact]
    public async Task 로고를_지우면_로고_없음()
    {
        var service = CreateService();
        await service.ImportLogoAsync(WritePng("logo.png", 64, 32));
        int changed = 0;
        service.Changed += (_, _) => changed++;

        await service.RemoveLogoAsync();

        Assert.Null(service.LogoPath);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task 상단_바_표시는_가져온_로고와_이름을_바로_보여준다()
    {
        var service = CreateService();
        var brand = new BrandViewModel(service, NullLogger<BrandViewModel>.Instance);
        Assert.False(brand.HasLogo);
        Assert.Equal(DisplaySettings.Default.SystemName, brand.Name);

        await service.ImportLogoAsync(WritePng("logo.png", 90, 30));
        await service.SaveSystemNameAsync("2공장");
        await service.SetLogoOnWhiteAsync(true);

        Assert.True(brand.HasLogo);
        Assert.Equal(90, ((BitmapSource)brand.Logo!).PixelWidth);
        Assert.Equal("2공장", brand.Name);
        Assert.True(brand.LogoOnWhite);

        await service.ImportLogoAsync(WritePng("logo2.png", 60, 30)); // 같은 파일 이름으로 바꿔도 새 그림
        Assert.Equal(60, ((BitmapSource)brand.Logo!).PixelWidth);
    }

    [Fact]
    public void 로고_파일이_깨져_있으면_로고_없이_표시한다()
    {
        Directory.CreateDirectory(_dataDirectory);
        File.WriteAllText(Path.Combine(_dataDirectory, DisplaySettingsService.LogoFileName), "깨진 파일");

        var brand = new BrandViewModel(CreateService(), NullLogger<BrandViewModel>.Instance);

        Assert.False(brand.HasLogo);
    }

    [Theory]
    [InlineData(1000, 600, 400)]
    [InlineData(1000, 1200, 0)]
    public void 상단_바가_좁으면_로고와_이름_칸만_줄인다(double available, double others, double expected)
    {
        Assert.Equal(expected, HeaderBarLayout.FirstWidth(available, others));
        Assert.True(double.IsPositiveInfinity(HeaderBarLayout.FirstWidth(double.PositiveInfinity, others)));
    }

    [Theory]
    [InlineData(".png", 1000, true)]
    [InlineData(".JPG", 1000, true)]
    [InlineData(".jpeg", 1000, true)]
    [InlineData(".bmp", 1000, true)]
    [InlineData(".gif", 1000, false)]
    [InlineData(".svg", 1000, false)]
    [InlineData(".png", DisplayRules.MaxLogoBytes, true)]
    [InlineData(".png", DisplayRules.MaxLogoBytes + 1, false)]
    [InlineData(".png", 0, false)]
    public void 로고_파일_형식과_크기를_검사한다(string extension, long length, bool allowed)
    {
        Assert.Equal(allowed, DisplayRules.CheckLogoFile(extension, length) == null);
    }

    [Theory]
    [InlineData(100, 32, 1.0)]
    [InlineData(800, 160, 1.0)]
    [InlineData(320, 320, 0.5)]
    [InlineData(1600, 100, 0.5)]
    public void 저장_배율은_가로세로_제한_중_작은_쪽을_따른다(int width, int height, double expected)
    {
        Assert.Equal(expected, DisplayRules.LogoScale(width, height), 6);
    }
}
