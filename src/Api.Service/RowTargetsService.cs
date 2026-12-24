using Api.Contract;
using Common.Dto;
using Common.Dto.Peloton;
using Common.Observe;
using Peloton;
using Peloton.Dto;
using ILogger = Serilog.ILogger;

namespace Api.Service;

public interface IRowTargetsService
{
	/// <summary>
	/// The plan for the rowing class being taken right now, and roughly how far into it the user is.
	/// </summary>
	Task<ServiceResult<RowTargetsGetResponse>> GetLiveTargetsAsync();
}

public class RowTargetsService : IRowTargetsService
{
	private const string InProgress = "IN_PROGRESS";

	/// <summary>Peloton's id for the "class" of a workout without one, e.g. Just Row.</summary>
	private const string NoClassId = "00000000000000000000000000000000";

	// Every open page polls, so these limit how often Peloton is asked however many there are.
	private static readonly TimeSpan InClassInterval = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan FailureInterval = TimeSpan.FromMinutes(1);

	/// <summary>Peloton blocks the whole network when sign-ins keep coming, and retrying keeps the block in place.</summary>
	private static readonly TimeSpan AuthFailureInterval = TimeSpan.FromMinutes(15);

	/// <summary>How long to keep showing a class while Peloton can't be reached.</summary>
	private static readonly TimeSpan KeepThroughFailure = TimeSpan.FromMinutes(10);

	/// <summary>An abandoned class stays in progress on Peloton. Long enough for any class plus long pauses.</summary>
	private static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(4);

	private static readonly ILogger _logger = LogContext.ForClass<RowTargetsService>();

	private readonly IPelotonApi _pelotonApi;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _lock = new(1, 1);

	private LiveClass? _live;
	private ServiceError? _error;
	private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
	private DateTimeOffset _refreshAt = DateTimeOffset.MinValue;

	public RowTargetsService(IPelotonApi pelotonApi, TimeProvider time)
	{
		_pelotonApi = pelotonApi;
		_time = time;
	}

	public async Task<ServiceResult<RowTargetsGetResponse>> GetLiveTargetsAsync()
	{
		await _lock.WaitAsync();
		try
		{
			if (_time.GetUtcNow() >= _refreshAt)
				await RefreshAsync();

			// The plan doesn't change during a class, so a class already loaded survives a brief failure.
			if (_error is not null && (_live is null || _time.GetUtcNow() - _loadedAt > KeepThroughFailure))
				return new ServiceResult<RowTargetsGetResponse> { Successful = false, Error = _error };

			return new ServiceResult<RowTargetsGetResponse> { Result = Map(_live) };
		}
		finally
		{
			_lock.Release();
		}
	}

	private async Task RefreshAsync()
	{
		try
		{
			_live = await LoadAsync(_live);
			_error = null;
			_loadedAt = _time.GetUtcNow();
			_refreshAt = _loadedAt + (_live is null ? IdleInterval : InClassInterval);
		}
		catch (Exception e)
		{
			_logger.Error(e, "Failed to look up the current Peloton class.");
			var signInFailed = e is PelotonAuthenticationError;
			_error = new ServiceError
			{
				Exception = e,
				Message = signInFailed ? e.Message : "Failed to look up your current class on Peloton. See logs for more details.",
			};
			_refreshAt = _time.GetUtcNow() + (signInFailed ? AuthFailureInterval : FailureInterval);
		}
	}

	private async Task<LiveClass?> LoadAsync(LiveClass? current)
	{
		var workouts = await _pelotonApi.GetWorkoutsAsync(pageSize: 1, page: 0);
		var workout = workouts?.data?.FirstOrDefault();
		if (workout?.Status != InProgress || _time.GetUtcNow() - StartTime(workout) > AbandonedAfter)
			return null;

		// The plan doesn't change during a class, so it is only loaded once.
		if (workout.Id == current?.Workout.Id)
			return current;

		if (string.IsNullOrWhiteSpace(workout.Ride?.Id) || workout.Ride.Id == NoClassId || !IsRowing(workout.Fitness_Discipline))
			return new LiveClass(workout, null, Array.Empty<RowPlanSegment>());

		var settings = await _pelotonApi.GetUserSettingsAsync();
		var ride = await _pelotonApi.GetClassTargetsAsync(workout.Ride.Id);
		return new LiveClass(workout, settings?.Pace_Level, RowClassPlan.Build(ride?.Target_Metrics_Data, settings?.Pace_Level));
	}

	private RowTargetsGetResponse Map(LiveClass? live)
	{
		if (live is null)
			return new RowTargetsGetResponse { Status = RowTargetsStatus.NoClass };

		var response = new RowTargetsGetResponse
		{
			Status = RowTargetsStatus.NoRowTargets,
			WorkoutId = live.Workout.Id,
			ClassTitle = live.Workout.Ride?.Title ?? live.Workout.Title,
		};
		if (live.Plan.Count == 0)
			return response;

		// An estimate: past rowing workouts mostly line up when the workout starts at the plan's first section,
		// i.e. after the class intro. The page lets the user correct it.
		var classSeconds = (_time.GetUtcNow() - StartTime(live.Workout)).TotalSeconds + live.Plan[0].Start;

		return response with
		{
			Status = RowTargetsStatus.Active,
			PaceLevel = int.TryParse(live.PaceLevel?.Replace("level_", ""), out var level) ? level : null,
			ClassSeconds = classSeconds,
			Segments = live.Plan.Select(s => new RowTargetSegmentDto
			{
				Start = s.Start,
				End = s.End,
				OnRower = s.OnRower,
				Effort = s.Effort,
				FastPaceSeconds = s.FastPaceSeconds,
				SlowPaceSeconds = s.SlowPaceSeconds,
				StrokeRateLower = s.StrokeRateLower,
				StrokeRateUpper = s.StrokeRateUpper,
			}).ToList(),
		};
	}

	private static DateTimeOffset StartTime(Workout workout) => DateTimeOffset.FromUnixTimeSeconds(workout.Start_Time);

	private static bool IsRowing(FitnessDiscipline discipline)
		=> discipline is FitnessDiscipline.Caesar or FitnessDiscipline.Caesar_Bootcamp;

	private record LiveClass(Workout Workout, string? PaceLevel, IReadOnlyList<RowPlanSegment> Plan);
}
