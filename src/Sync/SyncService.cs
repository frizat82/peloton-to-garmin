using Common;
using Common.Dto;
using Common.Dto.Peloton;
using Common.Observe;
using Common.Service;
using Common.Stateful;
using Conversion;
using Garmin;
using Garmin.Auth;
using Garmin.Dto;
using Peloton;
using Prometheus;
using Serilog;
using Sync.Database;
using Sync.Dto;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Sync
{
	public interface ISyncService
	{
		Task<SyncResult> SyncAsync(int numWorkouts, bool forceStackClasses);
		Task<SyncResult> SyncAsync(IEnumerable<string> workoutIds, ICollection<WorkoutType>? exclude = null, bool forceStackWorkouts = false);
		Task<ICollection<GarminEnrichmentResult>> PreviewMergeAsync(IEnumerable<string> workoutIds);
	}

	public class SyncService : ISyncService
	{
		private static readonly ILogger _logger = LogContext.ForClass<SyncService>();
		private static readonly Histogram SyncHistogram = Prometheus.Metrics.CreateHistogram($"{Statics.MetricPrefix}_sync_duration_seconds", "The histogram of sync jobs that have run.");

		private readonly IPelotonService _pelotonService;
		private readonly IGarminUploader _garminUploader;
		private readonly IGarminActivityEnrichmentService _enrichmentService;
		private readonly IGarminFtpSyncService _ftpSyncService;
		private readonly IEnumerable<IConverter> _converters;
		private readonly ISyncStatusDb _db;
		private readonly ISyncedWorkoutsDb _syncedWorkoutsDb;
		private readonly IFileHandling _fileHandler;
		private readonly ISettingsService _settingsService;

		public SyncService(ISettingsService settingService, IPelotonService pelotonService, IGarminUploader garminUploader, IGarminActivityEnrichmentService enrichmentService, IGarminFtpSyncService ftpSyncService, IEnumerable<IConverter> converters, ISyncStatusDb dbClient, ISyncedWorkoutsDb syncedWorkoutsDb, IFileHandling fileHandler)
		{
			_settingsService = settingService;
			_pelotonService = pelotonService;
			_garminUploader = garminUploader;
			_enrichmentService = enrichmentService;
			_ftpSyncService = ftpSyncService;
			_converters = converters;
			_syncedWorkoutsDb = syncedWorkoutsDb;
			_db = dbClient;
			_fileHandler = fileHandler;
		}

		public async Task<SyncResult> SyncAsync(int numWorkouts, bool forceStackClasses = false)
		{
			using var timer = SyncHistogram.NewTimer();
			using var activity = Tracing.Trace($"{nameof(SyncService)}.{nameof(SyncAsync)}.ByNumWorkouts")
									.WithTag("numWorkouts", numWorkouts.ToString());

			var settings = await _settingsService.GetSettingsAsync();
			return await SyncWithWorkoutLoaderAsync(() => _pelotonService.GetRecentWorkoutsAsync(numWorkouts), settings.Peloton.ExcludeWorkoutTypes, forceStackClasses);
		}

		public async Task<SyncResult> SyncAsync(IEnumerable<string> workoutIds, ICollection<WorkoutType>? exclude = null, bool forceStackClasses = false)
		{
			using var timer = SyncHistogram.NewTimer();
			using var activity = Tracing.Trace($"{nameof(SyncService)}.{nameof(SyncAsync)}.ByWorkoutIds");

			UserData? userData = null;
			try
			{
				userData = await _pelotonService.GetUserDataAsync();
			}
			catch (Exception e)
			{
				_logger.Warning(e, $"Failed to fetch user data from Peloton: {e.Message}, FTP info may be missing for certain non-class workout types (Just Ride).");
			}

			var response = await SyncWorkoutsAsync(workoutIds, userData, exclude, forceStackClasses);

			// Runs on every sync, after uploads, so workouts done under the old FTP are uploaded first.
			try
			{
				await _ftpSyncService.SyncCyclingFtpAsync(userData);
			}
			catch (Exception e)
			{
				_logger.Warning(e, "Failed to sync cycling FTP to Garmin. {Message}", e.Message);
			}

			return response;
		}

		private async Task<SyncResult> SyncWorkoutsAsync(IEnumerable<string> workoutIds, UserData? userData, ICollection<WorkoutType>? exclude, bool forceStackClasses)
		{
			var response = new SyncResult();
			var recentWorkouts = workoutIds.Select(w => new Workout() { Id = w }).ToList();
			var settings = await _settingsService.GetSettingsAsync();

			P2GWorkout[] workouts = { };
			try
			{
				workouts = await _pelotonService.GetWorkoutDetailsAsync(recentWorkouts);
				response.PelotonDownloadSuccess = true;
			}
			catch (Exception e)
			{
				_logger.Error(e, $"Failed to download workouts from Peloton.");
				response.SyncSuccess = false;
				response.PelotonDownloadSuccess = false;
				response.Errors.Add(new ServiceError() { Message = $"Failed to download workouts from Peloton. {e.Message} - Check logs for more details." });
				return response;
			}

			// Workouts Peloton couldn't return are not marked synced, so the next sync tries them again.
			var unfinishedWorkoutIds = workoutIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
			unfinishedWorkoutIds.ExceptWith(workouts.Select(w => w?.Workout?.Id).Where(id => id is not null)!);
			foreach (var id in unfinishedWorkoutIds)
				response.Errors.Add(new ServiceError() { Message = $"Failed to download workout {id} from Peloton." });

			// Materialize immediately to avoid repeated enumeration of the LINQ chain
			var filteredWorkouts = workouts.Where(w =>
								{
									if (w is null) return false;

									if (exclude is null || exclude.Count == 0) return true;

									if (exclude.Contains(w.WorkoutType))
									{
										_logger.Debug("Skipping excluded workout type. {@WorkoutId} {@WorkoutType}", w.Workout.Id, w.WorkoutType);
										return false;
									}

									return true;
								}).ToList();

			var filteredWorkoutsCount = filteredWorkouts.Count;
			System.Diagnostics.Activity.Current?.AddTag("workouts.filtered", filteredWorkoutsCount);
			_logger.Information("Found {@NumWorkouts} workouts remaining after filtering ExcludedWorkoutTypes.", filteredWorkoutsCount);

			if (filteredWorkoutsCount == 0)
			{
				_logger.Information("No workouts to sync. Sync complete.");
				response.ConversionSuccess = true;
				response.SyncSuccess = true;
				return response;
			}

			// calculate stacked workouts
			List<P2GWorkout> stackedWorkouts;
			if (settings.Format.StackedWorkouts.AutomaticallyStackWorkouts || forceStackClasses)
			{
				_logger.Debug("Stacking classes.");
				var stackedClassesMaxAllowedGapSeconds = forceStackClasses ? long.MaxValue : settings.Format.StackedWorkouts.MaxAllowedGapSeconds;
				var stacks = StackedWorkoutsCalculator.GetStackedWorkouts(filteredWorkouts, stackedClassesMaxAllowedGapSeconds);
				stackedWorkouts = StackedWorkoutsCalculator.CombineStackedWorkouts(stacks).ToList();
				_logger.Debug($"{filteredWorkoutsCount} workouts yielded {stacks.Count()} stacks.");
			}
			else
			{
				stackedWorkouts = filteredWorkouts;
			}

			var convertStatuses = new List<ConvertStatus>();
			var failedWorkouts = new HashSet<P2GWorkout>();
			try
			{
				_logger.Information("Converting workouts...");
				var tasks = new List<(P2GWorkout Workout, Task<ConvertStatus> Task)>();
				foreach (var workout in stackedWorkouts)
				{
					workout.UserData = userData;
					tasks.AddRange(_converters.Select(c => (workout, c.ConvertAsync(workout))));
				}

				await Task.WhenAll(tasks.Select(t => t.Task));
				var results = tasks.Select(t => (t.Workout, Status: t.Task.Result)).ToList();
				convertStatuses = results.Select(r => r.Status).ToList();

				foreach (var group in results.GroupBy(r => r.Workout))
					if (ShouldRetryConversion(group.Select(r => r.Status)))
						failedWorkouts.Add(group.Key);
			}
			catch (Exception e)
			{
				_logger.Error(e, $"Unexpected error. Failed to convert workouts. {e.Message}");

				response.SyncSuccess = false;
				response.ConversionSuccess = false;
				response.Errors.Add(new ServiceError() { Message = $"Unexpected error. Failed to convert workouts. {e.Message} Check logs for more details." });
				return response;
			}

			if (!convertStatuses.Any() || convertStatuses.All(c => c.Result == ConversionResult.Skipped))
			{
				_logger.Information("All converters were skipped. Ensure you have atleast one output Format configured in your settings. Converting to FIT or TCX is required prior to uploading to Garmin Connect.");
				response.SyncSuccess = false;
				response.ConversionSuccess = false;
				response.Errors.Add(new ServiceError() { Message = "All converters were skipped. Ensure you have atleast one output Format configured in your settings. Converting to FIT or TCX is required prior to uploading to Garmin Connect." });
				return response;
			}

			if (convertStatuses.All(c => c.Result == ConversionResult.Failed))
			{
				_logger.Error("All configured converters failed to convert workouts.");
				response.SyncSuccess = false;
				response.ConversionSuccess = false;
				response.Errors.Add(new ServiceError() { Message = "All configured converters failed to convert workouts. Successfully, converting to FIT or TCX is required prior to uploading to Garmin Connect. See logs for more details." });
				return response;
			}

			foreach (var convertStatus in convertStatuses)
				if (convertStatus.Result == ConversionResult.Failed)
					response.Errors.Add(new ServiceError() { Message = convertStatus.ErrorMessage });

			response.ConversionSuccess = true;

			// Workouts that may still match a watch activity, because Garmin could not be searched. Null: none could be.
			HashSet<string>? uncheckedIds = null;

			// Attempt to enrich existing Garmin device activities before uploading.
			// Matched workouts have their upload files removed so they won't be re-uploaded.
			try
			{
				// Skip workouts that failed to convert: they are retried next sync and must not be merged repeatedly.
				var enrichment = await _enrichmentService.EnrichAsync(stackedWorkouts.Where(w => !failedWorkouts.Contains(w)).ToList()) ?? new List<GarminEnrichmentResult>();
				uncheckedIds = enrichment.Where(r => r.SearchFailed).Select(r => r.PelotonWorkoutId).ToHashSet(StringComparer.OrdinalIgnoreCase);
				var mergeResults = enrichment.Where(r => !r.SearchFailed).ToList();
				response.MergeResults = mergeResults;

				foreach (var failed in mergeResults.Where(r => r.MergeStatus != MergeStatus.Success))
					response.Errors.Add(new ServiceError() { Message = $"Failed to merge '{failed.PelotonWorkoutTitle}' into its Garmin activity. {failed.StatusDetail}" });

				unfinishedWorkoutIds.UnionWith(mergeResults.Where(r => r.ShouldRetry).SelectMany(r => StackedWorkoutsCalculator.GetConstituentWorkoutIds(r.PelotonWorkoutId)));

				// Failed merges are not uploaded either: the matching activity is usually still in Garmin, so that would
				// leave the workout there twice.
				RemoveUploadFiles(mergeResults.Select(r => r.PelotonWorkoutId), settings);

				// Record finished merges now: if the upload below fails, the next sync must not merge them again.
				var finishedMergeIds = mergeResults.Where(r => !r.ShouldRetry).SelectMany(r => StackedWorkoutsCalculator.GetConstituentWorkoutIds(r.PelotonWorkoutId)).ToList();
				if (finishedMergeIds.Count > 0)
					await _syncedWorkoutsDb.MarkSyncedAsync(finishedMergeIds);
			}
			catch (Exception e)
			{
				_logger.Warning(e, "Failed to enrich Garmin activities. Proceeding with normal upload. {Message}", e.Message);
			}

			// Only after merging: an empty row can still name the watch activity it matches.
			var mergedIds = response.MergeResults.Select(r => r.PelotonWorkoutId).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var emptyRows = stackedWorkouts.Where(w => IsEmptyRow(w) && !mergedIds.Contains(w.Workout.Id)).ToList();
			if (emptyRows.Count > 0)
			{
				_logger.Information("Not uploading {Count} rowing workout(s) without any recorded data.", emptyRows.Count);
				try
				{
					RemoveUploadFiles(emptyRows.Select(w => w.Workout.Id), settings);
				}
				catch (Exception e)
				{
					// An empty activity in Garmin is better than not uploading the other workouts.
					_logger.Warning(e, "Failed to remove the upload files of rowing workouts without data. {Message}", e.Message);
					emptyRows.Clear();
				}

				// Merging is all an empty row is good for, so wait until Garmin can be searched.
				foreach (var row in emptyRows.Where(w => uncheckedIds is null || uncheckedIds.Contains(w.Workout.Id)))
				{
					response.Errors.Add(new ServiceError() { Message = $"Could not search Garmin for the watch activity of '{SyncedWorkoutInfo.From(row).Title}'. P2G will try again on the next sync." });
					unfinishedWorkoutIds.UnionWith(StackedWorkoutsCalculator.GetConstituentWorkoutIds(row.Workout.Id));
				}
			}

			try
			{
				await _garminUploader.UploadToGarminAsync();
				response.UploadToGarminSuccess = true;
			}
			catch (ArgumentException ae)
			{
				_logger.Error(ae, $"Sync failed to upload to Garmin Connect. {ae.Message}");

				response.SyncSuccess = false;
				response.UploadToGarminSuccess = false;
				response.Errors.Add(new ServiceError() { Message = $"Failed to upload workouts to Garmin Connect. {ae.Message}", Exception = ae });
				return response;
			}
			catch (GarminAuthenticationError gae)
			{
				_logger.Error(gae, $"Garmin Uploader failed to authenticate with Garmin. {gae.Message}");

				response.SyncSuccess = false;
				response.UploadToGarminSuccess = false;
				response.Errors.Add(new ServiceError() { Message = gae.Message, Exception = gae });
				return response;
			}
			catch (GarminUploadException gue)
			{
				_logger.Error(gue, $"Garmin Uploader failed to upload to Garmin Connect. {gue.Message}");

				response.SyncSuccess = false;
				response.UploadToGarminSuccess = false;
				response.Errors.Add(new ServiceError() { Message = gue.Message, Exception = gue });
				return response;
			}
			catch (Exception e)
			{
				_logger.Error(e, "Unexpected error. Failed to upload workouts to Garmin Connect. You can find the converted files at {@Path} \\n You can manually upload your files to Garmin Connect, or wait for P2G to try again on the next sync job.", settings.App.OutputDirectory);

				response.SyncSuccess = false;
				response.UploadToGarminSuccess = false;
				response.Errors.Add(new ServiceError() { Message = $"Failed to upload workouts to Garmin Connect. {e.Message}", Exception = e });
				return response;
			}
			finally
			{
				_fileHandler.Cleanup(settings.App.DownloadDirectory);
				_fileHandler.Cleanup(settings.App.UploadDirectory);
				_fileHandler.Cleanup(settings.App.WorkingDirectory);
			}

			response.SyncSuccess = true;
			unfinishedWorkoutIds.UnionWith(failedWorkouts.SelectMany(w => StackedWorkoutsCalculator.GetConstituentWorkoutIds(w.Workout?.Id)));
			var syncedWorkoutIds = workoutIds.Where(id => !unfinishedWorkoutIds.Contains(id)).ToList();
			if (unfinishedWorkoutIds.Count > 0)
				_logger.Warning("{Count} workout(s) could not be downloaded, converted or merged and will be retried on the next sync: {WorkoutIds}", unfinishedWorkoutIds.Count, unfinishedWorkoutIds);
			_logger.Information("Sync complete: {Count} workout(s) synced.", syncedWorkoutIds.Count);

			var emptyIds = emptyRows.SelectMany(w => StackedWorkoutsCalculator.GetConstituentWorkoutIds(w.Workout.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var failedMergeIds = response.MergeResults.Where(r => r.MergeStatus != MergeStatus.Success).SelectMany(r => StackedWorkoutsCalculator.GetConstituentWorkoutIds(r.PelotonWorkoutId));
			var notDone = unfinishedWorkoutIds.Union(failedMergeIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var finished = filteredWorkouts.Where(w => w.Workout?.Id is not null && !notDone.Contains(w.Workout.Id)).ToLookup(w => emptyIds.Contains(w.Workout.Id), SyncedWorkoutInfo.From);
			response.SyncedWorkouts = finished[false].ToList();
			response.EmptyWorkouts = finished[true].ToList();

			await _syncedWorkoutsDb.MarkSyncedAsync(syncedWorkoutIds);
			return response;
		}

		public async Task<ICollection<GarminEnrichmentResult>> PreviewMergeAsync(IEnumerable<string> workoutIds)
		{
			using var tracing = Tracing.Trace($"{nameof(SyncService)}.{nameof(PreviewMergeAsync)}");

			var recentWorkouts = workoutIds.Select(w => new Workout() { Id = w }).ToList();

			P2GWorkout[] workouts;
			try
			{
				workouts = await _pelotonService.GetWorkoutDetailsAsync(recentWorkouts);
			}
			catch (Exception e)
			{
				_logger.Error(e, "Failed to download workouts from Peloton for merge preview.");
				return new List<GarminEnrichmentResult>();
			}

			return await _enrichmentService.PreviewAsync(workouts);
		}

		/// <summary>
		/// A rowing class taken without a rower connected to Peloton: uploading it would add an empty activity to Garmin.
		/// </summary>
		private static bool IsEmptyRow(P2GWorkout workout)
		{
			return workout.Workout?.Id is not null
				&& workout.WorkoutType == WorkoutType.Rowing
				&& workout.WorkoutSamples is { } samples
				&& !(workout.Workout.Total_Work > 0)
				&& !(samples.Summaries?.Any(s => s.Value > 0) ?? false)
				&& !(samples.Metrics?.Any(m => m.Values?.Any(v => v > 0) ?? false) ?? false);
		}

		/// <summary>Keeps workouts from being uploaded. File names start with the ID of one of the workouts in them.</summary>
		private void RemoveUploadFiles(IEnumerable<string> workoutIds, Settings settings)
		{
			var idParts = workoutIds.SelectMany(StackedWorkoutsCalculator.GetConstituentWorkoutIds).ToList();
			if (idParts.Count == 0 || !_fileHandler.DirExists(settings.App.UploadDirectory))
				return;

			foreach (var file in Directory.GetFiles(settings.App.UploadDirectory))
			{
				var fileName = Path.GetFileName(file);
				if (idParts.Any(part => fileName.StartsWith(part, StringComparison.OrdinalIgnoreCase)))
				{
					_logger.Debug("Skipping upload for workout file: {File}", fileName);
					File.Delete(file);
				}
			}
		}

		/// <summary>
		/// A workout must not be marked synced if its upload file was not produced, or it is never retried.
		/// A failure in a non-upload format only counts when nothing converted at all.
		/// </summary>
		private static bool ShouldRetryConversion(IEnumerable<ConvertStatus> statuses)
		{
			var failures = statuses.Where(s => s.Result == ConversionResult.Failed).ToList();
			return failures.Any(s => s.IsUploadFormat)
				|| (failures.Count > 0 && statuses.All(s => s.Result != ConversionResult.Success));
		}

		private const int SyncDelayMinutes = 30;

		private IEnumerable<string> FilterToCompletedWorkoutIds(ICollection<Workout> workouts)
		{
			var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			return workouts?
					.Where(w =>
					{
						if (w.Status != "COMPLETE")
						{
							_logger.Debug("Skipping in progress workout. {@WorkoutId} {@WorkoutStatus} {@WorkoutType} {@WorkoutTitle}", w.Id, w.Status, w.Fitness_Discipline, w.Title);
							return false;
						}

						if (w.End_Time.HasValue)
						{
							var elapsedMinutes = (nowUnix - w.End_Time.Value) / 60.0;
							if (elapsedMinutes < SyncDelayMinutes)
							{
								_logger.Information("Skipping recent workout {WorkoutId} — ended {Elapsed:F0} min ago, waiting {Delay} min for Garmin watch sync", w.Id, elapsedMinutes, SyncDelayMinutes);
								return false;
							}
						}

						return true;
					})
					.Select(r => r.Id) ?? new List<string>();
		}

		private async Task<SyncResult> SyncWithWorkoutLoaderAsync(Func<Task<ServiceResult<ICollection<Workout>>>> loader, ICollection<WorkoutType>? exclude, bool forceStackClasses = false)
		{
			using var activity = Tracing.Trace($"{nameof(SyncService)}.{nameof(SyncAsync)}.SyncWithWorkoutLoaderAsync");

			_logger.Information("Sync started.");

			ICollection<Workout> recentWorkouts;
			var syncTime = await _db.GetSyncStatusAsync();
			var settings = await _settingsService.GetSettingsAsync();
			syncTime.LastSyncTime = DateTime.Now;

			async Task<SyncResult> FailAsync(string errorMessage, string userMessage, Exception? exception)
			{
				_logger.Error(exception, "{Message}", errorMessage);
				activity?.AddTag("exception.message", exception?.Message);
				activity?.AddTag("exception.stacktrace", exception?.StackTrace);

				syncTime.SyncStatus = Status.UnHealthy;
				syncTime.LastErrorMessage = errorMessage;
				await _db.UpsertSyncStatusAsync(syncTime);

				var response = new SyncResult();
				response.SyncSuccess = false;
				response.PelotonDownloadSuccess = false;
				response.Errors.Add(new ServiceError() { Message = userMessage });
				return response;
			}

			try
			{
				var recentWorkoutsServiceResult = await loader();
				if (!recentWorkoutsServiceResult.Successful)
				{
					// Stop here: carrying on would report success, and calls Peloton again when it may just have refused the sign-in.
					var errorMessage = $"Failed to fetch workouts from Peloton: {recentWorkoutsServiceResult.Error?.Message}";
					return await FailAsync(errorMessage, errorMessage, recentWorkoutsServiceResult.Error?.Exception);
				}
				recentWorkouts = recentWorkoutsServiceResult.Result;
			}
			catch (ArgumentException ae)
			{
				var errorMessage = $"Failed to fetch workouts from Peloton: {ae.Message}";
				return await FailAsync(errorMessage, errorMessage, ae);
			}
			catch (Exception ex)
			{
				const string errorMessage = "Failed to fetch workouts from Peloton.";
				return await FailAsync(errorMessage, $"{errorMessage} Check logs for more details.", ex);
			}

			var completedWorkouts = FilterToCompletedWorkoutIds(recentWorkouts);

			var syncedIds = await _syncedWorkoutsDb.GetSyncedWorkoutIdsAsync() ?? new HashSet<string>();
			var unsynced = completedWorkouts.Where(id => !syncedIds.Contains(id)).ToList();

			var completedWorkoutsCount = unsynced.Count;
			_logger.Information("Found {@NumWorkouts} completed workouts ({@Skipped} already synced, skipping).",
				completedWorkoutsCount, completedWorkouts.Count() - completedWorkoutsCount);
			activity?.AddTag("workouts.completed", completedWorkoutsCount);

			var result = await SyncAsync(unsynced, settings.Peloton.ExcludeWorkoutTypes, forceStackClasses);

			if (result.SyncSuccess)
			{
				syncTime.LastSuccessfulSyncTime = DateTime.Now;
				_logger.Information("Sync completed successfully.");
			}
			else
			{
				_logger.Warning("Sync completed with errors. Check logs above for details.");
			}

			await _db.UpsertSyncStatusAsync(syncTime);

			return result;
		}
	}
}
