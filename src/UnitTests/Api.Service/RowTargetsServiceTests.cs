using Api.Contract;
using Api.Service;
using Common.Dto.Peloton;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using Peloton;
using Peloton.Dto;
using System;
using System.Threading.Tasks;

namespace UnitTests.Api.Service;

public class RowTargetsServiceTests
{
	private static readonly DateTimeOffset ClassStart = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

	private class Clock : TimeProvider
	{
		public DateTimeOffset Now { get; set; } = ClassStart;
		public override DateTimeOffset GetUtcNow() => Now;
	}

	private static (RowTargetsService Service, Mock<IPelotonApi> Api, Clock Clock) Create(Workout workout)
	{
		var api = new Mock<IPelotonApi>();
		api.Setup(a => a.GetWorkoutsAsync(1, 0)).ReturnsAsync(new PagedPelotonResponse<Workout> { data = workout is null ? Array.Empty<Workout>() : new[] { workout } });
		api.Setup(a => a.GetUserSettingsAsync()).ReturnsAsync(new PelotonUserSettings { Pace_Level = "level_6" });
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(RowClassPlanTests.Ride);
		var clock = new Clock();
		return (new RowTargetsService(api.Object, clock), api, clock);
	}

	private static Workout RowClass(string status = "IN_PROGRESS", FitnessDiscipline discipline = FitnessDiscipline.Caesar) => new()
	{
		Id = "w1",
		Status = status,
		Fitness_Discipline = discipline,
		Start_Time = ClassStart.ToUnixTimeSeconds(),
		Ride = new Ride { Id = "ride1", Title = "20 min Row" },
	};

	[Test]
	public async Task RowClassInProgress_ReturnsPlanAndPosition()
	{
		var (service, _, clock) = Create(RowClass());
		clock.Now = ClassStart.AddSeconds(125);

		var live = (await service.GetLiveTargetsAsync()).Result;

		live.Status.Should().Be(RowTargetsStatus.Active);
		live.ClassTitle.Should().Be("20 min Row");
		live.PaceLevel.Should().Be(6);
		live.ClassSeconds.Should().Be(185, "the plan's first section starts at 60");
		live.SegmentAt(live.ClassSeconds).Effort.Should().Be("Moderate");
		live.NextSegmentAfter(live.ClassSeconds).Start.Should().Be(240);
	}

	[Test]
	public async Task FinishedOrMissingWorkout_IsNoClass()
	{
		(await Create(RowClass("COMPLETE")).Service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.NoClass);
		(await Create(null).Service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.NoClass);
	}

	[Test]
	public async Task ChangedPaceLevel_ReachesTheClassInProgress()
	{
		var (service, api, clock) = Create(RowClass());
		await service.GetLiveTargetsAsync();
		api.Setup(a => a.GetUserSettingsAsync()).ReturnsAsync(new PelotonUserSettings { Pace_Level = "level_1" });

		service.ReloadPlan();
		clock.Now += TimeSpan.FromSeconds(15);

		(await service.GetLiveTargetsAsync()).Result.PaceLevel.Should().Be(1);
	}

	[Test]
	public async Task LongPause_KeepsTheClass()
	{
		var (service, _, clock) = Create(RowClass());
		clock.Now = ClassStart.AddHours(1);

		(await service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.Active, "the user can correct the position on the page");
	}

	[Test]
	public async Task JustRow_HasNoRowTargets()
	{
		var (service, api, _) = Create(RowClass() with { Ride = new Ride { Id = "00000000000000000000000000000000" } });

		(await service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.NoRowTargets);
		api.Verify(a => a.GetClassTargetsAsync(It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task AbandonedClass_IsNoClass([Values(FitnessDiscipline.Caesar, FitnessDiscipline.Cycling)] FitnessDiscipline discipline)
	{
		var (service, _, clock) = Create(RowClass(discipline: discipline));
		clock.Now = ClassStart.AddHours(5);

		(await service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.NoClass);
	}

	[Test]
	public async Task OtherDiscipline_HasNoRowTargets_AndSkipsThePlan()
	{
		var (service, api, _) = Create(RowClass(discipline: FitnessDiscipline.Cycling));

		(await service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.NoRowTargets);
		api.Verify(a => a.GetClassTargetsAsync(It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task ManyPolls_AskPelotonOnlyEveryFewSeconds_AndLoadThePlanOnce()
	{
		var (service, api, clock) = Create(RowClass());

		for (var i = 0; i < 20; i++)
		{
			await service.GetLiveTargetsAsync();
			await service.GetLiveTargetsAsync();
			clock.Now += TimeSpan.FromSeconds(1);
		}

		api.Verify(a => a.GetWorkoutsAsync(1, 0), Times.Exactly(2));
		api.Verify(a => a.GetClassTargetsAsync("ride1"), Times.Once);
	}

	[Test]
	public async Task FailureMidClass_KeepsTheClass_ForAWhile()
	{
		var (service, api, clock) = Create(RowClass());
		await service.GetLiveTargetsAsync();
		api.Setup(a => a.GetWorkoutsAsync(1, 0)).ThrowsAsync(new Exception("boom"));

		clock.Now += TimeSpan.FromMinutes(5);
		var live = await service.GetLiveTargetsAsync();
		live.Successful.Should().BeTrue();
		live.Result.ClassSeconds.Should().Be(360);

		clock.Now += TimeSpan.FromMinutes(6);
		(await service.GetLiveTargetsAsync()).Successful.Should().BeFalse();
	}

	[Test]
	public async Task FailedSignIn_IsNotRetriedForFifteenMinutes()
	{
		var (service, api, clock) = Create(RowClass());
		api.Setup(a => a.GetWorkoutsAsync(1, 0)).ThrowsAsync(new PelotonAuthenticationError("blocked"));

		(await service.GetLiveTargetsAsync()).Error.Message.Should().Be("blocked");
		clock.Now += TimeSpan.FromMinutes(14);
		await service.GetLiveTargetsAsync();
		api.Verify(a => a.GetWorkoutsAsync(1, 0), Times.Once);

		clock.Now += TimeSpan.FromMinutes(1);
		await service.GetLiveTargetsAsync();
		api.Verify(a => a.GetWorkoutsAsync(1, 0), Times.Exactly(2));
	}

	[Test]
	public async Task MissingCredentials_SayWhatToFix()
	{
		var (service, api, _) = Create(RowClass());
		api.Setup(a => a.GetWorkoutsAsync(1, 0)).ThrowsAsync(new ArgumentException("Peloton Email must be set."));

		var error = (await service.GetLiveTargetsAsync()).Error;
		error.Message.Should().Be("Peloton Email must be set.");
		error.IsServerException.Should().BeFalse();
	}

	[Test]
	public async Task Failure_IsReported_AndNotRetriedForAMinute()
	{
		var (service, api, clock) = Create(RowClass());
		api.Setup(a => a.GetWorkoutsAsync(1, 0)).ThrowsAsync(new Exception("boom"));

		(await service.GetLiveTargetsAsync()).Successful.Should().BeFalse();
		clock.Now += TimeSpan.FromSeconds(59);
		await service.GetLiveTargetsAsync();
		api.Verify(a => a.GetWorkoutsAsync(1, 0), Times.Once);

		clock.Now += TimeSpan.FromSeconds(1);
		await service.GetLiveTargetsAsync();
		api.Verify(a => a.GetWorkoutsAsync(1, 0), Times.Exactly(2));
	}
}
