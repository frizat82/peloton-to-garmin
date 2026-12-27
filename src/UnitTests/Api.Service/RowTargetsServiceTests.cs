using Api.Contract;
using Api.Service;
using Common.Dto.Peloton;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using Peloton;
using Peloton.Dto;
using System;
using System.Linq;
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
		return (new RowTargetsService(api.Object, clock, new RowHistory(api.Object, clock)), api, clock);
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

	/// <summary>Rows the class up to the given second of the workout, with the page open the whole time.</summary>
	private static async Task<RowTargetsGetResponse> RowUntil(RowTargetsService service, Mock<IPelotonApi> api, Clock clock, int second, Func<int, WorkoutSamples> samplesAt)
	{
		RowTargetsGetResponse live = null;
		while (clock.Now < ClassStart.AddSeconds(second))
		{
			clock.Now += TimeSpan.FromSeconds(10);
			var elapsed = (int)(clock.Now - ClassStart).TotalSeconds;
			api.Setup(a => a.GetWorkoutSamplesByIdAsync("w1")).ReturnsAsync(samplesAt(elapsed));
			live = (await service.GetLiveTargetsAsync()).Result;
		}
		return live;
	}

	private static void SetUpPastClasses(Mock<IPelotonApi> api, params int[] secondsBehind)
	{
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).ReturnsAsync(new PagedPelotonResponse<Workout>
		{
			data = secondsBehind.Select((_, i) => RowClass("COMPLETE") with { Id = $"past{i}", Ride = new Ride { Id = "past" } }).ToArray(),
		});
		api.Setup(a => a.GetClassTargetsAsync("past")).ReturnsAsync(RowReportServiceTests.IntervalClass());
		api.Setup(a => a.GetWorkoutSamplesByIdAsync(It.IsRegex("^past")))
			.ReturnsAsync((string id) => RowReportServiceTests.RowedSamples(RowReportServiceTests.IntervalSections, 2700, secondsBehind[int.Parse(id["past".Length..])]));
	}

	[TestCase(0)]
	[TestCase(12)]
	[TestCase(25)]
	[TestCase(-15)]
	public async Task ShortBursts_AreLinedUpWithTheRowing_AfterTheFirstRounds(int secondsBehind)
	{
		var (service, api, clock) = Create(RowClass());
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(RowReportServiceTests.IntervalClass(sections: RowReportServiceTests.BurstSections));

		// Peloton's numbers arrive 15 seconds late.
		var live = await RowUntil(service, api, clock, 480, s => RowReportServiceTests.RowedSamples(RowReportServiceTests.BurstSections, Math.Max(0, s - 15), secondsBehind, reaction: 2));

		live.LinedUp.Should().BeTrue();
		live.SecondsBehind.Should().BeInRange(secondsBehind - 3, secondsBehind + 4);
		live.ClassSeconds.Should().Be(480 + 60 - live.SecondsBehind);

		live = await RowUntil(service, api, clock, 1080, s => RowReportServiceTests.RowedSamples(RowReportServiceTests.BurstSections, s - 15, secondsBehind, reaction: 2));
		live.SecondsBehind.Should().BeInRange(secondsBehind - 3, secondsBehind + 4, "it stays lined up");
	}

	[TestCase(new[] { 22, 25, 27 }, 25)]
	[TestCase(new[] { 0, 25, 27 }, 0)]
	[TestCase(new[] { 25 }, 0)]
	public async Task NewClass_StartsWithTheUsualDelay_WhenPastClassesAgree(int[] past, int expected)
	{
		var (service, api, _) = Create(RowClass());
		SetUpPastClasses(api, past);

		var live = (await service.GetLiveTargetsAsync()).Result;

		live.LinedUp.Should().BeFalse();
		live.SecondsBehind.Should().BeInRange(expected - (expected == 0 ? 0 : 4), expected + (expected == 0 ? 0 : 4));
	}

	[Test]
	public async Task LatestNumbers_ComeWithTheirPlaceInTheClass_UntilTheyAreOld()
	{
		var (service, api, clock) = Create(RowClass());

		var live = await RowUntil(service, api, clock, 120, _ => RowReportServiceTests.RowedSamples(RowReportServiceTests.IntervalSections, 101, 0));
		live.Latest.ClassSeconds.Should().Be(160, "the last one is for second 100 of the workout, which starts after a 60 second intro");
		live.Latest.PaceSeconds.Should().BeInRange(151, 163);

		live = await RowUntil(service, api, clock, 160, _ => RowReportServiceTests.RowedSamples(RowReportServiceTests.IntervalSections, 101, 0));
		live.Latest.Should().BeNull();
	}

	[Test]
	public async Task OnePastClassThatFailsToLoad_DoesNotLoseTheUsualDelay()
	{
		var (service, api, _) = Create(RowClass());
		SetUpPastClasses(api, 25, 25, 25);
		api.Setup(a => a.GetWorkoutSamplesByIdAsync("past1")).ThrowsAsync(new Exception("boom"));

		(await service.GetLiveTargetsAsync()).Result.SecondsBehind.Should().BeInRange(21, 29);
	}

	[Test]
	public async Task SlowLookupOfPastClasses_DoesNotHoldUpTheTargets()
	{
		var (service, api, _) = Create(RowClass());
		SetUpPastClasses(api, 25, 25);
		var past = new TaskCompletionSource<PagedPelotonResponse<Workout>>();
		var classes = await api.Object.GetWorkoutsAsync(50, 0);
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).Returns(past.Task);

		var live = (await service.GetLiveTargetsAsync()).Result;
		(live.Status, live.SecondsBehind).Should().Be((RowTargetsStatus.Active, 0));

		past.SetResult(classes);
		await Task.Yield();
		Assert.That(async () => (await service.GetLiveTargetsAsync()).Result.SecondsBehind, Is.InRange(21, 29).After(5000, 50));
	}

	[Test]
	public async Task WrongStartingDelay_IsCorrected_EvenWhenItIsClose()
	{
		var (service, api, clock) = Create(RowClass());
		SetUpPastClasses(api, 18, 18);
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(RowReportServiceTests.IntervalClass(sections: RowReportServiceTests.BurstSections));

		var live = await RowUntil(service, api, clock, 900, s => RowReportServiceTests.RowedSamples(RowReportServiceTests.BurstSections, Math.Max(0, s - 15), 25, reaction: 2));

		live.SecondsBehind.Should().BeInRange(21, 29);
	}

	[Test]
	public async Task NumbersThatFallFarBehind_AreNotUsedToLineUp()
	{
		var (service, api, clock) = Create(RowClass());
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(RowReportServiceTests.IntervalClass(sections: RowReportServiceTests.BurstSections));
		WorkoutSamples Rowed(int seconds) => RowReportServiceTests.RowedSamples(RowReportServiceTests.BurstSections, seconds, 0);

		(await RowUntil(service, api, clock, 600, Rowed)).LinedUp.Should().BeTrue();

		// A pause of a minute, which Peloton leaves out.
		var live = await RowUntil(service, api, clock, 700, s => Rowed(s - 60));
		(live.LinedUp, live.Latest).Should().Be((false, null));
	}

	[Test]
	public async Task ChangedPaceLevel_KeepsTheTiming()
	{
		var (service, api, clock) = Create(RowClass());
		SetUpPastClasses(api, 25, 25);
		var before = (await service.GetLiveTargetsAsync()).Result.SecondsBehind;

		service.ReloadPlan();
		clock.Now += TimeSpan.FromSeconds(15);

		(await service.GetLiveTargetsAsync()).Result.SecondsBehind.Should().Be(before).And.NotBe(0);
		api.Verify(a => a.GetClassTargetsAsync("ride1"), Times.Once, "the plan doesn't depend on the level");
	}

	[Test]
	public async Task FailureToGetTheRowing_KeepsTheTargets()
	{
		var (service, api, _) = Create(RowClass());
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).ThrowsAsync(new Exception("boom"));
		api.Setup(a => a.GetWorkoutSamplesByIdAsync("w1")).ThrowsAsync(new Exception("boom"));

		(await service.GetLiveTargetsAsync()).Result.Status.Should().Be(RowTargetsStatus.Active);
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
