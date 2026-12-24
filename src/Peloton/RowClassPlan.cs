using Common.Dto.Peloton;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Peloton;

/// <summary>
/// One section of a rowing class. Times are seconds on the class timeline, paces are seconds per 500m.
/// Targets are null when Peloton gives none.
/// </summary>
public record RowPlanSegment
{
	public int Start { get; init; }
	/// <summary>Exclusive.</summary>
	public int End { get; init; }
	public bool OnRower { get; init; }
	public string Effort { get; init; }
	public int? FastPaceSeconds { get; init; }
	/// <summary>Null when any slower pace is fine (Recovery).</summary>
	public int? SlowPaceSeconds { get; init; }
	public int? StrokeRateLower { get; init; }
	public int? StrokeRateUpper { get; init; }
}

public static class RowClassPlan
{
	private const string RowSegmentType = "caesar";

	/// <summary>Peloton marks "no slow limit" with a pace of 15:00.</summary>
	private const int NoSlowLimitSeconds = 15 * 60;

	/// <summary>
	/// Resolves a class plan to paces at the given level. Empty when the class has no rowing targets.
	/// </summary>
	public static IReadOnlyList<RowPlanSegment> Build(RideTargetMetricsData data, string paceLevel)
	{
		var sections = data?.Target_Metrics?.Where(s => s?.Offsets is not null).OrderBy(s => s.Offsets.Start).ToList();
		if (sections is null || !sections.Any(IsRowing))
			return Array.Empty<RowPlanSegment>();

		return sections.Select(s => BuildSegment(s, data.Pace_Intensities, paceLevel)).ToList();
	}

	private static RowPlanSegment BuildSegment(RideTargetSegment section, ICollection<PaceIntensity> intensities, string paceLevel)
	{
		var segment = new RowPlanSegment { Start = section.Offsets.Start, End = section.Offsets.End + 1 };
		if (!IsRowing(section))
			return segment;

		var strokeRate = section.Metrics?.FirstOrDefault(m => m.Name == "stroke_rate");
		var effort = section.Metrics?.FirstOrDefault(m => m.Name == "pace_intensity");
		var lower = FindIntensity(intensities, effort?.Lower);
		var upper = FindIntensity(intensities, effort?.Upper);
		// A section can span two efforts: the slow end comes from the easier one, the fast end from the harder one.
		var slow = ToSeconds(FindLevel(lower, paceLevel)?.Slow_Pace);

		return segment with
		{
			OnRower = true,
			Effort = lower is null || upper is null || lower == upper
				? (lower ?? upper)?.Display_Name
				: $"{lower.Display_Name} to {upper.Display_Name}",
			FastPaceSeconds = ToSeconds(FindLevel(upper, paceLevel)?.Fast_Pace),
			SlowPaceSeconds = slow >= NoSlowLimitSeconds ? null : slow,
			StrokeRateLower = (int?)strokeRate?.Lower,
			StrokeRateUpper = (int?)strokeRate?.Upper,
		};
	}

	private static bool IsRowing(RideTargetSegment section) => section.Segment_Type == RowSegmentType;

	private static PaceIntensity FindIntensity(ICollection<PaceIntensity> intensities, double? value)
		=> value is null ? null : intensities?.FirstOrDefault(i => i.Value == (int)value);

	private static PaceLevel FindLevel(PaceIntensity intensity, string paceLevel)
		=> intensity?.Pace_Levels?.FirstOrDefault(l => l.Slug == paceLevel);

	private static int? ToSeconds(decimal? pace)
	{
		if (pace is null) return null;
		var minutes = decimal.Truncate(pace.Value);
		return (int)(minutes * 60 + decimal.Round((pace.Value - minutes) * 100));
	}
}
