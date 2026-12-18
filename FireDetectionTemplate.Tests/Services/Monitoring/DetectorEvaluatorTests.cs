using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Monitoring;

namespace FireDetectionTemplate.Tests.Services.Monitoring;

/// <summary>기본 임계치: 고온 60℃, 주의 45℃, 편차 10℃</summary>
public class DetectorEvaluatorTests
{
    private static readonly ThresholdSettings Thresholds = ThresholdSettings.Default;
    private static readonly Evaluation Unknown = default;
    private static readonly Evaluation Normal = new(DetectorStatus.Normal, DetectorCause.None);

    private readonly DetectorEvaluator _evaluator = new();

    private Evaluation Eval(ReportedCondition condition, double? temperature, Evaluation? previous = null, double? average = null)
        => _evaluator.Evaluate(condition, temperature, previous ?? Normal, Thresholds, average);

    [Fact]
    public void 정상_온도는_정상()
    {
        Assert.Equal(Normal, Eval(ReportedCondition.Normal, 25.0));
    }

    [Fact]
    public void 연기_감지는_화재()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Alarm, DetectorCause.Smoke), Eval(ReportedCondition.SmokeDetected, 25.0));
    }

    [Fact]
    public void 가스_감지는_화재()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Alarm, DetectorCause.Gas), Eval(ReportedCondition.GasDetected, 25.0));
    }

    [Fact]
    public void 연기와_고온이_함께면_원인을_둘_다_남긴다()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Alarm, DetectorCause.Smoke | DetectorCause.HighTemperature),
            Eval(ReportedCondition.SmokeDetected, 65.0));
    }

    [Fact]
    public void 고온_화재_온도와_정확히_같으면_화재()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Alarm, DetectorCause.HighTemperature), Eval(ReportedCondition.Normal, 60.0));
    }

    [Fact]
    public void 고온_화재_온도_바로_아래는_주의()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Warning, DetectorCause.WarningTemperature), Eval(ReportedCondition.Normal, 59.9));
    }

    [Theory]
    [InlineData(59.0, DetectorStatus.Alarm)]
    [InlineData(58.9, DetectorStatus.Warning)]
    public void 고온_화재는_기준보다_1도_아래로_내려가야_해제된다(double temperature, DetectorStatus expected)
    {
        var previous = new Evaluation(DetectorStatus.Alarm, DetectorCause.HighTemperature);

        Assert.Equal(expected, Eval(ReportedCondition.Normal, temperature, previous).Status);
    }

    [Fact]
    public void 연기로만_화재였으면_온도_해제_여유를_적용하지_않는다()
    {
        var previous = new Evaluation(DetectorStatus.Alarm, DetectorCause.Smoke);

        Assert.Equal(DetectorStatus.Warning, Eval(ReportedCondition.Normal, 59.5, previous).Status);
    }

    [Theory]
    [InlineData(45.0, DetectorStatus.Warning)]
    [InlineData(44.9, DetectorStatus.Normal)]
    public void 주의_온도와_정확히_같으면_주의(double temperature, DetectorStatus expected)
    {
        Assert.Equal(expected, Eval(ReportedCondition.Normal, temperature).Status);
    }

    [Theory]
    [InlineData(44.0, DetectorStatus.Warning)]
    [InlineData(43.9, DetectorStatus.Normal)]
    public void 주의_온도는_기준보다_1도_아래로_내려가야_해제된다(double temperature, DetectorStatus expected)
    {
        var previous = new Evaluation(DetectorStatus.Warning, DetectorCause.WarningTemperature);

        Assert.Equal(expected, Eval(ReportedCondition.Normal, temperature, previous).Status);
    }

    [Theory]
    [InlineData(35.0, DetectorStatus.Warning)]
    [InlineData(34.9, DetectorStatus.Normal)]
    public void 구역_평균보다_편차_기준_이상_높으면_주의(double temperature, DetectorStatus expected)
    {
        var result = Eval(ReportedCondition.Normal, temperature, average: 25.0);

        Assert.Equal(expected, result.Status);
        if (expected == DetectorStatus.Warning) Assert.Equal(DetectorCause.DeltaTemperature, result.Cause);
    }

    [Theory]
    [InlineData(34.0, DetectorStatus.Warning)]
    [InlineData(33.9, DetectorStatus.Normal)]
    public void 편차_주의도_1도_여유를_두고_해제된다(double temperature, DetectorStatus expected)
    {
        var previous = new Evaluation(DetectorStatus.Warning, DetectorCause.DeltaTemperature);

        Assert.Equal(expected, Eval(ReportedCondition.Normal, temperature, previous, average: 25.0).Status);
    }

    [Fact]
    public void 구역_평균이_없으면_편차_판정을_하지_않는다()
    {
        Assert.Equal(Normal, Eval(ReportedCondition.Normal, 40.0, average: null));
    }

    [Fact]
    public void 편차와_주의_온도가_함께면_원인을_둘_다_남긴다()
    {
        Assert.Equal(new Evaluation(DetectorStatus.Warning, DetectorCause.DeltaTemperature | DetectorCause.WarningTemperature),
            Eval(ReportedCondition.Normal, 50.0, average: 25.0));
    }

    [Fact]
    public void 감지기_두절과_고장()
    {
        Assert.Equal(DetectorStatus.Offline, Eval(ReportedCondition.Offline, null).Status);
        Assert.Equal(DetectorStatus.Fault, Eval(ReportedCondition.Fault, null).Status);
    }

    [Fact]
    public void 리셋중이면_직전_상태를_유지한다()
    {
        var alarm = new Evaluation(DetectorStatus.Alarm, DetectorCause.Smoke);

        Assert.Equal(alarm, Eval(ReportedCondition.Transient, null, alarm));
        Assert.Equal(Normal, Eval(ReportedCondition.Transient, null, Normal));
        Assert.Equal(Unknown, Eval(ReportedCondition.Transient, null, Unknown));
    }

    [Fact]
    public void 온도가_없는_정상_값은_정상()
    {
        Assert.Equal(Normal, Eval(ReportedCondition.Normal, null, average: 25.0));
    }

    [Fact]
    public void 바뀐_임계치를_그대로_쓴다()
    {
        var thresholds = new ThresholdSettings(70, 55, 20);

        Assert.Equal(DetectorStatus.Warning, _evaluator.Evaluate(ReportedCondition.Normal, 65.0, Normal, thresholds, null).Status);
        Assert.Equal(DetectorStatus.Normal, _evaluator.Evaluate(ReportedCondition.Normal, 50.0, Normal, thresholds, null).Status);
    }
}
