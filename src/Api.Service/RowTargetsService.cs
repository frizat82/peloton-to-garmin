using Api.Contract;
using Api.Service.Helpers;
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
	private static readonly TimeSpan InClassInterval = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan FailureInterval = TimeSpan.FromMinutes(1);

	/// <summary>How long to keep showing a class while Peloton can't be reached.</summary>
	private static readonly TimeSpan KeepThroughFailure = TimeSpan.FromMinutes(10);

	/// <summary>An abandoned class stays in progress on Peloton. Long enough for any class plus long pauses.</summary>
	private static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(4);

	/// <summary>Numbers older than this say nothing about how the user is rowing now.</summary>
	private static readonly TimeSpan LatestMaxAge = TimeSpan.FromSeconds(45);

	private static readonly TimeSpan LineUpInterval = TimeSpan.FromMinutes(1);

	/// <summary>
	/// Once lined up, only move for a clear difference. The user follows these targets with a small delay, so chasing
	/// every second would push them later and later.
	/// </summary>
	private const int MinCorrectionSeconds = 8;

	/// <summary>Past classes to learn the usual delay from, and how closely they must agree.</summary>
	private const int PastClasses = 4;
	private const int PastClassesSpreadSeconds = 10;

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
			if (_live?.Plan.Count > 0)
				await FollowAsync(_live);
			_error = null;
			_loadedAt = _time.GetUtcNow();
			_refreshAt = _loadedAt + (_live?.Plan.Count > 0 ? InClassInterval : PollInterval);
		}
		catch (Exception e)
		{
			_logger.Error(e, "Failed to look up the current Peloton class.");
			_error = PelotonErrors.ToServiceError(e, "Failed to look up your current class on Peloton.");
			_refreshAt = _time.GetUtcNow() + FailureInterval;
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
			return new LiveClass(workout, null, null, new List<RowTargetSegmentDto>());

		_planOutdated = false;
		var settingsTask = _pelotonApi.GetUserSettingsAsync();
		var targetsTask = _pelotonApi.GetClassTargetsAsync(workout.Ride.Id);
		var sameClass = workout.Id == current?.Workout.Id;
		var usualDelayTask = sameClass ? Task.FromResult(0) : FindUsualDelayAsync();
		await Task.WhenAll(settingsTask, targetsTask, usualDelayTask);

		var paceLevel = (await settingsTask)?.Pace_Level;
		var targets = (await targetsTask)?.Target_Metrics_Data;
		var loaded = new LiveClass(workout, RowClassPlan.ParseLevel(paceLevel), targets, RowClassPlan.Build(targets, paceLevel));
		if (sameClass)
			(loaded.SecondsBehind, loaded.LinedUp, loaded.LineUpAt, loaded.Latest) = (current!.SecondsBehind, current.LinedUp, current.LineUpAt, current.Latest);
		else
			loaded.SecondsBehind = await usualDelayTask;
		return loaded;
	}

	/// <summary>
	/// How late the user's last classes ran, when they agree. It depends on how the user plays them, so it tends to
	/// repeat. 0 when unknown.
	/// </summary>
	private async Task<int> FindUsualDelayAsync()
	{
		try
		{
			var workouts = await _pelotonApi.GetWorkoutsAsync(pageSize: 50, page: 0);
			var past = workouts?.data?.Where(w => w.Status == "COMPLETE" && w.HasClass() && w.IsRowing()).Take(PastClasses) ?? Array.Empty<Workout>();
			var delays = (await Task.WhenAll(past.Select(async w =>
				{
					var targetsTask = _pelotonApi.GetClassTargetsAsync(w.Ride.Id);
					var samplesTask = _pelotonApi.GetWorkoutSamplesByIdAsync(w.Id);
					return RowClassResult.Create((await targetsTask)?.Target_Metrics_Data, await samplesTask)?.SecondsBehind;
				})))
				.OfType<int>().Order().ToList();

			_logger.Information("The last rowing classes ran {Delays} seconds late.", delays);
			return delays.Count >= 2 && delays[^1] - delays[0] <= PastClassesSpreadSeconds ? delays[delays.Count / 2] : 0;
		}
		catch (Exception e)
		{
			_logger.Warning(e, "Failed to look up how late the last rowing classes ran.");
			return 0;
		}
	}

	/// <summary>Gets what the user rowed so far, to show it and to line up the plan. The targets work without it.</summary>
	private async Task FollowAsync(LiveClass live)
	{
		live.Latest = null;
		try
		{
			var samples = await _pelotonApi.GetWorkoutSamplesByIdAsync(live.Workout.Id);
			var now = _time.GetUtcNow();
			var elapsed = (now - StartTime(live.Workout)).TotalSeconds;
			var soFar = RowClassResult.Create(live.Targets, samples, live.SecondsBehind);
			if (soFar is null) return;

			if (soFar.Latest is { } latest && elapsed - latest.WorkoutSecond <= LatestMaxAge.TotalSeconds)
				live.Latest = latest;

			if (now < live.LineUpAt || soFar.SecondsBehind is not { } behind) return;

			_logger.Information("Row targets: {Elapsed:0}s into the workout, Peloton's numbers end at {End}, the class runs {Behind}s late, using {Current}s.",
				elapsed, soFar.Latest?.WorkoutSecond, behind, live.SecondsBehind);
			if (!live.LinedUp || Math.Abs(behind - live.SecondsBehind) >= MinCorrectionSeconds)
				live.SecondsBehind = behind;
			live.LinedUp = true;
			live.LineUpAt = now + LineUpInterval;
		}
		catch (Exception e)
		{
			_logger.Warning(e, "Failed to get what was rowed so far.");
		}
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

		// Workouts usually start at the plan's first section, i.e. after the class intro. The page lets the user correct it.
		var workoutStart = live.Plan[0].Start - live.SecondsBehind;

		return response with
		{
			Status = RowTargetsStatus.Active,
			PaceLevel = live.PaceLevel,
			ClassSeconds = (_time.GetUtcNow() - StartTime(live.Workout)).TotalSeconds + workoutStart,
			SecondsBehind = live.SecondsBehind,
			LinedUp = live.LinedUp,
			Latest = live.Latest is { } latest
				? new RowLiveStats { PaceSeconds = latest.PaceSeconds, StrokeRate = latest.StrokeRate, ClassSeconds = latest.WorkoutSecond + workoutStart }
				: null,
			Segments = live.Plan,
		};
	}

	private static DateTimeOffset StartTime(Workout workout) => DateTimeOffset.FromUnixTimeSeconds(workout.Start_Time);

	private record LiveClass(Workout Workout, int? PaceLevel, RideTargetMetricsData? Targets, List<RowTargetSegmentDto> Plan)
	{
		public int SecondsBehind { get; set; }
		public bool LinedUp { get; set; }
		public DateTimeOffset LineUpAt { get; set; }
		public (int PaceSeconds, int? StrokeRate, int WorkoutSecond)? Latest { get; set; }
	}
}
