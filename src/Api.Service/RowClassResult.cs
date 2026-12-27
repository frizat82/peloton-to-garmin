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

	/// <summary>Sections the user must have rowed in: with fewer, a single sprint could pass for following the plan.</summary>
	private const int MinSections = 4;

	private readonly RideTargetMetricsData _targets;
	private readonly double?[] _paces;
	private readonly int _classOffset;

	private RowClassResult(RideTargetMetricsData targets, double?[] paces, int classOffset, int? secondsBehind)
	{
		_targets = targets;
		_paces = paces;
		_classOffset = classOffset;
		SecondsBehind = secondsBehind;
	}

	/// <summary>
	/// How much later the class ran than when the workout starts right after the intro, as the live targets assume.
	/// Null when the rowing didn't follow the plan closely enough to tell.
	/// </summary>
	public int? SecondsBehind { get; }

	/// <summary>Null when the class has no rowing targets or no pace was recorded.</summary>
	public static RowClassResult? Create(RideTargetMetricsData? targets, WorkoutSamples? samples)
	{
		// Peloton gives the split in decimal minutes per 500m.
		var paces = Values(samples, "split_pace")?.Select(v => v > 0 ? Math.Round(v.Value * 60) : (double?)null).ToArray();
		// Which level doesn't matter for lining up: harder efforts are faster at every level.
		var plan = RowClassPlan.Build(targets, RowClassPlan.LevelSlug(5));
		if (paces is null || plan.Count == 0 || !paces.Any(p => p is not null))
			return null;

		var (offset, matched) = FindClassOffset(plan, Values(samples, "stroke_rate"), paces);
		return new RowClassResult(targets!, paces, offset, matched ? plan[0].Start - offset : null);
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
	private static (int Offset, bool Matched) FindClassOffset(List<RowTargetSegmentDto> plan, double?[]? strokeRates, double?[] paces)
	{
		var afterIntro = plan[0].Start;
		var usual = StrokeRateFit(0) > StrokeRateFit(afterIntro) ? 0 : afterIntro;

		var best = Enumerable.Range(-SearchSeconds, afterIntro + 2 * SearchSeconds + 1)
			.Select(offset => (Offset: offset, Match: Match(offset)))
			.OrderByDescending(c => c.Match)
			.ThenBy(c => Math.Abs(c.Offset - usual))
			.First();
		if (best.Match < MinMatch)
			return (usual, false);

		return (best.Match - Match(usual) >= MinGain ? best.Offset : usual, true);

		int StrokeRateFit(int offset) => strokeRates is null
			? 0
			: plan.Where(s => s.OnRower).Sum(s => Rowed(strokeRates, s, offset).Count(r => r >= s.StrokeRateLower && r <= s.StrokeRateUpper));

		// Averages whichever of the two can be compared.
		double Match(int offset) => new[]
		{
			Correlation(strokeRates, s => (s.StrokeRateLower + s.StrokeRateUpper) / 2.0, r => r, offset),
			Correlation(paces, s => 1.0 / s.FastPaceSeconds, p => 1 / p, offset),
		}.Average() ?? 0;

		double? Correlation(double?[]? values, Func<RowTargetSegmentDto, double?> target, Func<double, double> rowed, int offset)
		{
			if (values is null) return null;

			var points = plan.Where(s => s.OnRower && target(s) is not null)
				.SelectMany(s => Rowed(values, s, offset).Select(v => (Section: s.Start, X: target(s)!.Value, Y: rowed(v))))
				.ToList();

			if (points.Select(p => p.Section).Distinct().Count() < MinSections || points.Select(p => p.X).Distinct().Count() < 2)
				return null;

			var meanX = points.Average(p => p.X);
			var meanY = points.Average(p => p.Y);
			var spreadX = points.Sum(p => (p.X - meanX) * (p.X - meanX));
			var spreadY = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));
			// Without real changes there is only rounding left to compare.
			return spreadY <= 1e-9 * points.Count * meanY * meanY
				? null
				: points.Sum(p => (p.X - meanX) * (p.Y - meanY)) / Math.Sqrt(spreadX * spreadY);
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
