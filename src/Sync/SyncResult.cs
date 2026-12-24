using Common.Dto;
using Garmin.Dto;
using System.Collections.Generic;

namespace Sync;

public class SyncResult
{
	public SyncResult()
	{
		Errors = new List<ServiceError>();
		MergeResults = new List<GarminEnrichmentResult>();
	}

	public bool SyncSuccess { get; set; }
	public bool PelotonDownloadSuccess { get; set; }
	public bool? ConversionSuccess { get; set; }
	public bool? UploadToGarminSuccess { get; set; }
	public ICollection<ServiceError> Errors { get; set; }

	/// <summary>
	/// Peloton workouts that were matched to and enriched into an existing Garmin device activity.
	/// </summary>
	public ICollection<GarminEnrichmentResult> MergeResults { get; set; }

	/// <summary>Workouts that reached the end of the sync, whether uploaded or merged.</summary>
	public ICollection<SyncedWorkoutInfo> SyncedWorkouts { get; set; } = new List<SyncedWorkoutInfo>();

	public const string EmptyWorkoutMessage = "Not uploaded, because Peloton recorded no rowing data:";

	/// <summary>Rowing classes that were not uploaded because no rower was connected to them.</summary>
	public ICollection<SyncedWorkoutInfo> EmptyWorkouts { get; set; } = new List<SyncedWorkoutInfo>();
}
