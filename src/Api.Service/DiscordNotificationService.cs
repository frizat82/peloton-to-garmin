using Common.Observe;
using Serilog;
using Sync;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace Api.Service;

public interface IDiscordNotificationService
{
	/// <summary>Reports a finished sync: what was synced, what was skipped and what went wrong.</summary>
	Task SendResultAsync(SyncResult result);
	Task SendFailureAsync(string errorMessage);
	/// <summary>Returns whether Discord accepted the message, so a one-off warning can be tried again.</summary>
	Task<bool> SendWarningAsync(string message);
}

public class DiscordNotificationService : IDiscordNotificationService
{
	/// <summary>Discord rejects longer messages.</summary>
	private const int MaxMessageLength = 2000;

	private static readonly ILogger _logger = LogContext.ForClass<DiscordNotificationService>();
	private readonly string _webhookUrl;
	private readonly bool _notifyOnSuccess;
	private readonly HttpClient _httpClient;

	public DiscordNotificationService(string webhookUrl, bool notifyOnSuccess, HttpClient httpClient)
	{
		_webhookUrl = webhookUrl;
		_notifyOnSuccess = notifyOnSuccess;
		_httpClient = httpClient;
	}

	public async Task SendResultAsync(SyncResult result)
	{
		var errors = Bullets(result.Errors.Select(e => e.Message));
		if (!result.SyncSuccess)
		{
			await SendFailureAsync(errors.Length > 0 ? errors : "Unknown error — check logs.");
			return;
		}

		if (errors.Length == 0 && !_notifyOnSuccess)
			return;

		var message = result.SyncedWorkouts.Count switch
		{
			0 => "No new workouts synced.",
			1 => "Synced 1 workout:",
			var count => $"Synced {count} workouts:",
		};
		message += Bullets(result.SyncedWorkouts);

		if (result.EmptyWorkouts.Count > 0)
			message += $"\n{SyncResult.EmptyWorkoutMessage}{Bullets(result.EmptyWorkouts)}";

		// Problems go first: a long message is cut off at the end.
		await PostAsync(errors.Length > 0
			? $"⚠️ P2G sync finished with problems:{errors}\n{message}"
			: $"✅ {message}");
	}

	public Task SendFailureAsync(string errorMessage) => PostAsync($"❌ P2G sync failed: {errorMessage}");

	public Task<bool> SendWarningAsync(string message) => PostAsync($"⚠️ {message}");

	private static string Bullets<T>(IEnumerable<T> items) => string.Concat(items.Select(i => $"\n• {i}"));

	private async Task<bool> PostAsync(string message)
	{
		if (message.Length > MaxMessageLength)
			message = message[..(MaxMessageLength - 1)] + "…";

		try
		{
			var payload = new { content = message };
			using var response = await _httpClient.PostAsJsonAsync(_webhookUrl, payload);
			if (!response.IsSuccessStatusCode)
				_logger.Warning("Discord webhook returned {StatusCode}", response.StatusCode);
			return response.IsSuccessStatusCode;
		}
		catch (System.Exception e)
		{
			_logger.Warning(e, "Failed to send Discord notification: {Message}", e.Message);
			return false;
		}
	}
}

public class NullDiscordNotificationService : IDiscordNotificationService
{
	public Task SendResultAsync(SyncResult result) => Task.CompletedTask;
	public Task SendFailureAsync(string errorMessage) => Task.CompletedTask;
	public Task<bool> SendWarningAsync(string message) => Task.FromResult(false);
}
