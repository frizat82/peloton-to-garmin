using Common.Dto.Peloton;
using System.Collections.Generic;

namespace Common.Dto
{
	public class P2GWorkout
	{
		public WorkoutType WorkoutType => GetWorkoutType();
		public bool IsStackedWorkout { get; set; }

		public UserData UserData { get; set; }
		public Workout Workout { get; set; }
		public WorkoutSamples WorkoutSamples { get; set; }
		public ICollection<P2GExercise> Exercises { get; set; }

		private WorkoutType GetWorkoutType()
		{
			if (Workout is null) return WorkoutType.None;

			return Workout.GetWorkoutType();
		}
	}

	public static class Extensions
	{
		/// <summary>False for workouts without a class, e.g. Just Row, which Peloton gives an all-zero class id.</summary>
		public static bool HasClass(this Workout workout)
			=> !string.IsNullOrWhiteSpace(workout?.Ride?.Id) && workout.Ride.Id != "00000000000000000000000000000000";

		/// <summary>Includes row bootcamps, which are partly on the rower.</summary>
		public static bool IsRowing(this Workout workout)
			=> workout.Fitness_Discipline is FitnessDiscipline.Caesar or FitnessDiscipline.Caesar_Bootcamp;

		public static WorkoutType GetWorkoutType(this Workout workout)
		{
			return workout.Fitness_Discipline switch
			{
				FitnessDiscipline.None => WorkoutType.None,
				FitnessDiscipline.Bike_Bootcamp => WorkoutType.BikeBootcamp,
				FitnessDiscipline.Caesar => WorkoutType.Rowing,
				FitnessDiscipline.Cardio => WorkoutType.Cardio,
				FitnessDiscipline.Circuit => WorkoutType.Circuit,
				FitnessDiscipline.Cycling when workout.Is_Outdoor => WorkoutType.OutdoorCycling,
				FitnessDiscipline.Cycling => WorkoutType.Cycling,
				FitnessDiscipline.Meditation => WorkoutType.Meditation,
				FitnessDiscipline.Strength => WorkoutType.Strength,
				FitnessDiscipline.Stretching => WorkoutType.Stretching,
				FitnessDiscipline.Yoga => WorkoutType.Yoga,
				FitnessDiscipline.Running when workout.Is_Outdoor => WorkoutType.OutdoorRunning,
				FitnessDiscipline.Running => WorkoutType.TreadmillRunning,
				FitnessDiscipline.Walking when workout.Is_Outdoor => WorkoutType.OutdoorWalking,
				FitnessDiscipline.Walking => WorkoutType.TreadmillWalking,
				_ => WorkoutType.None,
			};
		}

		public static (FitnessDiscipline fitnessDiscipline, bool isOutdoor) ToFitnessDiscipline(this WorkoutType workoutType)
		{
			return workoutType switch
			{
				WorkoutType.None => (FitnessDiscipline.None, false),
				WorkoutType.BikeBootcamp => (FitnessDiscipline.Bike_Bootcamp, false),
				WorkoutType.Cardio => (FitnessDiscipline.Cardio, false),
				WorkoutType.Circuit => (FitnessDiscipline.Circuit, false),
				WorkoutType.Cycling => (FitnessDiscipline.Cycling, false),
				WorkoutType.OutdoorCycling => (FitnessDiscipline.Cycling, true),
				WorkoutType.Meditation => (FitnessDiscipline.Meditation, false),
				WorkoutType.Rowing => (FitnessDiscipline.Caesar, false),
				WorkoutType.OutdoorRunning => (FitnessDiscipline.Running, true),
				WorkoutType.TreadmillRunning => (FitnessDiscipline.Running, false),
				WorkoutType.Strength => (FitnessDiscipline.Strength, false),
				WorkoutType.Stretching => (FitnessDiscipline.Stretching, false),
				WorkoutType.TreadmillWalking => (FitnessDiscipline.Walking, false),
				WorkoutType.OutdoorWalking => (FitnessDiscipline.Walking, true),
				WorkoutType.Yoga => (FitnessDiscipline.Yoga, false),
				_ => (FitnessDiscipline.None, false),
			};
		}
	}

	public record P2GExercise
	{
		public string Id { get; init; }
		public string Name { get; init; }
		public int StartOffsetSeconds { get; init; }
		public int DurationSeconds { get; init; }
		public MovementTargetType Type { get; init; }
		public int? Reps { get; init; }
		public P2GWeight Weight { get; init; }
	}

	public record P2GWeight
	{
		public double Value { get; init; }

		/// <summary>
		/// lb
		/// </summary>
		public string Unit { get; init; }
	}

	public enum MovementTargetType : byte
	{
		Unknown = 0,
		Reps = 1,
		Time = 2
	}
}
