using Common.Dto;
using Common.Dto.Peloton;

namespace Api.Contract;

public class PelotonWorkoutsGetRequest : IPagingRequest
{
	public int PageSize { get; set; }
	public int PageIndex { get; set; }
	public bool HideSynced { get; set; } = false;
}

public class PelotonWorkoutsGetResponse : PagingResponseBase<PelotonWorkout>
{
	public PelotonWorkoutsGetResponse()
	{
		Items = new List<PelotonWorkout>();
	}

	public override ICollection<PelotonWorkout> Items { get; set; }
}

public record PelotonWorkoutsGetAllRequest
{
	/// <summary>
	/// Load workout from this date till now. UTC
	/// </summary>
	public DateTime SinceDate { get; set; }
	/// <summary>
	/// Exclude these WorkoutTypes from the results.
	/// Default returns all.
	/// </summary>
	public ICollection<WorkoutType> ExcludeWorkoutTypes { get; init; } = new List<WorkoutType>(0);
	/// <summary>
	/// Only include workouts with this Status. Bitmask.
	/// Default returns all.
	/// </summary>
	public WorkoutStatus? WorkoutStatusFilter { get; init; }
}

public record PelotonWorkoutsGetAllResponse
{
	public DateTime SinceDate { get; init; }
	public ICollection<PelotonWorkout> Items { get; init; } = new List<PelotonWorkout>();

}

public record PelotonWorkout
{
	public PelotonWorkout() { }

	public PelotonWorkout(Workout workout)
	{
		Id = workout.Id;
		Status = workout.Status;
		PelotonFitnessDiscipline = ToDisplayName(workout.Fitness_Discipline);
		IsOutdoor = workout.Is_Outdoor;
		WorkoutTitle = workout.Ride?.Title;
		InstructorName = workout.Ride?.Instructor?.Name;
		Name = workout.Name;
		CreatedAt = workout.Created_At;
		ImageUrl = workout.Ride?.Image_Url;
	}

	private static string ToDisplayName(FitnessDiscipline discipline) => discipline switch
	{
		FitnessDiscipline.Bike_Bootcamp => "Cycling Bootcamp",
		FitnessDiscipline.Caesar => "Rowing",
		FitnessDiscipline.Caesar_Bootcamp => "Row Bootcamp",
		FitnessDiscipline.Circuit => "Tread Bootcamp",
		_ => discipline.ToString().Replace("_", " "),
	};

	public string? Id { get; init; }
	public string? Status { get; init; }
	public string? PelotonFitnessDiscipline { get; init; }
	public bool IsOutdoor { get; init; }
	public string? WorkoutTitle { get; init; }
	public string? InstructorName { get; init; }
	public string? Name { get; init; }
	public long CreatedAt { get; init; }
	public Uri? ImageUrl { get; set; }
	/// <summary>P2G is done with this workout and won't sync it again by itself.</summary>
	public bool IsSynced { get; set; }
	/// <summary>Merging it into the watch activity failed, so Garmin may have only the watch recording, or nothing.</summary>
	public bool MergeFailed { get; set; }

}

[Flags]
public enum WorkoutStatus : byte
{
	Completed = 1,
}
