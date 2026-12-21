using FireDetectionTemplate.Models.History;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 온도 추이 그래프의 좌표·눈금 계산입니다 (그리기와 분리해 시험할 수 있게 함).
/// </summary>
/// <param name="Left">그림 영역 왼쪽</param>
/// <param name="Top">그림 영역 위쪽</param>
public readonly record struct TrendChartScale(double Left, double Top, double Width, double Height, DateTime From, DateTime To, double Min, double Max)
{
    private static readonly TimeSpan[] TimeSteps =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12),
        TimeSpan.FromDays(1), TimeSpan.FromDays(2), TimeSpan.FromDays(5), TimeSpan.FromDays(10), TimeSpan.FromDays(30),
        TimeSpan.FromDays(90), TimeSpan.FromDays(365),
    ];

    public double X(DateTime time) => Left + (time - From).TotalSeconds / (To - From).TotalSeconds * Width;

    public double Y(double value) => Top + (Max - value) / (Max - Min) * Height;

    public DateTime TimeAt(double x) => From + (To - From) * Math.Clamp((x - Left) / Width, 0, 1);

    /// <summary>값과 기준선이 모두 들어가는 온도 범위와 눈금 간격 (위아래에 여유를 둠)</summary>
    public static (double Min, double Max, double Step) ValueRange(IEnumerable<double> values, int maxTicks = 8)
    {
        double low = double.MaxValue, high = double.MinValue;
        foreach (double v in values)
        {
            low = Math.Min(low, v);
            high = Math.Max(high, v);
        }
        if (low > high) (low, high) = (0, 10);

        double step = NiceStep((high - low + 2) / maxTicks);
        double min = Math.Floor((low - 1) / step) * step;
        double max = Math.Ceiling((high + 1) / step) * step;
        return (min, max, step);
    }

    /// <summary>1, 2, 5, 10, 20, 50 … 중 <paramref name="rough"/> 이상인 가장 작은 값 (1보다 작아지지 않음)</summary>
    private static double NiceStep(double rough)
    {
        double power = 1;
        while (true)
        {
            foreach (double m in (ReadOnlySpan<double>)[1, 2, 5])
            {
                if (m * power >= rough) return m * power;
            }
            power *= 10;
        }
    }

    /// <summary>가로 눈금 시각. 분·시는 자정부터 나눠떨어지는 시각, 하루 이상은 자정에 맞춥니다.</summary>
    public static (IReadOnlyList<DateTime> Ticks, TimeSpan Step) TimeTicks(DateTime from, DateTime to, int maxTicks)
    {
        var range = to - from;
        var step = TimeSteps[^1];
        foreach (var candidate in TimeSteps)
        {
            if (range / candidate <= Math.Max(maxTicks, 1))
            {
                step = candidate;
                break;
            }
        }

        var ticks = new List<DateTime>();
        var tick = from.Date;
        while (tick < from) tick += step;
        for (; tick <= to; tick += step) ticks.Add(tick);
        return (ticks, step);
    }

    /// <summary>
    /// 이어서 그릴 구간 (시작 인덱스, 개수). 값이 없거나 기록이 빈 곳에서 끊습니다.
    /// </summary>
    public static IEnumerable<(int Start, int Count)> Segments(IReadOnlyList<TrendPoint> points, TimeSpan bucket, Func<TrendPoint, double?> value)
    {
        var maxGap = bucket * 1.5;
        int start = -1;
        for (int i = 0; i < points.Count; i++)
        {
            bool has = value(points[i]) != null;
            if (start >= 0 && (!has || points[i].Time - points[i - 1].Time > maxGap))
            {
                yield return (start, i - start);
                start = -1;
            }
            if (has && start < 0) start = i;
        }
        if (start >= 0) yield return (start, points.Count - start);
    }

    /// <summary>시각이 가장 가까운 항목의 인덱스 (비어 있으면 -1). <paramref name="time"/>은 시간순이어야 합니다.</summary>
    public static int Nearest<T>(IReadOnlyList<T> items, Func<T, DateTime> time, DateTime at)
    {
        if (items.Count == 0) return -1;

        int low = 0, high = items.Count - 1;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (time(items[mid]) < at) low = mid + 1;
            else high = mid;
        }
        return low > 0 && at - time(items[low - 1]) <= (time(items[low]) - at).Duration() ? low - 1 : low;
    }
}
