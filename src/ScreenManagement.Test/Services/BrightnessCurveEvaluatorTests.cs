using FluentAssertions;
using FluentAssertions.Execution;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using Xunit;

namespace ScreenManagement.Test.Services;

public class BrightnessCurveEvaluatorTests
{
    [Fact]
    public void Evaluate_DefaultCurve_HitsAllControlPointsExactly()
    {
        var curve = BrightnessCurve.CreateDefault();

        using (new AssertionScope())
        {
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(0)).Should().Be(20);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(6)).Should().Be(25);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(8)).Should().Be(60);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(12)).Should().Be(85);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(17)).Should().Be(75);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(20)).Should().Be(45);
            BrightnessCurveEvaluator.Evaluate(curve, TimeSpan.FromHours(22)).Should().Be(25);
        }
    }

    [Fact]
    public void EvaluateExact_IsPeriodicAcrossMidnight()
    {
        var curve = BrightnessCurve.CreateDefault();

        double at0 = BrightnessCurveEvaluator.EvaluateExact(curve, 0);
        double at1440 = BrightnessCurveEvaluator.EvaluateExact(curve, 1440);
        double atMinus60 = BrightnessCurveEvaluator.EvaluateExact(curve, -60);
        double at2300 = BrightnessCurveEvaluator.EvaluateExact(curve, 23 * 60);
        double at2359 = BrightnessCurveEvaluator.EvaluateExact(curve, 23 * 60 + 59);

        at1440.Should().BeApproximately(at0, 1e-6);
        atMinus60.Should().BeApproximately(at2300, 1e-6);
        // 23:59 与 00:00 应平滑连续衔接
        Math.Abs(at2359 - at0).Should().BeLessThan(0.5);
    }

    [Fact]
    public void EvaluateExact_MonotoneCubicNeverOvershootsAdjacentControlPoints()
    {
        // 极端陡峭阶跃：从 10% 急升到 95% 再平台保持 95% 再急降回 10%
        var curve = new BrightnessCurve
        {
            Id = "steep",
            Name = "Steep",
            Points = new List<BrightnessCurvePoint>
            {
                new() { MinutesOfDay = 0, Brightness = 10 },
                new() { MinutesOfDay = 60, Brightness = 95 },
                new() { MinutesOfDay = 600, Brightness = 95 },
                new() { MinutesOfDay = 660, Brightness = 10 }
            }
        };

        var points = curve.GetNormalizedPoints();
        int n = points.Count;

        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            double start = points[i].MinutesOfDay;
            double length = next == 0 ? (points[0].MinutesOfDay + 1440 - start) : (points[next].MinutesOfDay - start);
            double minY = Math.Min(points[i].Brightness, points[next].Brightness);
            double maxY = Math.Max(points[i].Brightness, points[next].Brightness);

            for (int step = 0; step <= 20; step++)
            {
                double t = start + length * step / 20.0;
                double val = BrightnessCurveEvaluator.EvaluateExact(curve, t);
                val.Should().BeInRange(minY - 1e-6, maxY + 1e-6,
                    "monotone cubic interpolation must never overshoot between control points");
            }
        }
    }

    [Fact]
    public void EvaluateExact_HandlesEdgeCases_EmptySingleAndUnsortedPoints()
    {
        BrightnessCurveEvaluator.EvaluateExact((IReadOnlyList<BrightnessCurvePoint>?)null, 720)
            .Should().Be(50.0);

        BrightnessCurveEvaluator.EvaluateExact(new List<BrightnessCurvePoint>(), 720)
            .Should().Be(50.0);

        var single = new List<BrightnessCurvePoint> { new() { MinutesOfDay = 300, Brightness = 73 } };
        BrightnessCurveEvaluator.EvaluateExact(single, 0).Should().Be(73.0);
        BrightnessCurveEvaluator.EvaluateExact(single, 900).Should().Be(73.0);

        var unsorted = new List<BrightnessCurvePoint>
        {
            new() { MinutesOfDay = 720, Brightness = 80 },
            new() { MinutesOfDay = 0, Brightness = 20 }
        };
        BrightnessCurveEvaluator.EvaluateExact(unsorted, 0).Should().BeApproximately(20.0, 1e-6);
        BrightnessCurveEvaluator.EvaluateExact(unsorted, 720).Should().BeApproximately(80.0, 1e-6);
        BrightnessCurveEvaluator.EvaluateExact(unsorted, 360).Should().BeInRange(45.0, 55.0);
    }

    [Fact]
    public void SampleCurve_CoversFull24HoursAndClosesLoop()
    {
        var curve = BrightnessCurve.CreateDefault();
        var samples = BrightnessCurveEvaluator.SampleCurve(curve.Points, intervals: 144);

        samples.Should().HaveCount(145);
        samples[0].Minutes.Should().Be(0);
        samples[^1].Minutes.Should().Be(1440);
        samples[^1].Brightness.Should().BeApproximately(samples[0].Brightness, 1e-6);
    }
}
