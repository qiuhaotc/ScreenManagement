using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Services;

/// <summary>
/// 24 小时周期性单调保形三次插值（Periodic PCHIP / Fritsch-Carlson）亮度曲线求值器。
/// 保证全天跨午夜平滑过渡且严格不产生超调（永远落在相邻控制点亮度区间内）。
/// </summary>
public static class BrightnessCurveEvaluator
{
    public const double MinutesPerDay = 1440.0;

    /// <summary>计算指定时刻的整数目标亮度（0–100）</summary>
    public static int Evaluate(BrightnessCurve? curve, TimeSpan timeOfDay)
    {
        double exact = EvaluateExact(curve, timeOfDay.TotalMinutes);
        return Math.Clamp((int)Math.Round(exact, MidpointRounding.AwayFromZero), 0, 100);
    }

    /// <summary>计算指定分钟数的精确亮度值（0.0–100.0），供曲线绘制与测试使用</summary>
    public static double EvaluateExact(BrightnessCurve? curve, double minutesOfDay)
    {
        var points = curve?.GetNormalizedPoints();
        return EvaluateExact(points, minutesOfDay);
    }

    /// <summary>使用已规范化的控制点集合计算指定时刻的精确亮度值（0.0–100.0）</summary>
    public static double EvaluateExact(IReadOnlyList<BrightnessCurvePoint>? points, double minutesOfDay)
    {
        if (points == null || points.Count == 0)
            return 50.0;

        if (points.Count == 1)
            return Math.Clamp(points[0].Brightness, 0, 100);

        // 确保按时间去重并升序排列
        var sorted = NormalizePoints(points);
        int n = sorted.Count;
        if (n == 1)
            return sorted[0].Brightness;

        // 周期取模到 [0, 1440)
        double t = ((minutesOfDay % MinutesPerDay) + MinutesPerDay) % MinutesPerDay;

        // 计算每段间距 h[k] 和割线斜率 delta[k]（首尾循环）
        var h = new double[n];
        var delta = new double[n];
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            double dt = next == 0
                ? (sorted[0].MinutesOfDay + MinutesPerDay - sorted[i].MinutesOfDay)
                : (sorted[next].MinutesOfDay - sorted[i].MinutesOfDay);
            h[i] = dt;
            delta[i] = (sorted[next].Brightness - sorted[i].Brightness) / dt;
        }

        // 计算每个控制点的单调保形切线斜率 m[k]（Brodlie 加权调和平均）
        var m = new double[n];
        for (int i = 0; i < n; i++)
        {
            int prev = (i - 1 + n) % n;
            double dPrev = delta[prev];
            double dNext = delta[i];

            if (dPrev * dNext <= 0.0)
            {
                // 局部极值点或平段：斜率置零，杜绝过冲
                m[i] = 0.0;
            }
            else
            {
                double w1 = 2.0 * h[i] + h[prev];
                double w2 = h[i] + 2.0 * h[prev];
                m[i] = (w1 + w2) / (w1 / dPrev + w2 / dNext);
            }
        }

        // 定位 t 所在周期段
        int seg;
        double localDt;
        if (t < sorted[0].MinutesOfDay)
        {
            seg = n - 1;
            localDt = t + MinutesPerDay - sorted[seg].MinutesOfDay;
        }
        else if (t >= sorted[n - 1].MinutesOfDay)
        {
            seg = n - 1;
            localDt = t - sorted[seg].MinutesOfDay;
        }
        else
        {
            seg = 0;
            for (int i = 0; i < n - 1; i++)
            {
                if (t >= sorted[i].MinutesOfDay && t < sorted[i + 1].MinutesOfDay)
                {
                    seg = i;
                    break;
                }
            }
            localDt = t - sorted[seg].MinutesOfDay;
        }

        int segNext = (seg + 1) % n;
        double segLen = h[seg];
        double s = Math.Clamp(localDt / segLen, 0.0, 1.0);
        double s2 = s * s;
        double s3 = s2 * s;

        double y0 = sorted[seg].Brightness;
        double y1 = sorted[segNext].Brightness;
        double h00 = 2.0 * s3 - 3.0 * s2 + 1.0;
        double h10 = s3 - 2.0 * s2 + s;
        double h01 = -2.0 * s3 + 3.0 * s2;
        double h11 = s3 - s2;

        double value = h00 * y0 + h10 * segLen * m[seg] + h01 * y1 + h11 * segLen * m[segNext];
        return Math.Clamp(value, 0.0, 100.0);
    }

    /// <summary>在 00:00–24:00 范围内等距采样，供画布渲染平滑曲线</summary>
    public static IReadOnlyList<(double Minutes, double Brightness)> SampleCurve(
        IReadOnlyList<BrightnessCurvePoint>? points,
        int intervals = 288)
    {
        if (intervals < 24)
            intervals = 24;

        var result = new List<(double, double)>(intervals + 1);
        double step = MinutesPerDay / intervals;
        for (int i = 0; i <= intervals; i++)
        {
            double minute = i * step;
            double brightness = EvaluateExact(points, minute);
            result.Add((minute, brightness));
        }

        return result;
    }

    private static List<BrightnessCurvePoint> NormalizePoints(IReadOnlyList<BrightnessCurvePoint> points)
    {
        var map = new SortedDictionary<int, int>();
        foreach (var p in points)
        {
            int mins = Math.Clamp(p.MinutesOfDay, 0, 1439);
            int val = Math.Clamp(p.Brightness, 0, 100);
            map[mins] = val;
        }

        return map.Select(kv => new BrightnessCurvePoint
        {
            MinutesOfDay = kv.Key,
            Brightness = kv.Value
        }).ToList();
    }
}
