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

	/// <summary>Call after the pace level changed, so a class in progress gets its new paces.</summary>
	void ReloadPlan();
}

public class RowTargetsService : IRowTargetsService
{
	private const string InProgress = "IN_PROGRESS";

	// Every open page polls, so these limit how often Peloton is asked however many there are.
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan FailureInterval = TimeSpan.FromMinutes(1);

	/// <summary>Peloton blocks the whole network when sign-ins keep coming, and retrying keeps the block in place.</summary>
	internal static readonly TimeSpan AuthFailureInterval = TimeSpan.FromMinutes(15);

	/// <summary>How long to keep showing a class while Peloton can't be reached.</summary>
	private static readonly TimeSpan KeepThroughFailure = TimeSpan.FromMinutes(10);

	/// <summary>An abandoned class stays in progress on Peloton. Long enough for any class plus long pauses.</summary>
	private static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(4);

	private static readonly ILogger _logger = LogContext.ForClass<RowTargetsService>();

	private readonly IPelotonApi _pelotonApi;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _lock = new(1, 1);

	private volatile bool _planOutdated;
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

			// A class already loaded survives a brief failure.
			if (_error is not null && (_live is null || _time.GetUtcNow() - _loadedAt > KeepThroughFailure))
				return new ServiceResult<RowTargetsGetResponse> { Successful = false, Error = _error };

			return new ServiceResult<RowTargetsGetResponse> { Result = Map(_live) };
		}
		finally
		{
			_lock.Release();
		}
	}

	public void ReloadPlan() => _planOutdated = true;

	private async Task RefreshAsync()
	{
		try
		{
			_live = await LoadAsync(_live);
			_error = null;
			_loadedAt = _time.GetUtcNow();
			_refreshAt = _loadedAt + PollInterval;
		}
		catch (Exception e)
		{
			_logger.Error(e, "Failed to look up the current Peloton class.");
			var signInFailed = e is PelotonAuthenticationError;
			_error = new ServiceError
			{
				Exception = e,
				// Peloton throws ArgumentException when no email or password is configured.
				IsServerException = !(signInFailed || e is ArgumentException),
				Message = signInFailed || e is ArgumentException ? e.Message : "Failed to look up your current class on Peloton. See logs for more details.",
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

		// The plan only changes during a class when the user changes their pace level, so it is loaded once.
		if (workout.Id == current?.Workout.Id && !_planOutdated)
			return current;

		if (!workout.HasClass() || !workout.IsRowing())
			return new LiveClass(workout, null, new List<RowTargetSegmentDto>());

		_planOutdated = false;
		var settingsTask = _pelotonApi.GetUserSettingsAsync();
		var targetsTask = _pelotonApi.GetClassTargetsAsync(workout.Ride.Id);
		await Task.WhenAll(settingsTask, targetsTask);

		var paceLevel = (await settingsTask)?.Pace_Level;
		var plan = RowClassPlan.Build((await targetsTask)?.Target_Metrics_Data, paceLevel);
		return new LiveClass(workout, RowClassPlan.ParseLevel(paceLevel), plan);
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
			PaceLevel = live.PaceLevel,
			ClassSeconds = classSeconds,
			Segments = live.Plan,
		};
	}

	private static DateTimeOffset StartTime(Workout workout) => DateTimeOffset.FromUnixTimeSeconds(workout.Start_Time);

	private record LiveClass(Workout Workout, int? PaceLevel, List<RowTargetSegmentDto> Plan);
}
