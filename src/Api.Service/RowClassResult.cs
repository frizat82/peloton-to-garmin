using Api.Contract;
using Common.Dto.Peloton;

namespace Api.Service;

/// <summary>One finished rowing class: its plan and what the user rowed, second by second.</summary>
public class RowClassResult
{
	/// <summary>Getting up to speed at the start of a section doesn't count as missing the target.</summary>
	private const int SettleSeconds = 5;

	/// <summary>How far before the class and after its intro to look for the start of the workout.</summary>
	private const int SearchSeconds = 60;

	/// <summary>Correlation with the plan, from 0 to 1, below which the user didn't follow it closely enough to line up.</summary>
	private const double MinMatch = 0.3;

	/// <summary>How much better than the usual start another one must match.</summary>
	private const double MinGain = 0.05;

	private readonly RideTargetMetricsData _targets;
	private readonly double?[] _paces;
	private readonly int _classOffset;

	private RowClassResult(RideTargetMetricsData targets, double?[] paces, int classOffset, int introSeconds)
	{
		_targets = targets;
		_paces = paces;
		_classOffset = classOffset;
		SecondsBehind = introSeconds - classOffset;
	}

	/// <summary>How much later the class ran than when the workout starts right after the intro, as the live targets assume.</summary>
	public int SecondsBehind { get; }

	/// <summary>Null when the class has no rowing targets or no pace was recorded.</summary>
	public static RowClassResult? Create(RideTargetMetricsData? targets, WorkoutSamples? samples)
	{
		// Peloton gives the split in decimal minutes per 500m.
		var paces = Values(samples, "split_pace")?.Select(v => v > 0 ? Math.Round(v.Value * 60) : (double?)null).ToArray();
		var plan = RowClassPlan.Build(targets, null);
		if (paces is null || plan.Count == 0 || !paces.Any(p => p is not null))
			return null;

		return new RowClassResult(targets!, paces, FindClassOffset(targets!, plan, Values(samples, "stroke_rate"), paces), plan[0].Start);
	}

	/// <summary>Efforts with a target pace at the given level, easiest first.</summary>
	public List<RowEffortReport> ReportAt(string? paceLevel)
	{
		return RowClassPlan.Build(_targets, paceLevel)
			.Where(s => s.OnRower && s.Effort is not null && s.FastPaceSeconds is not null)
			.GroupBy(s => (s.Effort, s.FastPaceSeconds, s.SlowPaceSeconds))
			.Select(g => (g.Key, Rowed: g.SelectMany(s => Rowed(_paces, s, _classOffset)).Order().ToList()))
			.Where(g => g.Rowed.Count > 0)
			.OrderByDescending(g => g.Key.FastPaceSeconds)
			.Select(g => new RowEffortReport
			{
				Effort = g.Key.Effort!,
				FastPaceSeconds = g.Key.FastPaceSeconds,
				SlowPaceSeconds = g.Key.SlowPaceSeconds,
				MedianPaceSeconds = (int)g.Rowed[g.Rowed.Count / 2],
				TooFastSeconds = g.Rowed.Count(p => p < g.Key.FastPaceSeconds),
				TooSlowSeconds = g.Rowed.Count(p => p > g.Key.SlowPaceSeconds),
				InRangeSeconds = g.Rowed.Count(p => p >= g.Key.FastPaceSeconds && !(p > g.Key.SlowPaceSeconds)),
			})
			.ToList();
	}

	/// <summary>
	/// The class second at which the workout starts. Most start at the plan's first section, after the class intro, and
	/// some with the class itself, but buffering or a slow start can put it anywhere around those. So this looks for the
	/// start where the stroke rate and pace rise and fall with the plan. How fast the user rowed has no say, only when
	/// they sped up and slowed down, because the pace is what is being judged.
	/// </summary>
	private static int FindClassOffset(RideTargetMetricsData targets, List<RowTargetSegmentDto> plan, double?[]? strokeRates, double?[] paces)
	{
		var afterIntro = plan[0].Start;
		var usual = StrokeRateFit(0) > StrokeRateFit(afterIntro) ? 0 : afterIntro;

		// Which level doesn't matter: harder efforts are faster at every level.
		var pacedPlan = RowClassPlan.Build(targets, RowClassPlan.LevelSlug(5));
		var best = Enumerable.Range(-SearchSeconds, afterIntro + 2 * SearchSeconds + 1)
			.Select(offset => (Offset: offset, Match: Match(offset)))
			.OrderByDescending(c => c.Match)
			.ThenBy(c => Math.Abs(c.Offset - usual))
			.First();
		return best.Match >= MinMatch && best.Match - Match(usual) >= MinGain ? best.Offset : usual;

		int StrokeRateFit(int offset) => strokeRates is null
			? 0
			: plan.Where(s => s.OnRower).Sum(s => Rowed(strokeRates, s, offset).Count(r => r >= s.StrokeRateLower && r <= s.StrokeRateUpper));

		double Match(int offset) =>
			(Correlation(strokeRates, s => (s.StrokeRateLower + s.StrokeRateUpper) / 2.0, r => r, offset)
			+ Correlation(paces, s => 1.0 / s.FastPaceSeconds, p => 1 / p, offset)) / 2;

		double Correlation(double?[]? values, Func<RowTargetSegmentDto, double?> planned, Func<double, double> rowed, int offset)
		{
			if (values is null) return 0;

			double n = 0, sumX = 0, sumY = 0, sumXX = 0, sumYY = 0, sumXY = 0;
			foreach (var section in pacedPlan.Where(s => s.OnRower))
			{
				if (planned(section) is not { } x) continue;
				foreach (var y in Rowed(values, section, offset).Select(rowed))
				{
					n++;
					sumX += x;
					sumY += y;
					sumXX += x * x;
					sumYY += y * y;
					sumXY += x * y;
				}
			}

			// Tiny differences are rounding: a class or a rower without any changes can't be lined up.
			var spreadX = sumXX - sumX * sumX / n;
			var spreadY = sumYY - sumY * sumY / n;
			return n == 0 || spreadX <= 1e-9 * sumXX || spreadY <= 1e-9 * sumYY ? 0 : (sumXY - sumX * sumY / n) / Math.Sqrt(spreadX * spreadY);
		}
	}

	private static IEnumerable<double> Rowed(double?[] values, RowTargetSegmentDto section, int classOffset)
	{
		var end = Math.Min(section.End - classOffset, values.Length);
		for (var i = Math.Max(0, section.Start - classOffset + SettleSeconds); i < end; i++)
			if (values[i] is > 0 and var value)
				yield return value;
	}

	private static double?[]? Values(WorkoutSamples? samples, string slug) => samples?.Metrics?.FirstOrDefault(m => m.Slug == slug)?.Values;
}
