using Api.Contract;
using Common;
using Common.Dto;
using Flurl;
using Flurl.Http;
using SharedUI;

namespace WebUI;

public class ApiClient : IApiClient
{
	private string _apiUrl;

	public ApiClient(string apiUrl)
	{
		_apiUrl = apiUrl;
	}

	public async Task<PelotonWorkoutsGetResponse> PelotonWorkoutsGetAsync(PelotonWorkoutsGetRequest request)
	{
		try
		{
			return await $"{_apiUrl}/api/peloton/workouts"
						.SetQueryParams(request)
						.GetJsonAsync<PelotonWorkoutsGetResponse>();

		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SettingsGetResponse> SettingsGetAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/settings"
				.GetJsonAsync<SettingsGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<Common.Dto.App> SettingsAppPostAsync(Common.Dto.App appSettings)
	{
		try
		{
			return await $"{_apiUrl}/api/settings/app"
				.PostJsonAsync(appSettings)
				.ReceiveJson<Common.Dto.App>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<Format> SettingsFormatPostAsync(Format formatSettings)
	{
		try
		{
			return await $"{_apiUrl}/api/settings/format"
				.PostJsonAsync(formatSettings)
				.ReceiveJson<Format>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SettingsNotificationsGetResponse> SettingsNotificationsPostAsync(SettingsNotificationsPostRequest notificationSettings)
	{
		try
		{
			return await $"{_apiUrl}/api/settings/notifications"
				.PostJsonAsync(notificationSettings)
				.ReceiveJson<SettingsNotificationsGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SettingsPelotonGetResponse> SettingsPelotonPostAsync(SettingsPelotonPostRequest pelotonSettings)
	{
		try
		{
			return await $"{_apiUrl}/api/settings/peloton"
				.PostJsonAsync(pelotonSettings)
				.ReceiveJson<SettingsPelotonGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SettingsGarminGetResponse> SettingsGarminPostAsync(SettingsGarminPostRequest garminSettings)
	{
		try
		{
			return await $"{_apiUrl}/api/settings/garmin"
				.PostJsonAsync(garminSettings)
				.ReceiveJson<SettingsGarminGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SyncGetResponse> SyncGetAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/sync"
				.GetJsonAsync<SyncGetResponse>();
		}
		catch (FlurlHttpTimeoutException te)
		{
			throw new SyncTimeoutException(te.Message, te);
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SyncPostResponse> SyncPostAsync(SyncPostRequest syncPostRequest)
	{
		try
		{
			return await $"{_apiUrl}/api/sync"
				.WithTimeout(30)
				.PostJsonAsync(syncPostRequest)
				.ReceiveJson<SyncPostResponse>();
		}
		catch (FlurlHttpTimeoutException te)
		{
			throw new SyncTimeoutException(te.Message, te);
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<SystemInfoGetResponse> SystemInfoGetAsync(SystemInfoGetRequest systemInfoGetRequest)
	{
		try
		{
			return await $"{_apiUrl}/api/systemInfo"
				.SetQueryParams(systemInfoGetRequest)
				.GetJsonAsync<SystemInfoGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<LogLevelPostResponse> LogLevelPostAsync(LogLevelPostRequest request)
	{
		try
		{
			return await $"{_apiUrl}/api/systemInfo/logLevel"
				.SetQueryParams(request)
				.PostJsonAsync(request)
				.ReceiveJson<LogLevelPostResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<PelotonWorkoutsGetAllResponse> PelotonWorkoutsGetAsync(PelotonWorkoutsGetAllRequest request)
	{
		try
		{
			return await $"{_apiUrl}/api/peloton/workouts/all"
				.SetQueryParams(request)
				.GetJsonAsync<PelotonWorkoutsGetAllResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<ProgressGetResponse> GetAnnualProgressAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/pelotonannualchallenge/progress"
				.GetJsonAsync<ProgressGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<GarminAuthenticationGetResponse> GetGarminAuthenticationAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/garminauthentication"
				.GetJsonAsync<GarminAuthenticationGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public Task<IFlurlResponse> SignInToGarminAsync()
	{
		return $"{_apiUrl}/api/garminauthentication/signin"
			.PostAsync();
	}

	public async Task SendGarminMfaTokenAsync(GarminAuthenticationMfaTokenPostRequest request)
	{
		try
		{
			await $"{_apiUrl}/api/garminauthentication/mfaToken"
			.PostJsonAsync(request);
		}
		catch (FlurlHttpException e) when (e.StatusCode is StatusCodes.Status400BadRequest)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
		catch (Exception e)
		{
			throw new ApiClientException($"Failed to submit Garmin MFA Code - {e.Message} - See logs for details.", e);
		}
	}

	public async Task<SystemInfoLogsGetResponse> SystemInfoGetLogsAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/systemInfo/logs"
				.GetJsonAsync<SystemInfoLogsGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<TrainingStateGetResponse> TrainingGetAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/training"
				.GetJsonAsync<TrainingStateGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<RowReportGetResponse> RowReportGetAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/rowtargets/report"
				.WithTimeout(60)
				.GetJsonAsync<RowReportGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task RowPaceLevelPostAsync(RowPaceLevelPostRequest request)
	{
		try
		{
			await $"{_apiUrl}/api/rowtargets/pacelevel"
				.WithTimeout(30)
				.PostJsonAsync(request);
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<RowTargetsGetResponse> RowTargetsGetLiveAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/rowtargets/live"
				.WithTimeout(30)
				.GetJsonAsync<RowTargetsGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<GarminMergeGetResponse> GarminMergeGetAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge"
				.GetJsonAsync<GarminMergeGetResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<GarminMergePreviewResponse> GarminMergePreviewAsync(GarminMergePreviewRequest request)
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge/preview"
				.WithTimeout(30)
				.PostJsonAsync(request)
				.ReceiveJson<GarminMergePreviewResponse>();
		}
		catch (FlurlHttpTimeoutException te)
		{
			throw new SyncTimeoutException(te.Message, te);
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<GarminMergePostResponse> GarminMergePostAsync(GarminMergePostRequest request)
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge"
				.WithTimeout(30)
				.PostJsonAsync(request)
				.ReceiveJson<GarminMergePostResponse>();
		}
		catch (FlurlHttpTimeoutException te)
		{
			throw new SyncTimeoutException(te.Message, te);
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<FitBackupListResponse> GetFitBackupsAsync()
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge/fit-backups"
				.GetJsonAsync<FitBackupListResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<byte[]> DownloadFitBackupAsync(string fileName)
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge/fit-backups/{Uri.EscapeDataString(fileName)}"
				.GetBytesAsync();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}

	public async Task<FitBackupUploadResponse> UploadFitBackupToGarminAsync(string fileName)
	{
		try
		{
			return await $"{_apiUrl}/api/garminmerge/fit-backups/{Uri.EscapeDataString(fileName)}/upload-to-garmin"
				.PostJsonAsync(new { })
				.ReceiveJson<FitBackupUploadResponse>();
		}
		catch (FlurlHttpException e)
		{
			var error = await e.GetResponseJsonAsync<ErrorResponse>();
			throw new ApiClientException(error?.Message, e);
		}
	}
}
