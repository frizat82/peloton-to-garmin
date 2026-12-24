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

	public RowTargetsController(IRowTargetsService rowTargets)
	{
		_rowTargets = rowTargets;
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
}
