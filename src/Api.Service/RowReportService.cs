using Api.Contract;
using Common.Dto;
using Common.Dto.Peloton;
using Common.Helpers;
using Common.Observe;
using Peloton;
using Peloton.Dto;
using System.Collections.Concurrent;
using ILogger = Serilog.ILogger;

namespace Api.Service;

public interface IRowReportService
{
	/// <summary>How the most recent rowing classes compare to their pace targets.</summary>
	Task<ServiceResult<RowReportGetResponse>> GetReportAsync();

	/// <summary>Changes the rowing pace level in the user's Peloton settings.</summary>
	Task<ServiceResult<bool>> SetPaceLevelAsync(int level);
}

public class RowReportService : IRowReportService
{
	private const int MaxRows = 10;
	private const int MaxLevel = 10;

	// Suggesting a level needs a few different classes, and a clear difference.
	private const int MinRowsToSuggest = 3;
	private const int MinSecondsToSuggest = 20 * 60;
	private const double MinImprovement = 0.1;

	private const string LoadFailed = "Failed to load your rowing classes from Peloton.";

	private static readonly ILogger _logger = LogContext.ForClass<RowReportService>();

	/// <summary>Peloton can list a workout as complete before all of its data is there.</summary>
	private static readonly TimeSpan DataSettlesAfter = TimeSpan.FromHours(1);

	private readonly IPelotonApi _pelotonApi;
	private readonly TimeProvider _time;

	/// <summary>Peloton blocks the network when sign-ins keep coming, so reloading the page must not cause them.</summary>
	private ServiceResult<RowReportGetResponse>? _signInFailure;
	private DateTimeOffset _signInFailureUntil;

	/// <summary>Finished classes don't change. A null result means the class has nothing to report on.</summary>
	private readonly ConcurrentDictionary<string, RowClassResult?> _results = new();

	public RowReportService(IPelotonApi pelotonApi, TimeProvider time)
	{
		_pelotonApi = pelotonApi;
		_time = time;
	}

	public async Task<ServiceResult<RowReportGetResponse>> GetReportAsync()
	{
		if (_signInFailure is { } failure && _time.GetUtcNow() < _signInFailureUntil)
			return failure;

		try
		{
			var workouts = await _pelotonApi.GetWorkoutsAsync(pageSize: 50, page: 0);
			var rows = workouts?.data?
				.Where(w => w.Status == "COMPLETE" && w.HasClass() && w.IsRowing())
				.Take(MaxRows)
				.ToList() ?? new List<Workout>();

			var levelTask = _pelotonApi.GetUserSettingsAsync();
			var resultTasks = rows.Select(async w => (Workout: w, Result: await GetResultAsync(w))).ToList();
			var slug = (await levelTask)?.Pace_Level;
			var loaded = await Task.WhenAll(resultTasks);
			var failed = loaded.Where(r => r.Result.Error is not null).ToList();
			if (failed.Count > 0 && failed.Count == loaded.Length)
				return Failed<RowReportGetResponse>(failed[0].Result.Error!, LoadFailed);

			var results = loaded.Where(r => r.Result.Class is not null).Select(r => (r.Workout, Class: r.Result.Class!)).ToList();

			foreach (var old in _results.Keys.Except(rows.Select(w => w.Id)))
				_results.TryRemove(old, out _);

			var level = RowClassPlan.ParseLevel(slug);
			return new ServiceResult<RowReportGetResponse>
			{
				Result = new RowReportGetResponse
				{
					PaceLevel = level,
					Suggestion = level is >= 1 and <= MaxLevel ? Suggest(results.Select(r => r.Class).ToList(), level.Value) : null,
					Rows = results.Select(r => new RowReport
					{
						WorkoutId = r.Workout.Id,
						ClassTitle = WorkoutHelper.GetDisplayTitle(r.Workout) ?? r.Workout.Title,
						StartTime = DateTimeOffset.FromUnixTimeSeconds(r.Workout.Start_Time),
						Efforts = r.Class.ReportAt(slug),
					}).ToList(),
					FailedRows = failed.Count,
				},
			};
		}
		catch (Exception e)
		{
			var result = Failed<RowReportGetResponse>(e, LoadFailed);
			if (e is PelotonAuthenticationError)
				(_signInFailure, _signInFailureUntil) = (result, _time.GetUtcNow() + RowTargetsService.AuthFailureInterval);
			return result;
		}
	}

	public async Task<ServiceResult<bool>> SetPaceLevelAsync(int level)
	{
		if (level is < 1 or > MaxLevel)
			return new ServiceResult<bool> { Successful = false, Error = new ServiceError { Message = $"The pace level must be between 1 and {MaxLevel}." } };

		try
		{
			await _pelotonApi.SetPaceLevelAsync(RowClassPlan.LevelSlug(level));
			return new ServiceResult<bool> { Result = true };
		}
		catch (Exception e)
		{
			return Failed<bool>(e, "Failed to change your pace level on Peloton.");
		}
	}

	private async Task<(RowClassResult? Class, Exception? Error)> GetResultAsync(Workout workout)
	{
		if (_results.TryGetValue(workout.Id, out var known))
			return (known, null);

		try
		{
			var targetsTask = _pelotonApi.GetClassTargetsAsync(workout.Ride.Id);
			var samplesTask = _pelotonApi.GetWorkoutSamplesByIdAsync(workout.Id);
			await Task.WhenAll(targetsTask, samplesTask);

			var result = RowClassResult.Create((await targetsTask)?.Target_Metrics_Data, await samplesTask);
			if (_time.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(workout.End_Time ?? workout.Start_Time) > DataSettlesAfter)
				_results[workout.Id] = result;
			return (result, null);
		}
		catch (Exception e) when (e is not PelotonAuthenticationError)
		{
			_logger.Warning(e, "Failed to load rowing class {WorkoutId}, leaving it out of the report.", workout.Id);
			return (null, e);
		}
	}

	private static RowLevelSuggestion? Suggest(List<RowClassResult> rows, int currentLevel)
	{
		if (rows.Count < MinRowsToSuggest)
			return null;

		var scores = Enumerable.Range(1, MaxLevel).ToDictionary(l => l, l => Score(rows, l));
		var now = scores[currentLevel];
		if (now.Seconds < MinSecondsToSuggest)
			return null;

		// On a tie, stay as close as possible to the current level.
		// Levels must be judged on about the same rowing time.
		var best = scores.Where(s => s.Value.Seconds >= now.Seconds * 0.9).OrderByDescending(s => s.Value.InRange).ThenBy(s => Math.Abs(s.Key - currentLevel)).First();
		if (best.Value.InRange - now.InRange < MinImprovement)
			return null;

		return new RowLevelSuggestion { Level = best.Key, InRange = best.Value.InRange, InRangeNow = now.InRange };
	}

	private static (int Seconds, double InRange) Score(List<RowClassResult> rows, int level)
	{
		// Recovery accepts any slow pace, so it says little about the level.
		var efforts = rows.SelectMany(r => r.ReportAt(RowClassPlan.LevelSlug(level))).Where(e => e.SlowPaceSeconds is not null).ToList();
		var seconds = efforts.Sum(e => e.InRangeSeconds + e.TooFastSeconds + e.TooSlowSeconds);
		return (seconds, seconds == 0 ? 0 : (double)efforts.Sum(e => e.InRangeSeconds) / seconds);
	}

	private static ServiceResult<T> Failed<T>(Exception e, string message)
	{
		_logger.Error(e, "{Message}", message);
		// Peloton throws ArgumentException when no email or password is configured.
		var userCanFix = e is PelotonAuthenticationError or ArgumentException;
		return new ServiceResult<T>
		{
			Successful = false,
			Error = new ServiceError { Exception = e, IsServerException = !userCanFix, Message = userCanFix ? e.Message : $"{message} See logs for more details." },
		};
	}
}
