using FireDetectionTemplate.Views.Controls;

namespace FireDetectionTemplate.Tests.Views.Controls;

public class HeaderBarLayoutTests
{
    [Theory]
    [InlineData(1300, 180, true)]  // 넉넉함
    [InlineData(1230, 180, true)]  // 딱 맞음
    [InlineData(1229, 180, false)] // 1 모자라면 날짜부터 숨김
    [InlineData(1000, 100, false)] // 그래도 모자라면 이름을 줄임
    [InlineData(980, 80, false)]
    [InlineData(979, 0, false)]    // 글자 조각만 남을 폭이면 이름을 숨김
    [InlineData(800, 0, false)]
    public void 폭이_모자라면_날짜_이름_순서로_양보한다(double available, double firstWidth, bool showDate)
        => Assert.Equal((firstWidth, showDate), HeaderBarLayout.Fit(available, first: 180, others: 900, optional: 150));

    [Fact]
    public void 원래_짧은_이름은_숨기지_않는다()
        => Assert.Equal((50, false), HeaderBarLayout.Fit(960, first: 50, others: 900, optional: 150));

    [Fact]
    public void 폭_제한이_없으면_모두_보인다()
        => Assert.Equal((180, true), HeaderBarLayout.Fit(double.PositiveInfinity, 180, 900, 150));
}