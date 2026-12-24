using Api.Contract;
using Garmin;
using Garmin.Database;
using Garmin.Dto;
using Microsoft.AspNetCore.Mvc;
using Serilog;
using Sync;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Api.Controllers;

[ApiController]
[Route("api/garminmerge")]
[Produces("application/json")]
[Consumes("application/json")]
public class GarminMergeController : Controller
{
	private readonly IGarminMergeDb _mergeDb;
	private readonly ISyncService _syncService;
	private readonly IGarminActivityEnrichmentService _enrichmentService;

	public GarminMergeController(IGarminMergeDb mergeDb, ISyncService syncService, IGarminActivityEnrichmentService enrichmentService)
	{
		_mergeDb = mergeDb;
		_syncService = syncService;
		_enrichmentService = enrichmentService;
	}

	/// <summary>
	/// Returns recent merge records (Peloton workouts that were merged into existing Garmin activities).
	/// </summary>
	/// <response code="200">Returns the list of merge records.</response>
	[HttpGet]
	[ProducesResponseType(typeof(GarminMergeGetResponse), StatusCodes.Status200OK)]
	public async Task<ActionResult<GarminMergeGetResponse>> GetAsync()
	{
		var records = await _mergeDb.GetRecentAsync();
		var response = new GarminMergeGetResponse
		{
			Records = records.Select(r => new GarminMergeRecordDto
			{
				PelotonWorkoutId = r.PelotonWorkoutId,
				PelotonWorkoutTitle = r.PelotonWorkoutTitle,
				GarminActivityId = r.GarminActivityId,
				ResultActivityId = r.ResultActivityId,
				MergedAt = r.MergedAt,
				Source = r.Source == MergeSource.Manual ? MergeSourceDto.Manual : MergeSourceDto.Auto,
				Status = r.Status switch
				{
					MergeStatus.OriginalRestored => MergeStatusDto.OriginalRestored,
					MergeStatus.RestoreFailed => MergeStatusDto.RestoreFailed,
					_ => MergeStatusDto.Success,
				},
				StatusDetail = r.StatusDetail,
			}).ToList()
		};
		return Ok(response);
	}

	/// <summary>
	/// Manually triggers a merge for a specific Peloton workout into an existing Garmin activity.
	/// Re-runs the full sync for this workout ID, which will attempt enrichment and fall back to upload if no match is found.
	/// </summary>
	/// <response code="200">Merge attempted. See Success and Message for result.</response>
	/// <response code="400">Invalid request.</response>
	/// <summary>
	/// Previews which of the given Peloton workout IDs would match an existing Garmin device activity.
	/// No changes are made.
	/// </summary>
	/// <response code="200">Returns proposed matches for each workout.</response>
	/// <response code="400">Invalid request.</response>
	[HttpPost("preview")]
	[ProducesResponseType(typeof(GarminMergePreviewResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(typeof(Contract.ErrorResponse), StatusCodes.Status400BadRequest)]
	public async Task<ActionResult<GarminMergePreviewResponse>> PreviewAsync([FromBody] GarminMergePreviewRequest request)
	{
		if (request?.WorkoutIds == null || !request.WorkoutIds.Any())
			return BadRequest(new Contract.ErrorResponse("WorkoutIds is required."));

		var results = await _syncService.PreviewMergeAsync(request.WorkoutIds);

		var response = new GarminMergePreviewResponse
		{
			Items = results.Select(r => new GarminMergePreviewItem
			{
				PelotonWorkoutId = r.PelotonWorkoutId,
				PelotonWorkoutTitle = r.PelotonWorkoutTitle,
				GarminActivityId = r.HasMatch ? r.GarminActivityId : null,
				GarminActivityName = r.GarminActivityName,
				GarminActivityStartTimeUtc = r.GarminActivityStartTimeUtc,
				MatchDeltaSeconds = r.HasMatch ? r.MatchDeltaSeconds : null,
				HasMatch = r.HasMatch,
			}).ToList()
		};

		return Ok(response);
	}

	/// <summary>
	/// Lists original watch FIT files backed up before FIT merge operations.
	/// </summary>
	[HttpGet("fit-backups")]
	[ProducesResponseType(typeof(FitBackupListResponse), StatusCodes.Status200OK)]
	public ActionResult<FitBackupListResponse> GetFitBackups()
	{
		var backups = GarminActivityEnrichmentService.ListFitBackups();
		return Ok(new FitBackupListResponse
		{
			Items = backups.Select(b => new FitBackupItem
			{
				FileName = b.FileName,
				SizeBytes = b.SizeBytes,
				CreatedUtc = b.CreatedUtc,
			}).ToList()
		});
	}

	/// <summary>
	/// Downloads a specific backed-up original watch FIT file by filename.
	/// </summary>
	[HttpGet("fit-backups/{fileName}")]
	[Produces("application/octet-stream")]
	public ActionResult DownloadFitBackup(string fileName)
	{
		// Prevent path traversal
		if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(".."))
			return BadRequest();

		var dir = GarminActivityEnrichmentService.GetFitBackupDirectory();
		var fullPath = Path.Join(dir, fileName);

		if (!System.IO.File.Exists(fullPath))
			return NotFound();

		var bytes = System.IO.File.ReadAllBytes(fullPath);
		return File(bytes, "application/octet-stream", fileName);
	}

	/// <summary>
	/// Uploads a backed-up watch FIT file directly to Garmin Connect.
	/// Used to restore an activity that was deleted during a failed merge.
	/// </summary>
	[HttpPost("fit-backups/{fileName}/upload-to-garmin")]
	[ProducesResponseType(typeof(FitBackupUploadResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(typeof(Contract.ErrorResponse), StatusCodes.Status404NotFound)]
	[ProducesResponseType(typeof(Contract.ErrorResponse), StatusCodes.Status500InternalServerError)]
	public async Task<ActionResult<FitBackupUploadResponse>> UploadFitBackupToGarminAsync(string fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(".."))
			return BadRequest(new Contract.ErrorResponse("Invalid file name."));

		try
		{
			var success = await _enrichmentService.UploadFitBackupToGarminAsync(fileName);
			if (!success)
				return Ok(new FitBackupUploadResponse { Success = false, Message = "Not authenticated with Garmin. Check your credentials." });

			return Ok(new FitBackupUploadResponse { Success = true, Message = "Activity uploaded to Garmin successfully." });
		}
		catch (FileNotFoundException)
		{
			return NotFound(new Contract.ErrorResponse($"Backup file '{fileName}' not found."));
		}
		catch (Exception e)
		{
			Log.Error(e, "Failed to upload FIT backup {FileName} to Garmin", fileName);
			return StatusCode(StatusCodes.Status500InternalServerError, new Contract.ErrorResponse($"Upload failed: {e.Message}"));
		}
	}

	[HttpPost]
	[ProducesResponseType(typeof(GarminMergePostResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(typeof(Contract.ErrorResponse), StatusCodes.Status400BadRequest)]
	public async Task<ActionResult<GarminMergePostResponse>> PostAsync([FromBody] GarminMergePostRequest request)
	{
		if (string.IsNullOrWhiteSpace(request?.WorkoutId))
			return BadRequest(new Contract.ErrorResponse("WorkoutId is required."));

		try
		{
			var syncResult = await _syncService.SyncAsync(new[] { request.WorkoutId });

			if (!syncResult.SyncSuccess)
			{
				var errorMessage = syncResult.Errors?.FirstOrDefault()?.Message ?? "Sync failed. Check logs for details.";
				return Ok(new GarminMergePostResponse { Success = false, Message = errorMessage });
			}

			var mergeResult = syncResult.MergeResults.FirstOrDefault(r => r.PelotonWorkoutId == request.WorkoutId);
			if (mergeResult is not null)
			{
				if (mergeResult.MergeStatus == MergeStatus.OriginalRestored)
					return Ok(new GarminMergePostResponse { Success = false, Message = $"Merge failed — original activity restored. {mergeResult.StatusDetail}" });
				if (mergeResult.MergeStatus == MergeStatus.NotMerged)
					return Ok(new GarminMergePostResponse { Success = false, Message = $"Merge failed. Nothing was changed in Garmin. {mergeResult.StatusDetail}" });
				if (mergeResult.MergeStatus == MergeStatus.RestoreFailed)
					return Ok(new GarminMergePostResponse { Success = false, Message = $"Merge failed and restore also failed. {mergeResult.StatusDetail}" });
				return Ok(new GarminMergePostResponse { Success = true, Message = "Workout merged into existing Garmin activity." });
			}

			if (syncResult.EmptyWorkouts.Count > 0)
				return Ok(new GarminMergePostResponse { Success = false, Message = $"No matching Garmin activity found. {SyncResult.EmptyWorkoutMessage} {syncResult.EmptyWorkouts.First().Title}" });
			if (syncResult.Errors.Count > 0)
				return Ok(new GarminMergePostResponse { Success = false, Message = syncResult.Errors.First().Message });

			return Ok(new GarminMergePostResponse { Success = true, Message = "No matching Garmin activity found. Workout uploaded as new activity." });
		}
		catch (Exception e)
		{
			return StatusCode(StatusCodes.Status500InternalServerError, new Contract.ErrorResponse($"Unexpected error: {e.Message}"));
		}
	}
}
