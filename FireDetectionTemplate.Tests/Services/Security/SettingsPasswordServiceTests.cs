using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Security;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.Services.Security;

public sealed class SettingsPasswordServiceTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly MonitoringConfigRepository _repository;
    private readonly SettingsPasswordService _service;

    public SettingsPasswordServiceTests()
    {
        _repository = new MonitoringConfigRepository(_database.Factory);
        _service = new SettingsPasswordService(_repository, NullLogger<SettingsPasswordService>.Instance);
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public void 초기_비밀번호로_인증된다()
    {
        Assert.True(_service.Verify(SettingsPasswordService.InitialPassword));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData("00000")]
    public void 틀린_비밀번호는_거부한다(string password)
    {
        Assert.False(_service.Verify(password));
    }

    [Fact]
    public void 바꾸면_새_비밀번호만_인증되고_해시로_저장된다()
    {
        Assert.Null(_service.TryChange("0000", "fire-1234", "fire-1234"));

        Assert.True(_service.Verify("fire-1234"));
        Assert.False(_service.Verify("0000"));

        string? stored = _repository.GetSetting(SettingKeys.SettingsPasswordHash);
        Assert.NotNull(stored);
        Assert.DoesNotContain("fire-1234", stored);
    }

    [Fact]
    public void 현재_비밀번호가_틀리면_바꾸지_않는다()
    {
        Assert.Contains("현재 비밀번호", _service.TryChange("9999", "abcd", "abcd"));
        Assert.True(_service.Verify("0000"));
    }

    [Fact]
    public void 새_비밀번호가_짧으면_바꾸지_않는다()
    {
        Assert.Contains("4자 이상", _service.TryChange("0000", "abc", "abc"));
        Assert.True(_service.Verify("0000"));
    }

    [Fact]
    public void 확인_입력이_다르면_바꾸지_않는다()
    {
        Assert.Contains("확인 입력", _service.TryChange("0000", "abcd", "abce"));
        Assert.True(_service.Verify("0000"));
    }
}
