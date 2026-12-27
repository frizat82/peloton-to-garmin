using Common.Dto;
using Common.Dto.Peloton;
using Common.Observe;
using Peloton;
using Peloton.Dto;
using System.Collections.Concurrent;
using ILogger = Serilog.ILogger;

namespace Api.Service;

/// <summary>The user's finished rowing classes. Shared, so each one is only loaded from Peloton once.</summary>
public class RowHistory
{
	/// <summary>Peloton may still be adding data to a class that just finished, so it is loaded again until then.</summary>
	private static readonly TimeSpan DataSettlesAfter = TimeSpan.FromHours(1);

	private static readonly ILogger _logger = LogContext.ForClass<RowHistory>();

	private readonly IPelotonApi _pelotonApi;
	private readonly TimeProvider _time;

	/// <summary>Finished classes don't change. A null result means the class has nothing to report on.</summary>
	private readonly ConcurrentDictionary<string, RowClassResult?> _results = new();

	public RowHistory(IPelotonApi pelotonApi, TimeProvider time)
	{
		_pelotonApi = pelotonApi;
		_time = time;
	}

	/// <summary>Newest first. A class that fails to load comes with its error, and doesn't affect the others.</summary>
	public async Task<IReadOnlyList<(Workout Workout, RowClassResult? Class, Exception? Error)>> GetLastAsync(int count)
	{
		var workouts = await _pelotonApi.GetWorkoutsAsync(pageSize: 50, page: 0);
		var rows = workouts?.data?.Where(w => w.Status == "COMPLETE" && w.HasClass() && w.IsRowing()).ToList() ?? new List<Workout>();

		foreach (var old in _results.Keys.Except(rows.Select(w => w.Id)))
			_results.TryRemove(old, out _);

		return await Task.WhenAll(rows.Take(count).Select(async w =>
		{
			var (result, error) = await GetResultAsync(w);
			return (w, result, error);
		}));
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
}
