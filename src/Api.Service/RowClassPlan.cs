using Api.Contract;
using Common.Dto.Peloton;

namespace Api.Service;

public static class RowClassPlan
{
	private const string RowSegmentType = "caesar";
	private const string LevelPrefix = "level_";

	/// <summary>Peloton marks "no slow limit" with a pace of 15:00.</summary>
	private const int NoSlowLimitSeconds = 15 * 60;

	/// <summary>
	/// Resolves a class plan to paces at the given level. Empty when the class has no rowing targets.
	/// </summary>
	public static List<RowTargetSegmentDto> Build(RideTargetMetricsData? data, string? paceLevel)
	{
		var sections = data?.Target_Metrics?.Where(s => s.Offsets is not null).OrderBy(s => s.Offsets.Start).ToList();
		if (sections is null || !sections.Any(IsRowing))
			return new List<RowTargetSegmentDto>();

		return sections.Select(s => BuildSegment(s, data!.Pace_Intensities, paceLevel)).ToList();
	}

	/// <summary>"level_6" to 6.</summary>
	public static int? ParseLevel(string? slug) => int.TryParse(slug?.Replace(LevelPrefix, ""), out var level) ? level : null;

	public static string LevelSlug(int level) => $"{LevelPrefix}{level}";

	private static RowTargetSegmentDto BuildSegment(RideTargetSegment section, ICollection<PaceIntensity>? intensities, string? paceLevel)
	{
		var segment = new RowTargetSegmentDto { Start = section.Offsets.Start, End = section.Offsets.End + 1 };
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

	private static PaceIntensity? FindIntensity(ICollection<PaceIntensity>? intensities, double? value)
		=> value is null ? null : intensities?.FirstOrDefault(i => i.Value == (int)value);

	private static PaceLevel? FindLevel(PaceIntensity? intensity, string? paceLevel)
		=> intensity?.Pace_Levels?.FirstOrDefault(l => l.Slug == paceLevel);

	private static int? ToSeconds(decimal? pace)
	{
		if (pace is null) return null;
		var minutes = decimal.Truncate(pace.Value);
		return (int)(minutes * 60 + decimal.Round((pace.Value - minutes) * 100));
	}
}
