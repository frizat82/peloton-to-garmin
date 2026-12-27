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

	private static (RowReportService Service, Mock<IPelotonApi> Api) Create(int rows, WorkoutSamples samples, Clock clock = null, Mock<IRowTargetsService> targets = null)
	{
		targets ??= new Mock<IRowTargetsService>();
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
		return (new RowReportService(api.Object, targets.Object, new RowHistory(api.Object, clock ?? new Clock())), api);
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

	/// <summary>A real class: when each section starts, and its effort from Recovery (0) to Challenging (3).</summary>
	internal static readonly (int Start, int Effort)[] IntervalSections =
	{
		(60, 1), (415, 2), (522, 1), (594, 2), (678, 1), (742, 2), (818, 1), (888, 2), (1081, 0), (1141, 3), (1163, 1), (1200, 3), (1222, 1), (1259, 3), (1279, 1), (1337, 2),
		(1430, 1), (1490, 2), (1549, 1), (1626, 2), (1745, 1), (1800, 3), (1830, 1), (1867, 3), (1918, 1), (1955, 2), (1977, 1), (1983, 3), (2015, 1), (2091, 3), (2144, 1), (2189, 2),
		(2210, 3), (2266, 0), (2343, 2), (2376, 3), (2395, 1), (2434, 2), (2484, 3), (2511, 0), (2597, 2), (2654, 3), (2701, 0), (2762, 0),
	};

	/// <summary>A warm-up, then rounds of 20 seconds hard and 10 or 40 seconds easy.</summary>
	internal static readonly (int Start, int Effort)[] BurstSections = new[] { (60, 0), (120, 1), (240, 2), (300, 1) }
		.Concat(Enumerable.Range(0, 8).SelectMany(i => new[] { (360 + 30 * i, 3), (380 + 30 * i, 0) }))
		.Concat(Enumerable.Range(0, 8).SelectMany(i => new[] { (660 + 60 * i, 3), (680 + 60 * i, 0) }))
		.Append((1140, 0)).ToArray();

	/// <summary>Someone who rows each effort at about its pace, unevenly, and takes a few seconds to react.</summary>
	internal static WorkoutSamples RowedSamples((int Start, int Effort)[] sections, int seconds, int secondsBehind, int unevenness = 6, int reaction = 4, int seed = 1)
	{
		var random = new Random(seed);
		var efforts = Enumerable.Range(0, seconds).Select(i => sections.LastOrDefault(s => s.Start <= i + 60 - secondsBehind - reaction, sections[0]).Effort).ToList();
		return Samples(
			efforts.Select(e => (double?)(new[] { 180, 157, 139, 129 }[e] + random.Next(-unevenness, unevenness + 1))).ToList(),
			efforts.Select(e => (double?)(20 + 2 * e + random.Next(-2, 3))).ToList());
	}

	internal static RideTargets IntervalClass(bool sameStrokeRate = false, (int Start, int Effort)[] sections = null)
	{
		sections ??= IntervalSections;
		PaceIntensity Intensity(int value, string name, decimal fast, decimal slow) => new()
		{
			Value = value, Display_Name = name,
			Pace_Levels = new[] { new PaceLevel { Slug = "level_5", Fast_Pace = fast + 0.05m, Slow_Pace = slow + 0.05m }, new PaceLevel { Slug = "level_6", Fast_Pace = fast, Slow_Pace = slow } },
		};
		return new RideTargets
		{
			Target_Metrics_Data = new RideTargetMetricsData
			{
				Target_Metrics = sections.Zip(sections.Skip(1), (section, next) => new RideTargetSegment
				{
					Segment_Type = "caesar",
					Offsets = new RideTargetOffsets { Start = section.Start, End = next.Start - 1 },
					Metrics = new[] { new RideTargetMetric { Name = "stroke_rate", Lower = sameStrokeRate ? 24 : 18 + 2 * section.Effort, Upper = sameStrokeRate ? 26 : 22 + 2 * section.Effort }, new RideTargetMetric { Name = "pace_intensity", Lower = section.Effort, Upper = section.Effort } },
				}).ToArray(),
				Pace_Intensities = new[] { Intensity(0, "Recovery", 2.50m, 15.00m), Intensity(1, "Easy", 2.24m, 2.50m), Intensity(2, "Moderate", 2.15m, 2.24m), Intensity(3, "Challenging", 2.03m, 2.15m) },
			},
		};
	}

	[TestCase(0, 6)]
	[TestCase(25, 6)]
	[TestCase(-20, 6)]
	[TestCase(60, 6)]
	[TestCase(100, 6)]
	[TestCase(25, 40, true, TestName = "ClassThatRunsLate_IsLinedUpByPaceAlone_WhenTheStrokeRateStaysTheSame")]
	public async Task ClassThatRunsLate_IsLinedUpByWhenTheUserSpedUp(int secondsBehind, int unevenness, bool sameStrokeRate = false)
	{
		var (service, api) = Create(1, RowedSamples(IntervalSections, 2700, secondsBehind, unevenness));
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(IntervalClass(sameStrokeRate));

		var row = (await service.GetReportAsync()).Result.Rows.Single();

		row.SecondsBehind.Should().BeInRange(secondsBehind - 5, secondsBehind + 5);
		row.Efforts.Single(e => e.Effort == "Challenging").MedianPaceSeconds.Should().BeCloseTo(129, 6);
	}

	[Test]
	public async Task RowThatStopsJustIntoTheSecondSection_IsNotLinedUpByItsLastSeconds()
	{
		// The first section lasts 355 seconds: a sprint starts 15 seconds before it ends.
		var (service, api) = Create(1, Samples(Seconds(340, 157).Concat(Seconds(35, 120)), Seconds(340, 22).Concat(Seconds(35, 30))));
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(IntervalClass());

		(await service.GetReportAsync()).Result.Rows.Single().SecondsBehind.Should().BeNull();
	}

	[Test]
	public async Task RowThatIgnoresThePlan_KeepsTheUsualStart()
	{
		var random = new Random(1);
		var (service, api) = Create(1, Samples(Enumerable.Range(0, 2700).Select(_ => (double?)random.Next(130, 170)), Enumerable.Range(0, 2700).Select(_ => (double?)random.Next(18, 28))));
		api.Setup(a => a.GetClassTargetsAsync("ride1")).ReturnsAsync(IntervalClass());

		(await service.GetReportAsync()).Result.Rows.Single().SecondsBehind.Should().BeNull();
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
		var targets = new Mock<IRowTargetsService>();
		var (service, api) = Create(0, null, targets: targets);

		(await service.SetPaceLevelAsync(0)).Successful.Should().BeFalse();
		(await service.SetPaceLevelAsync(11)).Successful.Should().BeFalse();
		api.Verify(a => a.SetPaceLevelAsync(It.IsAny<string>()), Times.Never);

		(await service.SetPaceLevelAsync(7)).Successful.Should().BeTrue();
		api.Verify(a => a.SetPaceLevelAsync("level_7"), Times.Once);
		targets.Verify(t => t.ReloadPlan(), Times.Once, "a class in progress needs the new paces");
	}

	[Test]
	public async Task FailedSignIn_IsReportedToTheUser()
	{
		var (service, api) = Create(0, null);
		api.Setup(a => a.GetWorkoutsAsync(50, 0)).ThrowsAsync(new PelotonAuthenticationError("bad password"));

		var error = (await service.GetReportAsync()).Error;
		(error.Message, error.IsServerException).Should().Be(("bad password", false));
	}
}
