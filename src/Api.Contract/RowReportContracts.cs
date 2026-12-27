using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Api.Contract;

/// <summary>How well recent rowing classes matched their pace targets, at the user's current pace level.</summary>
public record RowReportGetResponse
{
	/// <summary>The rowing pace level (1-10) from the user's Peloton settings. Null when Peloton has none.</summary>
	public int? PaceLevel { get; init; }
	/// <summary>A level that fits these rows clearly better. Null when the current one is fine, or there is too little to go on.</summary>
	public RowLevelSuggestion? Suggestion { get; init; }
	/// <summary>Newest first.</summary>
	public ICollection<RowReport> Rows { get; init; } = Array.Empty<RowReport>();
	/// <summary>How many classes are missing because Peloton did not return them.</summary>
	public int FailedRows { get; init; }
}

/// <summary>Shares are 0-1: the part of the rowing time spent inside the target pace.</summary>
public record RowLevelSuggestion
{
	public int Level { get; init; }
	public double InRange { get; init; }
	public double InRangeNow { get; init; }
}

public record RowReport
{
	public string? WorkoutId { get; init; }
	public string? ClassTitle { get; init; }
	public DateTimeOffset StartTime { get; init; }
	/// <summary>Easiest first.</summary>
	public ICollection<RowEffortReport> Efforts { get; init; } = Array.Empty<RowEffortReport>();
	/// <summary>How much later (or earlier, when negative) the class ran than the live row targets assume. Null when unknown.</summary>
	public int? SecondsBehind { get; init; }
}

/// <summary>Paces are seconds per 500m. Only counts time spent rowing.</summary>
public record RowEffortReport
{
	public string Effort { get; init; } = string.Empty;
	public int? FastPaceSeconds { get; init; }
	/// <summary>Null when any slower pace is fine.</summary>
	public int? SlowPaceSeconds { get; init; }
	public int MedianPaceSeconds { get; init; }
	public int InRangeSeconds { get; init; }
	public int TooFastSeconds { get; init; }
	public int TooSlowSeconds { get; init; }
	public int TotalSeconds => InRangeSeconds + TooFastSeconds + TooSlowSeconds;
}

public record RowPaceLevelPostRequest
{
	[Range(1, 10)]
	public int Level { get; init; }
}
