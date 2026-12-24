using Common.Dto;
using Peloton.Dto;

namespace Api.Service.Helpers;

public static class PelotonErrors
{
	/// <summary>Shows the user Peloton problems they can fix themselves, and <paramref name="message"/> for anything else.</summary>
	public static ServiceError ToServiceError(Exception e, string message)
	{
		// Peloton throws ArgumentException when no email or password is configured.
		var userCanFix = e is PelotonAuthenticationError or ArgumentException;
		return new ServiceError
		{
			Exception = e,
			IsServerException = !userCanFix,
			Message = userCanFix ? e.Message : $"{message} See logs for more details.",
		};
	}
}
