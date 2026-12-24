using System.Collections.Generic;

namespace Common.Dto.Peloton;

/// <summary>
/// The targets part of a class's details. Kept apart from <see cref="RideSegments"/> so an unexpected value here
/// can't break syncing, which reads that for every class.
/// </summary>
public record RideTargets
{
	public RideTargetMetricsData Target_Metrics_Data { get; init; }
}

/// <summary>
/// The class plan: what the instructor asks for, second by second, plus the pace each effort means at each level.
/// </summary>
public record RideTargetMetricsData
{
	public ICollection<RideTargetSegment> Target_Metrics { get; init; }
	/// <summary>Only present for rowing classes.</summary>
	public ICollection<PaceIntensity> Pace_Intensities { get; init; }
}

public record RideTargetSegment
{
	public RideTargetOffsets Offsets { get; init; }
	/// <summary>"caesar" on the rower, "free_mode" or "floor" off it.</summary>
	public string Segment_Type { get; init; }
	public ICollection<RideTargetMetric> Metrics { get; init; }
}

/// <summary>Seconds on the class timeline. End is inclusive.</summary>
public record RideTargetOffsets
{
	public int Start { get; init; }
	public int End { get; init; }
}

public record RideTargetMetric
{
	public string Name { get; init; }
	public double Lower { get; init; }
	public double Upper { get; init; }
}

public record PaceIntensity
{
	public int Value { get; init; }
	public string Display_Name { get; init; }
	public ICollection<PaceLevel> Pace_Levels { get; init; }
}

public record PaceLevel
{
	/// <summary>"level_1" (slowest) to "level_10".</summary>
	public string Slug { get; init; }
	/// <summary>Minutes.seconds per 500m: 2.25 is 2:25 and 2.5 is 2:50, not two and a half minutes.</summary>
	public decimal Fast_Pace { get; init; }
	/// <inheritdoc cref="Fast_Pace"/>
	public decimal Slow_Pace { get; init; }
}

public record PelotonUserSettings
{
	/// <summary>The user's rowing pace level, e.g. "level_6".</summary>
	public string Pace_Level { get; init; }
}
