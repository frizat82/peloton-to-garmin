using Api.Contract;
using Common.Dto.Peloton;

namespace Api.Service;

/// <summary>A rowing class, finished or so far: its plan and what the user rowed, second by second.</summary>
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

	/// <summary>Less than a round of short intervals, so it can't mix up two rounds.</summary>
	private const int NearbySeconds = 12;

	/// <summary>Matches this close to each other are equally good.</summary>
	private const double SameMatch = 0.01;

	/// <summary>Sections the user must have rowed in: with fewer, a single sprint could pass for following the plan.</summary>
	private const int MinSections = 4;

	/// <summary>
	/// How much worse a match counts per second away from the expected start, when there is one. Repeating intervals match almost as well
	/// when shifted by a whole round, so the nearest one should win.
	/// </summary>
	private const double DistancePenalty = 0.001;

	private readonly RideTargetMetricsData _targets;
	private readonly double?[] _paces;
	private readonly double?[]? _strokeRates;
	private readonly int _introSeconds;
	/// <summary>Takes a while to find, and the live targets don't need it every time.</summary>
	private readonly Lazy<(int Offset, bool Matched)> _start;

	private RowClassResult(RideTargetMetricsData targets, double?[] paces, double?[]? strokeRates, int introSeconds, Func<(int Offset, bool Matched)> findStart)
	{
		_targets = targets;
		_paces = paces;
		_strokeRates = strokeRates;
		_introSeconds = introSeconds;
		_start = new Lazy<(int Offset, bool Matched)>(findStart);
	}

	/// <summary>
	/// How much later the class ran than when the workout starts right after the intro, as the live targets assume.
	/// Null when the rowing didn't follow the plan closely enough to tell.
	/// </summary>
	public int? SecondsBehind => _start.Value.Matched ? _introSeconds - _start.Value.Offset : null;

	/// <summary>Null when the class has no rowing targets or no pace was recorded.</summary>
	/// <param name="expectedSecondsBehind">Where to expect the start, when that is known. See <see cref="SecondsBehind"/>.</param>
	public static RowClassResult? Create(RideTargetMetricsData? targets, WorkoutSamples? samples, int? expectedSecondsBehind = null)
	{
		// Peloton gives the split in decimal minutes per 500m.
		var paces = Values(samples, "split_pace")?.Select(v => v > 0 ? Math.Round(v.Value * 60) : (double?)null).ToArray();
		// Which level doesn't matter for lining up: harder efforts are faster at every level.
		var plan = RowClassPlan.Build(targets, RowClassPlan.LevelSlug(5));
		if (paces is null || plan.Count == 0 || !paces.Any(p => p is not null))
			return null;

		var strokeRates = Values(samples, "stroke_rate");
		var intro = plan[0].Start;
		return new RowClassResult(targets!, paces, strokeRates, intro, () => FindClassOffset(plan, strokeRates, paces, intro - expectedSecondsBehind));
	}

	/// <summary>How much of the workout Peloton has numbers for.</summary>
	public int RecordedSeconds => _paces.Length;

	/// <summary>What the user is doing at the end of the recording. Null when not rowing.</summary>
	public (int PaceSeconds, int? StrokeRate, int WorkoutSecond)? Latest
		=> _paces[^1] is { } pace ? ((int)pace, (int?)_strokeRates?.ElementAtOrDefault(_paces.Length - 1), _paces.Length - 1) : null;

	/// <summary>Efforts with a target pace at the given level, easiest first.</summary>
	public List<RowEffortReport> ReportAt(string? paceLevel)
	{
		return RowClassPlan.Build(_targets, paceLevel)
			.Where(s => s.OnRower && s.Effort is not null && s.FastPaceSeconds is not null)
			.GroupBy(s => (s.Effort, s.FastPaceSeconds, s.SlowPaceSeconds))
			.Select(g => (g.Key, Rowed: g.SelectMany(s => Rowed(_paces, s, _start.Value.Offset)).Order().ToList()))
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
	private static (int Offset, bool Matched) FindClassOffset(List<RowTargetSegmentDto> plan, double?[]? strokeRates, double?[] paces, int? expected)
	{
		var afterIntro = plan[0].Start;
		var usual = expected ?? (StrokeRateFit(0) > StrokeRateFit(afterIntro) ? 0 : afterIntro);

		var penalty = expected is null ? 0 : DistancePenalty;
		var matches = Enumerable.Range(-SearchSeconds, afterIntro + 2 * SearchSeconds + 1)
			.Select(offset => (Offset: offset, Match: Match(offset)))
			.Where(c => c.Match >= MinMatch)
			.OrderByDescending(c => c.Match - penalty * Math.Abs(c.Offset - usual))
			.ThenBy(c => Math.Abs(c.Offset - usual))
			.ToList();
		if (matches.Count == 0)
			return (usual, false);

		// Without an expected start, the usual one is as good a guess as a slightly better match.
		if (expected is null && matches[0].Match - Match(usual) < MinGain)
			return (usual, true);

		// The seconds around the best one match about as well, so take the middle of those.
		var nearby = matches.Where(c => Math.Abs(c.Offset - matches[0].Offset) <= NearbySeconds).ToList();
		var top = nearby.Max(c => c.Match);
		return ((int)Math.Round(nearby.Where(c => c.Match >= top - SameMatch).Average(c => c.Offset)), true);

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

			double n = 0, sumX = 0, sumY = 0, sumXX = 0, sumYY = 0, sumXY = 0;
			var sections = 0;
			foreach (var section in plan.Where(s => s.OnRower))
			{
				if (target(section) is not { } x) continue;

				var before = n;
				foreach (var value in Rowed(values, section, offset))
				{
					var y = rowed(value);
					n++;
					sumX += x;
					sumY += y;
					sumXX += x * x;
					sumYY += y * y;
					sumXY += x * y;
				}
				if (n > before) sections++;
			}
			if (sections < MinSections) return null;

			// Without real changes there is only rounding left to compare.
			var spreadX = sumXX - sumX * sumX / n;
			var spreadY = sumYY - sumY * sumY / n;
			return spreadX <= 1e-9 * sumXX || spreadY <= 1e-9 * sumYY ? null : (sumXY - sumX * sumY / n) / Math.Sqrt(spreadX * spreadY);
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
