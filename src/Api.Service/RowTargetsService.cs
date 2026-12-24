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

	/// <summary>Every open page polls, so Peloton is asked at most this often however many there are.</summary>
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

	/// <summary>Peloton blocks a network that keeps signing in, so a failure is not retried on every poll.</summary>
	private static readonly TimeSpan FailureInterval = TimeSpan.FromMinutes(1);

	/// <summary>An abandoned class stays in progress on Peloton, so stop showing it a while after it must have ended.</summary>
	private const int AbandonedAfterSeconds = 15 * 60;

	private static readonly ILogger _logger = LogContext.ForClass<RowTargetsService>();

	private readonly IPelotonApi _pelotonApi;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _lock = new(1, 1);

	private ServiceResult<LiveClass?>? _latest;
	private DateTimeOffset _refreshAt = DateTimeOffset.MinValue;

	public RowTargetsService(IPelotonApi pelotonApi, TimeProvider time)
	{
		_pelotonApi = pelotonApi;
		_time = time;
	}

	public async Task<ServiceResult<RowTargetsGetResponse>> GetLiveTargetsAsync()
	{
		var latest = await GetLatestAsync();
		if (!latest.Successful)
			return new ServiceResult<RowTargetsGetResponse> { Successful = false, Error = latest.Error };

		return new ServiceResult<RowTargetsGetResponse> { Result = Map(latest.Result) };
	}

	private async Task<ServiceResult<LiveClass?>> GetLatestAsync()
	{
		await _lock.WaitAsync();
		try
		{
			if (_latest is not null && _time.GetUtcNow() < _refreshAt)
				return _latest;

			try
			{
				_latest = new ServiceResult<LiveClass?> { Result = await LoadAsync(_latest?.Result) };
				_refreshAt = _time.GetUtcNow() + PollInterval;
			}
			catch (Exception e)
			{
				_logger.Error(e, "Failed to look up the current Peloton class.");
				_latest = new ServiceResult<LiveClass?>
				{
					Successful = false,
					Error = new ServiceError
					{
						Exception = e,
						Message = e is PelotonAuthenticationError ? e.Message : "Failed to look up your current class on Peloton. See logs for more details.",
					},
				};
				_refreshAt = _time.GetUtcNow() + FailureInterval;
			}

			return _latest;
		}
		finally
		{
			_lock.Release();
		}
	}

	private async Task<LiveClass?> LoadAsync(LiveClass? current)
	{
		var workouts = await _pelotonApi.GetWorkoutsAsync(pageSize: 1, page: 0);
		var workout = workouts?.data?.FirstOrDefault();
		if (workout?.Status != InProgress)
			return null;

		// The plan doesn't change during a class, so it is only loaded once.
		if (workout.Id == current?.Workout.Id)
			return current;

		if (string.IsNullOrWhiteSpace(workout.Ride?.Id) || !IsRowing(workout.Fitness_Discipline))
			return new LiveClass(workout, null, Array.Empty<RowPlanSegment>());

		var settings = await _pelotonApi.GetUserSettingsAsync();
		var ride = await _pelotonApi.GetClassSegmentsAsync(workout.Ride.Id);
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
		var elapsed = (_time.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(live.Workout.Start_Time)).TotalSeconds;
		var classSeconds = elapsed + live.Plan[0].Start;
		if (classSeconds > live.Plan[^1].End + AbandonedAfterSeconds)
			return new RowTargetsGetResponse { Status = RowTargetsStatus.NoClass };

		return response with
		{
			Status = RowTargetsStatus.Active,
			PaceLevel = int.TryParse(live.PaceLevel?.Replace("level_", ""), out var level) ? level : null,
			ClassSeconds = classSeconds,
			Segments = live.Plan.Select(s => new RowTargetSegmentDto
			{
				Start = s.Start,
				End = s.End,
				Effort = s.Effort,
				FastPaceSeconds = s.FastPaceSeconds,
				SlowPaceSeconds = s.SlowPaceSeconds,
				StrokeRateLower = s.StrokeRateLower,
				StrokeRateUpper = s.StrokeRateUpper,
			}).ToList(),
		};
	}

	private static bool IsRowing(FitnessDiscipline discipline)
		=> discipline is FitnessDiscipline.Caesar or FitnessDiscipline.Caesar_Bootcamp;

	private record LiveClass(Workout Workout, string? PaceLevel, IReadOnlyList<RowPlanSegment> Plan);
}
