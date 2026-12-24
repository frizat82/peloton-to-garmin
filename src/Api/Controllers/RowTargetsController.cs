using Api.Contract;
using Api.Service;
using Api.Service.Helpers;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Produces("application/json")]
[Consumes("application/json")]
public class RowTargetsController : Controller
{
	private readonly IRowTargetsService _rowTargets;
	private readonly IRowReportService _rowReport;

	public RowTargetsController(IRowTargetsService rowTargets, IRowReportService rowReport)
	{
		_rowTargets = rowTargets;
		_rowReport = rowReport;
	}

	/// <summary>
	/// Returns the pace and stroke rate targets for the Peloton rowing class you are taking right now.
	/// </summary>
	/// <response code="200">The class plan, or a status saying there is none.</response>
	/// <response code="400">Peloton sign-in failed or isn't set up.</response>
	/// <response code="500">Unhandled exception.</response>
	[HttpGet]
	[Route("api/rowtargets/live")]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status500InternalServerError)]
	public async Task<ActionResult<RowTargetsGetResponse>> GetLiveAsync()
	{
		var result = await _rowTargets.GetLiveTargetsAsync();

		if (result.IsErrored())
			return result.GetResultForError();

		return Ok(result.Result);
	}

	/// <summary>
	/// Compares your last rowing classes to their pace targets, and suggests another pace level when one fits clearly better.
	/// </summary>
	/// <response code="200">The report. It is empty when there are no recent classes with targets.</response>
	/// <response code="400">Peloton sign-in failed or isn't set up.</response>
	/// <response code="500">Unhandled exception.</response>
	[HttpGet]
	[Route("api/rowtargets/report")]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status500InternalServerError)]
	public async Task<ActionResult<RowReportGetResponse>> GetReportAsync()
	{
		var result = await _rowReport.GetReportAsync();

		if (result.IsErrored())
			return result.GetResultForError();

		return Ok(result.Result);
	}

	/// <summary>
	/// Changes the rowing pace level in your Peloton account.
	/// </summary>
	/// <response code="204">The level was changed.</response>
	/// <response code="400">The level isn't 1-10, or Peloton sign-in failed.</response>
	/// <response code="500">Unhandled exception.</response>
	[HttpPost]
	[Route("api/rowtargets/pacelevel")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
	[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status500InternalServerError)]
	public async Task<ActionResult> PostPaceLevelAsync([FromBody] RowPaceLevelPostRequest request)
	{
		var result = await _rowReport.SetPaceLevelAsync(request.Level);

		if (result.IsErrored())
			return result.GetResultForError();

		_rowTargets.ReloadPlan();
		return NoContent();
	}
}
