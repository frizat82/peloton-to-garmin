using System;
using System.Collections.Generic;
using System.Linq;

namespace Api.Contract;

public enum RowTargetsStatus
{
	/// <summary>No class is being taken right now.</summary>
	NoClass = 0,
	/// <summary>A class is being taken, but it has no rowing targets.</summary>
	NoRowTargets = 1,
	Active = 2,
}

public record RowTargetsGetResponse
{
	public RowTargetsStatus Status { get; init; }
	public string? WorkoutId { get; init; }
	public string? ClassTitle { get; init; }
	/// <summary>The rowing pace level (1-10) from the user's Peloton settings. Null when Peloton has none.</summary>
	public int? PaceLevel { get; init; }
	/// <summary>
	/// Estimated position on the class timeline, in seconds, when this response was made. Peloton doesn't report the
	/// playback position, so this is worked out from the workout's start time and is wrong after a pause.
	/// </summary>
	public double ClassSeconds { get; init; }
	/// <summary>
	/// How much later the class runs than when the workout starts right after the intro. <see cref="ClassSeconds"/>
	/// already allows for it.
	/// </summary>
	public int SecondsBehind { get; init; }
	/// <summary>Whether <see cref="SecondsBehind"/> was found from this class, instead of guessed.</summary>
	public bool LinedUp { get; init; }
	/// <summary>The newest numbers Peloton has. Null when it has none, or the user isn't rowing.</summary>
	public RowLiveStats? Latest { get; init; }
	public ICollection<RowTargetSegmentDto> Segments { get; init; } = Array.Empty<RowTargetSegmentDto>();

	public RowTargetSegmentDto? SegmentAt(double classSeconds)
		=> Segments.FirstOrDefault(s => classSeconds >= s.Start && classSeconds < s.End);

	public RowTargetSegmentDto? NextSegmentAfter(double classSeconds)
		=> Segments.FirstOrDefault(s => s.Start > classSeconds);
}

/// <summary>What the user rowed at one moment, which is some seconds ago by the time Peloton has it.</summary>
public record RowLiveStats
{
	/// <summary>Per 500m.</summary>
	public int PaceSeconds { get; init; }
	public int? StrokeRate { get; init; }
	/// <summary>When, on the class timeline.</summary>
	public double ClassSeconds { get; init; }
}

/// <summary>
/// One section of a class. Times are seconds on the class timeline (End exclusive), paces are seconds per 500m.
/// Targets are null when Peloton gives none.
/// </summary>
public record RowTargetSegmentDto
{
	public int Start { get; init; }
	public int End { get; init; }
	public bool OnRower { get; init; }
	/// <summary>E.g. "Moderate". Null when off the rower, or when Peloton gives no effort.</summary>
	public string? Effort { get; init; }
	public int? FastPaceSeconds { get; init; }
	/// <summary>Null when any slower pace is fine.</summary>
	public int? SlowPaceSeconds { get; init; }
	public int? StrokeRateLower { get; init; }
	public int? StrokeRateUpper { get; init; }
}
