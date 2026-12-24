using Api.Contract;
using Api.Service;
using Common.Dto.Peloton;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using Peloton;
using Peloton.Dto;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace UnitTests.Api.Service;

public class RowReportServiceTests
{
	/// <summary>A class of one 10 minute Moderate section after a 60s intro. Level 6 is 2:15-2:24, level 7 is 2:05-2:14.</summary>
	private static RideTargets ModerateClass() => new()
	{
		Target_Metrics_Data = new RideTargetMetricsData
		{
			Target_Metrics = new[]
			{
				new RideTargetSegment { Segment_Type = "caesar", Offsets = new RideTargetOffsets { Start = 60, End = 659 }, Metrics = new[] { new RideTargetMetric { Name = "stroke_rate", Lower = 24, Upper = 26 }, new RideTargetMetric { Name = "pace_intensity", Lower = 1, Upper = 1 } } },
			},
			Pace_Intensities = new[]
			{
				new PaceIntensity { Value = 1, Display_Name = "Moderate", Pace_Levels = new[] { new PaceLevel { Slug = "level_6", Fast_Pace = 2.15m, Slow_Pace = 2.24m }, new PaceLevel { Slug = "level_7", Fast_Pace = 2.05m, Slow_Pace = 2.14m } } },
			},
		},
	};

	private static WorkoutSamples Samples(IEnumerable<double?> paceSeconds, IEnumerable<double?> strokeRates = null)
	{
		var paces = paceSeconds.Select(p => p / 60).ToArray();
		return new WorkoutSamples
		{
			Metrics = new List<Metric>
			{
				new() { Slug = "split_pace", Values = paces },
				new() { Slug = "stroke_rate", Values = (strokeRates ?? paces.Select(_ => (double?)25)).ToArray() },
			},
		};
	}

	private static IEnumerable<double?> Seconds(int count, double? value) => Enumerable.Repeat(value, count);

	private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

	private class Clock : TimeProvider
	{
		public DateTimeOffset Time { get; set; } = Now;
		public override DateTimeOffset GetUtcNow() => Time;
	}

	private static (RowReportService Service, Mock<IPelotonApi> Api) Create(int rows, WorkoutSamples samples, Clock clock = null)
	{
		var api = new Mock<IPelotonApi>();
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).ReturnsAsync(new PagedPelotonResponse<Workout>
		{
			data = Enumerable.Range(1, rows).Select(i => new Workout { Id = $"w{i}", End_Time = Now.AddHours(-2).ToUnixTimeSeconds(), Status = "COMPLETE", Fitness_Discipline = FitnessDiscipline.Caesar, Ride = new Ride { Id = "ride1", Title = "Row" } })
				.Append(new Workout { Id = "ride", Status = "COMPLETE", Fitness_Discipline = FitnessDiscipline.Cycling, Ride = new Ride { Id = "bike" } })
				.Append(new Workout { Id = "now", Status = "IN_PROGRESS", Fitness_Discipline = FitnessDiscipline.Caesar, Ride = new Ride { Id = "ride1" } })
				.ToList(),
		});
		api.Setup(a => a.GetUserSettingsAsync()).ReturnsAsync(new PelotonUserSettings { Pace_Level = "level_6" });
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(ModerateClass());
		api.Setup(a => a.GetWorkoutSamplesByIdAsync(It.IsAny<string>())).ReturnsAsync(samples);
		return (new RowReportService(api.Object, clock ?? new Clock()), api);
	}

	[Test]
	public async Task Report_SplitsRowingTime_IntoInRangeTooFastAndTooSlow()
	{
		// 5s settling, then 300s in range, 100s too fast, 50s too slow and the rest not rowing.
		var samples = Samples(Seconds(5, 200).Concat(Seconds(300, 140)).Concat(Seconds(100, 130)).Concat(Seconds(50, 160)).Concat(Seconds(145, null)));
		var (service, _) = Create(1, samples);

		var report = (await service.GetReportAsync()).Result;

		report.PaceLevel.Should().Be(6);
		report.Rows.Should().ContainSingle("only finished rowing classes count").Which.Efforts.Should().Equal(new RowEffortReport
		{
			Effort = "Moderate", FastPaceSeconds = 135, SlowPaceSeconds = 144, MedianPaceSeconds = 140, InRangeSeconds = 300, TooFastSeconds = 100, TooSlowSeconds = 50,
		});
		report.Suggestion.Should().BeNull("one row is too little to go on");
	}

	[TestCase(140, null, TestName = "Suggestion_IsLeftOut_WhenTheLevelFits")]
	[TestCase(130, 7, TestName = "Suggestion_IsMade_WhenAnotherLevelFitsBetter")]
	[TestCase(250, null, TestName = "Suggestion_IsLeftOut_WhenNoLevelFits")]
	public async Task Suggestion(int paceSeconds, int? expected)
	{
		var (service, _) = Create(3, Samples(Seconds(600, paceSeconds)));

		var suggestion = (await service.GetReportAsync()).Result.Suggestion;

		suggestion?.Level.Should().Be(expected);
		(suggestion is null).Should().Be(expected is null);
		if (suggestion is not null)
			(suggestion.InRangeNow, suggestion.InRange).Should().Be((0, 1));
	}

	[Test]
	public async Task WorkoutThatStartsWithTheClass_IsLinedUpByStrokeRate()
	{
		// The intro is part of this workout: a slow minute first, and only then the Moderate section.
		var samples = Samples(Seconds(60, 200).Concat(Seconds(600, 140)), Seconds(60, 15).Concat(Seconds(600, 25)));
		var (service, _) = Create(1, samples);

		(await service.GetReportAsync()).Result.Rows.Single().Efforts.Single().TooSlowSeconds.Should().Be(0);
	}

	[Test]
	public async Task FinishedClasses_AreLoadedOnce_AndOneFailureOnlyLosesThatClass()
	{
		var (service, api) = Create(2, Samples(Seconds(600, 140)));
		api.Setup(a => a.GetWorkoutSamplesByIdAsync("w1")).ThrowsAsync(new Exception("boom"));

		var report = (await service.GetReportAsync()).Result;
		report.Rows.Select(r => r.WorkoutId).Should().Equal("w2");
		report.FailedRows.Should().Be(1);
		await service.GetReportAsync();

		api.Verify(a => a.GetWorkoutSamplesByIdAsync("w2"), Times.Once);
		api.Verify(a => a.GetWorkoutSamplesByIdAsync("w1"), Times.Exactly(2), "it may work next time");
	}

	[Test]
	public async Task EveryClassFailing_IsAnError()
	{
		var (service, api) = Create(2, null);
		api.Setup(a => a.GetWorkoutSamplesByIdAsync(It.IsAny<string>())).ThrowsAsync(new Exception("boom"));

		(await service.GetReportAsync()).Successful.Should().BeFalse();
	}

	[Test]
	public async Task ClassThatJustFinished_IsLoadedAgain_UntilItsDataHasSettled()
	{
		var clock = new Clock { Time = Now.AddHours(-2).AddMinutes(1) };
		var (service, api) = Create(1, Samples(Seconds(600, null)), clock);
		(await service.GetReportAsync()).Result.Rows.Should().BeEmpty();

		api.Setup(a => a.GetWorkoutSamplesByIdAsync("w1")).ReturnsAsync(Samples(Seconds(600, 140)));
		(await service.GetReportAsync()).Result.Rows.Should().ContainSingle();
	}

	[Test]
	public async Task Suggestion_IgnoresLevels_JudgedOnFarLessRowing()
	{
		var (service, api) = Create(3, Samples(Seconds(600, 130)));
		// Level 7 has no pace for most of the class, so only its short Easy section counts.
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(new RideTargets
		{
			Target_Metrics_Data = new RideTargetMetricsData
			{
				Target_Metrics = new[]
				{
					new RideTargetSegment { Segment_Type = "caesar", Offsets = new RideTargetOffsets { Start = 60, End = 600 }, Metrics = new[] { new RideTargetMetric { Name = "pace_intensity", Lower = 1, Upper = 1 } } },
					new RideTargetSegment { Segment_Type = "caesar", Offsets = new RideTargetOffsets { Start = 601, End = 659 }, Metrics = new[] { new RideTargetMetric { Name = "pace_intensity", Lower = 0, Upper = 0 } } },
				},
				Pace_Intensities = new[]
				{
					new PaceIntensity { Value = 1, Display_Name = "Moderate", Pace_Levels = new[] { new PaceLevel { Slug = "level_6", Fast_Pace = 2.15m, Slow_Pace = 2.24m } } },
					new PaceIntensity { Value = 0, Display_Name = "Easy", Pace_Levels = new[] { new PaceLevel { Slug = "level_7", Fast_Pace = 2.05m, Slow_Pace = 2.14m } } },
				},
			},
		});

		(await service.GetReportAsync()).Result.Suggestion.Should().BeNull();
	}

	[Test]
	public async Task RowWithoutRecordedPace_IsLeftOut()
	{
		var (service, _) = Create(1, Samples(Seconds(600, null)));

		(await service.GetReportAsync()).Result.Rows.Should().BeEmpty();
	}

	[Test]
	public async Task SetPaceLevel_OnlyAcceptsPelotonsLevels()
	{
		var (service, api) = Create(0, null);

		(await service.SetPaceLevelAsync(0)).Successful.Should().BeFalse();
		(await service.SetPaceLevelAsync(11)).Successful.Should().BeFalse();
		api.Verify(a => a.SetPaceLevelAsync(It.IsAny<string>()), Times.Never);

		(await service.SetPaceLevelAsync(7)).Successful.Should().BeTrue();
		api.Verify(a => a.SetPaceLevelAsync("level_7"), Times.Once);
	}

	[Test]
	public async Task FailedSignIn_IsReportedToTheUser()
	{
		var clock = new Clock();
		var (service, api) = Create(0, null, clock);
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).ThrowsAsync(new PelotonAuthenticationError("bad password"));

		var error = (await service.GetReportAsync()).Error;
		(error.Message, error.IsServerException).Should().Be(("bad password", false));

		await service.GetReportAsync();
		api.Verify(a => a.GetWorkoutsAsync(50, 0), Times.Once, "reloading the page must not sign in again");
		clock.Time += TimeSpan.FromMinutes(15);
		await service.GetReportAsync();
		api.Verify(a => a.GetWorkoutsAsync(50, 0), Times.Exactly(2));
	}
}
