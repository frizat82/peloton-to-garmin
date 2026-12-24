using Api.Contract;
using Common.Dto.Peloton;

namespace Api.Service;

/// <summary>One finished rowing class: its plan and what the user rowed, second by second.</summary>
public class RowClassResult
{
	/// <summary>Getting up to speed at the start of a section doesn't count as missing the target.</summary>
	private const int SettleSeconds = 5;

	private readonly RideTargetMetricsData _targets;
	private readonly double?[] _paces;
	private readonly int _classOffset;

	private RowClassResult(RideTargetMetricsData targets, double?[] paces, int classOffset)
	{
		_targets = targets;
		_paces = paces;
		_classOffset = classOffset;
	}

	/// <summary>Null when the class has no rowing targets or no pace was recorded.</summary>
	public static RowClassResult? Create(RideTargetMetricsData? targets, WorkoutSamples? samples)
	{
		// Peloton gives the split in decimal minutes per 500m.
		var paces = Values(samples, "split_pace")?.Select(v => v > 0 ? Math.Round(v.Value * 60) : (double?)null).ToArray();
		var plan = RowClassPlan.Build(targets, null);
		if (paces is null || plan.Count == 0 || !paces.Any(p => p is not null))
			return null;

		return new RowClassResult(targets!, paces, FindClassOffset(plan, Values(samples, "stroke_rate")));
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
	/// Most workouts start at the plan's first section, after the class intro, but some start with the class itself.
	/// Peloton doesn't say which, so take the one where the stroke rate fits the plan best. The pace is what is being
	/// judged, so it has no say.
	/// </summary>
	private static int FindClassOffset(List<RowTargetSegmentDto> plan, double?[]? strokeRates)
	{
		var afterIntro = plan[0].Start;
		return FitAt(0) > FitAt(afterIntro) ? 0 : afterIntro;

		int FitAt(int offset) => strokeRates is null
			? 0
			: plan.Where(s => s.OnRower).Sum(s => Rowed(strokeRates, s, offset).Count(r => r >= s.StrokeRateLower && r <= s.StrokeRateUpper));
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
