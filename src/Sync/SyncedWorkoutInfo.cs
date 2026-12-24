using Common.Dto;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Sync;

/// <summary>What to tell the user about a workout: distance is in the unit Peloton shows it in.</summary>
public record SyncedWorkoutInfo(string Title, TimeSpan Duration, double Distance = 0, string? DistanceUnit = null)
{
	public static SyncedWorkoutInfo From(P2GWorkout p2gWorkout)
	{
		var workout = p2gWorkout.Workout;
		var title = new[] { workout.Ride?.Title, workout.Title, workout.Name }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
		var seconds = p2gWorkout.WorkoutSamples?.Duration is > 0 and var duration
			? duration
			: Math.Max(0, (workout.End_Time ?? workout.Start_Time) - workout.Start_Time);
		var distance = p2gWorkout.WorkoutSamples?.Summaries?.FirstOrDefault(s => s.Slug == "distance");

		return new SyncedWorkoutInfo(title ?? $"{p2gWorkout.WorkoutType} workout", TimeSpan.FromSeconds(seconds), distance?.Value ?? 0, distance?.Display_Unit);
	}

	/// <summary>E.g. "30 min Endurance Row (30 min, 6,512 m)".</summary>
	public override string ToString()
	{
		var details = new List<string>();
		if (Duration >= TimeSpan.FromSeconds(30))
			details.Add($"{Math.Round(Duration.TotalMinutes, MidpointRounding.AwayFromZero)} min");
		if (Distance > 0)
			details.Add($"{Distance.ToString(Distance < 100 ? "0.0#" : "N0", CultureInfo.InvariantCulture)} {DistanceUnit}".TrimEnd());

		return details.Count == 0 ? Title : $"{Title} ({string.Join(", ", details)})";
	}
}
