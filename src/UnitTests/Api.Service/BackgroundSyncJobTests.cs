using Api.Service;
using Common.Dto;
using Common.Service;
using FluentAssertions;
using Garmin.Auth;
using Moq;
using Moq.AutoMock;
using NUnit.Framework;
using Sync;
using Sync.Database;
using Sync.Dto;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace UnitTests.Api.Service;

public class BackgroundSyncJobTests
{
	private static (AutoMocker Mocker, BackgroundSyncJob Job) CreateJob()
	{
		var mocker = new AutoMocker();
		mocker.GetMock<ISyncStatusDb>()
			.Setup(x => x.GetSyncStatusAsync())
			.ReturnsAsync(() => new SyncServiceStatus());

		var job = new BackgroundSyncJob(
			mocker.Get<ISettingsService>(),
			mocker.Get<ISyncStatusDb>(),
			mocker.Get<ISyncService>(),
			mocker.Get<IGarminAuthenticationService>(),
			mocker.Get<IHttpClientFactory>(),
			mocker.Get<ISyncedWorkoutsDb>())
		{
			StepInterval = TimeSpan.FromMilliseconds(10),
		};

		return (mocker, job);
	}

	private static async Task WaitUntilAsync(Func<bool> condition)
	{
		var sw = Stopwatch.StartNew();
		while (!condition() && sw.Elapsed < TimeSpan.FromSeconds(5))
			await Task.Delay(10);
	}

	[Test]
	public async Task When_SettingsLookupThrows_Should_KeepPolling_InsteadOfStoppingTheHost()
	{
		var (mocker, job) = CreateJob();
		var calls = 0;
		mocker.GetMock<ISettingsService>()
			.Setup(x => x.GetSettingsAsync())
			.ReturnsAsync(() =>
			{
				if (Interlocked.Increment(ref calls) == 1)
					throw new InvalidOperationException("settings db unavailable");
				return new Settings();
			});

		await job.StartAsync(CancellationToken.None);
		await WaitUntilAsync(() => Volatile.Read(ref calls) >= 3);
		await job.StopAsync(CancellationToken.None);

		Volatile.Read(ref calls).Should().BeGreaterThanOrEqualTo(3);
		job.ExecuteTask!.IsFaulted.Should().BeFalse();
	}

	[Test]
	public async Task When_WaitingForNextSync_Should_StopPromptly_OnShutdown()
	{
		var (mocker, job) = CreateJob();
		var settings = new Settings();
		settings.App.EnablePolling = true;
		settings.App.PollingIntervalSeconds = 3600;
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettingsAsync()).ReturnsAsync(settings);

		var synced = new TaskCompletionSource();
		mocker.GetMock<ISyncService>()
			.Setup(x => x.SyncAsync(It.IsAny<int>(), It.IsAny<bool>()))
			.ReturnsAsync(() =>
			{
				synced.TrySetResult();
				return new SyncResult() { SyncSuccess = true };
			});

		await job.StartAsync(CancellationToken.None);
		await synced.Task.WaitAsync(TimeSpan.FromSeconds(5));

		var sw = Stopwatch.StartNew();
		await job.StopAsync(CancellationToken.None);

		sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
		job.ExecuteTask!.IsCompleted.Should().BeTrue();
	}

	[TestCase(3600, true, TestName = "When_SyncThrows_Should_StillWaitForThePollingInterval")]
	[TestCase(0, false, TestName = "When_PollingIntervalIsZero_Should_NotSyncBackToBack")]
	public async Task Should_NotSyncInATightLoop(int pollingIntervalSeconds, bool syncThrows)
	{
		var (mocker, job) = CreateJob();
		var settings = new Settings();
		settings.App.EnablePolling = true;
		settings.App.PollingIntervalSeconds = pollingIntervalSeconds;
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettingsAsync()).ReturnsAsync(settings);

		var syncCalls = 0;
		mocker.GetMock<ISyncService>()
			.Setup(x => x.SyncAsync(It.IsAny<int>(), It.IsAny<bool>()))
			.ReturnsAsync(() =>
			{
				Interlocked.Increment(ref syncCalls);
				if (syncThrows) throw new InvalidOperationException("sync blew up");
				return new SyncResult() { SyncSuccess = true };
			});

		await job.StartAsync(CancellationToken.None);
		await WaitUntilAsync(() => Volatile.Read(ref syncCalls) >= 1);
		await Task.Delay(200);
		await job.StopAsync(CancellationToken.None);

		Volatile.Read(ref syncCalls).Should().Be(1);
		job.ExecuteTask!.IsFaulted.Should().BeFalse();
	}

	/// <summary>A sync can succeed while some workouts fail. The notification has to say so.</summary>
	[Test]
	public async Task When_SomeWorkoutsFail_Should_NotifyWithTheErrors()
	{
		var (mocker, job) = CreateJob();
		var settings = new Settings();
		settings.App.EnablePolling = true;
		settings.App.PollingIntervalSeconds = 3600;
		settings.Notifications.DiscordWebhookUrl = "https://discord.test/webhook";
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettingsAsync()).ReturnsAsync(settings);
		var webhook = new RecordingHandler();
		mocker.GetMock<IHttpClientFactory>().Setup(x => x.CreateClient(It.IsAny<string>())).Returns(new HttpClient(webhook));
		var result = new SyncResult() { SyncSuccess = true };
		result.Errors.Add(new ServiceError() { Message = "Failed to download workout 1" });
		mocker.GetMock<ISyncService>().Setup(x => x.SyncAsync(It.IsAny<int>(), It.IsAny<bool>())).ReturnsAsync(result);

		await job.StartAsync(CancellationToken.None);
		var message = await webhook.Message.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await job.StopAsync(CancellationToken.None);

		message.Should().Contain("Failed to download workout 1");
	}

	private static (AutoMocker Mocker, BackgroundSyncJob Job, RecordingHandler Webhook, Settings Settings) CreateNotifyingJob()
	{
		var (mocker, job) = CreateJob();
		var settings = new Settings();
		settings.App.EnablePolling = true;
		settings.App.PollingIntervalSeconds = 3600;
		settings.Notifications.DiscordWebhookUrl = "https://discord.test/webhook";
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettingsAsync()).ReturnsAsync(settings);
		var webhook = new RecordingHandler();
		mocker.GetMock<IHttpClientFactory>().Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(webhook, disposeHandler: false));
		return (mocker, job, webhook, settings);
	}

	[Test]
	public async Task When_GarminNeedsSigningIn_Should_WarnOnce()
	{
		var (mocker, job, webhook, settings) = CreateNotifyingJob();
		settings.Garmin.TwoStepVerificationEnabled = true;
		var checks = 0;
		mocker.GetMock<IGarminAuthenticationService>().Setup(x => x.GarminAuthTokenExistsAndIsValidAsync())
			.ReturnsAsync(() => { Interlocked.Increment(ref checks); return false; });

		await job.StartAsync(CancellationToken.None);
		await WaitUntilAsync(() => Volatile.Read(ref checks) >= 4);
		await job.StopAsync(CancellationToken.None);

		webhook.Messages.Should().ContainSingle().Which.Should().Contain("Garmin needs you to sign in again");
	}

	[TestCase(6, 5, null, true, 1, TestName = "Quiet_Warns_AfterTheConfiguredDays")]
	[TestCase(4, 5, null, true, 0, TestName = "Quiet_DoesNotWarn_BeforeTheConfiguredDays")]
	[TestCase(60, int.MaxValue, null, true, 0, TestName = "Quiet_CopesWithAHugeNumberOfDays")]
	[TestCase(60, 0, null, true, 0, TestName = "Quiet_DoesNotWarn_WhenTurnedOff")]
	[TestCase(6, 5, 1, true, 0, TestName = "Quiet_DoesNotWarn_TwiceForTheSameBreak")]
	[TestCase(6, 5, 30, true, 1, TestName = "Quiet_Warns_AgainForANewBreak")]
	[TestCase(6, 5, null, false, 0, TestName = "Quiet_DoesNotWarn_WhenTheSyncFailed")]
	public async Task QuietWarning(int daysSinceSynced, int quietDays, int? daysSinceWarned, bool syncSuccess, int expected)
	{
		var (mocker, job, webhook, settings) = CreateNotifyingJob();
		settings.Notifications.NotifyAfterQuietDays = quietDays;
		var status = new SyncServiceStatus { QuietWarningSentAt = daysSinceWarned is { } days ? DateTime.UtcNow.AddDays(-days) : null };
		mocker.GetMock<ISyncStatusDb>().Setup(x => x.GetSyncStatusAsync()).ReturnsAsync(status);
		mocker.GetMock<ISyncedWorkoutsDb>().Setup(x => x.GetLastSyncedAt()).Returns(DateTime.UtcNow.AddDays(-daysSinceSynced));
		var syncs = 0;
		mocker.GetMock<ISyncService>().Setup(x => x.SyncAsync(It.IsAny<int>(), It.IsAny<bool>()))
			.ReturnsAsync(() => { Interlocked.Increment(ref syncs); return new SyncResult { SyncSuccess = syncSuccess }; });

		await job.StartAsync(CancellationToken.None);
		await WaitUntilAsync(() => Volatile.Read(ref syncs) >= 1);
		await job.StopAsync(CancellationToken.None);

		webhook.Messages.Count(m => m.Contains("No new workouts have synced since")).Should().Be(expected);
		(status.QuietWarningSentAt > DateTime.UtcNow.AddMinutes(-1)).Should().Be(expected == 1, "the next sync must know it was sent");
	}

	private class RecordingHandler : HttpMessageHandler
	{
		public TaskCompletionSource<string> Message { get; } = new();
		public ConcurrentQueue<string> Messages { get; } = new();

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var message = await request.Content!.ReadAsStringAsync(cancellationToken);
			Messages.Enqueue(message);
			Message.TrySetResult(message);
			return new HttpResponseMessage();
		}
	}
}
