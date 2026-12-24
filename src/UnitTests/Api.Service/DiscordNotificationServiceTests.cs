using Api.Service;
using Common.Dto;
using FluentAssertions;
using NUnit.Framework;
using Sync;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UnitTests.Api.Service;

public class DiscordNotificationServiceTests
{
	private static async Task<List<string>> SendAsync(SyncResult result, bool notifyOnSuccess)
	{
		var handler = new Handler();
		await new DiscordNotificationService("https://discord.test/webhook", notifyOnSuccess, new HttpClient(handler)).SendResultAsync(result);
		return handler.Messages;
	}

	private static SyncResult Result(params string[] errors) => new()
	{
		SyncSuccess = true,
		SyncedWorkouts = new List<SyncedWorkoutInfo>
		{
			new("30 min Endurance Row", TimeSpan.FromMinutes(30), 6512.4, "m"),
			new("20 min Ride", TimeSpan.FromMinutes(20), 7.25, "mi"),
			new("10 min Core", TimeSpan.FromMinutes(10)),
		},
		Errors = errors.Select(e => new ServiceError { Message = e }).ToList(),
	};

	[Test]
	public async Task Success_ListsEveryWorkout()
	{
		var result = Result();
		result.EmptyWorkouts.Add(new("15 min Row", TimeSpan.FromMinutes(15)));

		(await SendAsync(result, notifyOnSuccess: true)).Should().Equal(
			"✅ Synced 3 workouts:\n• 30 min Endurance Row (30 min, 6,512 m)\n• 20 min Ride (20 min, 7.25 mi)\n• 10 min Core (10 min)"
			+ "\nNot uploaded, because Peloton recorded no rowing data:\n• 15 min Row (15 min)");
		(await SendAsync(result, notifyOnSuccess: false)).Should().BeEmpty();
	}

	[Test]
	public async Task PartialFailure_IsSent_EvenWhenSuccessIsNot()
	{
		(await SendAsync(Result("Failed to download workout 1"), notifyOnSuccess: false)).Should().ContainSingle()
			.Which.Should().StartWith("⚠️ P2G sync finished with problems:\n• Failed to download workout 1\nSynced 3 workouts:");
	}

	[Test]
	public async Task Failure_AndLongMessages_StayWithinDiscordsLimit()
	{
		var result = Result(new string('x', 3000));
		result.SyncSuccess = false;

		var message = (await SendAsync(result, notifyOnSuccess: false)).Single();
		message.Should().StartWith("❌ P2G sync failed:").And.HaveLength(2000);
	}

	private class Handler : HttpMessageHandler
	{
		public List<string> Messages { get; } = new();

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
			Messages.Add(body.RootElement.GetProperty("content").GetString()!);
			return new HttpResponseMessage(HttpStatusCode.NoContent);
		}
	}
}
