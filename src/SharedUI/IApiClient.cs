using Api.Contract;
using Common.Dto;
using Flurl.Http;

namespace SharedUI;
public interface IApiClient
{
	Task<PelotonWorkoutsGetResponse> PelotonWorkoutsGetAsync(PelotonWorkoutsGetRequest request);
	Task<PelotonWorkoutsGetAllResponse> PelotonWorkoutsGetAsync(PelotonWorkoutsGetAllRequest request);

	Task<SettingsGetResponse> SettingsGetAsync();
	Task<Common.Dto.App> SettingsAppPostAsync(Common.Dto.App appSettings);
	Task<Format> SettingsFormatPostAsync(Format formatSettings);
	Task<SettingsPelotonGetResponse> SettingsPelotonPostAsync(SettingsPelotonPostRequest pelotonSettings);
	Task<SettingsGarminGetResponse> SettingsGarminPostAsync(SettingsGarminPostRequest garminSettings);
	Task<SettingsNotificationsGetResponse> SettingsNotificationsPostAsync(SettingsNotificationsPostRequest notificationSettings);

	Task<SyncGetResponse> SyncGetAsync();
	Task<SyncPostResponse> SyncPostAsync(SyncPostRequest syncPostRequest);

	Task<SystemInfoGetResponse> SystemInfoGetAsync(SystemInfoGetRequest systemInfoGetRequest);
	Task<SystemInfoLogsGetResponse> SystemInfoGetLogsAsync();
	Task<LogLevelPostResponse> LogLevelPostAsync(LogLevelPostRequest request);

	Task<ProgressGetResponse> GetAnnualProgressAsync();

	Task<GarminAuthenticationGetResponse> GetGarminAuthenticationAsync();
	Task<IFlurlResponse> SignInToGarminAsync();
	Task SendGarminMfaTokenAsync(GarminAuthenticationMfaTokenPostRequest request);

	Task<TrainingStateGetResponse> TrainingGetAsync();

	Task<RowTargetsGetResponse> RowTargetsGetLiveAsync();
	Task<RowReportGetResponse> RowReportGetAsync();
	Task RowPaceLevelPostAsync(RowPaceLevelPostRequest request);

	Task<GarminMergeGetResponse> GarminMergeGetAsync();
	Task<GarminMergePostResponse> GarminMergePostAsync(GarminMergePostRequest request);
	Task<GarminMergePreviewResponse> GarminMergePreviewAsync(GarminMergePreviewRequest request);
	Task<FitBackupListResponse> GetFitBackupsAsync();
	Task<byte[]> DownloadFitBackupAsync(string fileName);
	Task<FitBackupUploadResponse> UploadFitBackupToGarminAsync(string fileName);
}

public class ApiClientException : Exception
{
	public ApiClientException(string? message, Exception innerException) : base(message, innerException) { }
	public ApiClientException(ErrorResponse error) : base(error.Message, error.Exception) { }
}

public class SyncTimeoutException : Exception
{
	public SyncTimeoutException(string? message, Exception innerException) : base(message, innerException) { }
}
