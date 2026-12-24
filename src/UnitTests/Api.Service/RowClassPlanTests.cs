using Api.Contract;
using Api.Service;
using Common.Dto.Peloton;
using FluentAssertions;
using NUnit.Framework;
using System.Linq;
using System.Text.Json;

namespace UnitTests.Api.Service;

public class RowClassPlanTests
{
	// Shaped like Peloton's /ride/{id}/details response.
	public const string RideDetails = """
	{
	  "target_metrics_data": {
	    "target_metrics": [
	      { "offsets": { "start": 180, "end": 239 }, "segment_type": "caesar", "metrics": [
	        { "name": "stroke_rate", "lower": 24, "upper": 26 }, { "name": "pace_intensity", "lower": 1, "upper": 1 } ] },
	      { "offsets": { "start": 60, "end": 119 }, "segment_type": "caesar", "metrics": [
	        { "name": "stroke_rate", "lower": 18, "upper": 22 }, { "name": "pace_intensity", "lower": -1, "upper": -1 } ] },
	      { "offsets": { "start": 120, "end": 179 }, "segment_type": "free_mode", "metrics": [] },
	      { "offsets": { "start": 240, "end": 299 }, "segment_type": "caesar", "metrics": [
	        { "name": "stroke_rate", "lower": 26, "upper": 28 }, { "name": "pace_intensity", "lower": 0, "upper": 1 } ] }
	    ],
	    "pace_intensities": [
	      { "value": -1, "display_name": "Recovery", "pace_levels": [ { "slug": "level_6", "fast_pace": 2.5, "slow_pace": 15.0 } ] },
	      { "value": 0, "display_name": "Easy", "pace_levels": [ { "slug": "level_6", "fast_pace": 2.24, "slow_pace": 2.5 } ] },
	      { "value": 1, "display_name": "Moderate", "pace_levels": [ { "slug": "level_1", "fast_pace": 3.35, "slow_pace": 3.51 }, { "slug": "level_6", "fast_pace": 2.15, "slow_pace": 2.24 } ] }
	    ]
	  }
	}
	""";

	public static RideTargets Ride => JsonSerializer.Deserialize<RideTargets>(RideDetails, new JsonSerializerOptions(JsonSerializerDefaults.Web));

	[Test]
	public void Build_ResolvesEachSection_AtTheGivenLevel_InClassOrder()
	{
		var plan = RowClassPlan.Build(Ride.Target_Metrics_Data, "level_6");

		plan.Should().Equal(
			new RowTargetSegmentDto { Start = 60, End = 120, OnRower = true, Effort = "Recovery", FastPaceSeconds = 170, SlowPaceSeconds = null, StrokeRateLower = 18, StrokeRateUpper = 22 },
			new RowTargetSegmentDto { Start = 120, End = 180 },
			new RowTargetSegmentDto { Start = 180, End = 240, OnRower = true, Effort = "Moderate", FastPaceSeconds = 135, SlowPaceSeconds = 144, StrokeRateLower = 24, StrokeRateUpper = 26 },
			new RowTargetSegmentDto { Start = 240, End = 300, OnRower = true, Effort = "Easy to Moderate", FastPaceSeconds = 135, SlowPaceSeconds = 170, StrokeRateLower = 26, StrokeRateUpper = 28 });
	}

	[Test]
	public void Build_WithNoPaceLevel_KeepsEffortAndStrokeRate()
	{
		var moderate = RowClassPlan.Build(Ride.Target_Metrics_Data, null).Single(s => s.Start == 180);

		moderate.Effort.Should().Be("Moderate");
		moderate.StrokeRateLower.Should().Be(24);
		moderate.FastPaceSeconds.Should().BeNull();
		moderate.SlowPaceSeconds.Should().BeNull();
	}

	[Test]
	public void Build_WithMissingEfforts_StillCountsAsRowing()
	{
		RideTargetSegment Section(params RideTargetMetric[] metrics)
			=> new() { Segment_Type = "caesar", Offsets = new RideTargetOffsets { Start = 0, End = 9 }, Metrics = metrics };

		var data = Ride.Target_Metrics_Data;
		var noEffort = RowClassPlan.Build(data with { Target_Metrics = new[] { Section(new RideTargetMetric { Name = "stroke_rate", Lower = 24, Upper = 26 }) } }, "level_6").Single();
		noEffort.OnRower.Should().BeTrue();
		noEffort.Effort.Should().BeNull();
		noEffort.StrokeRateUpper.Should().Be(26);

		RowClassPlan.Build(data with { Target_Metrics = new[] { Section(new RideTargetMetric { Name = "pace_intensity", Lower = 99, Upper = 1 }) } }, "level_6")
			.Single().Effort.Should().Be("Moderate");
	}

	[Test]
	public void Build_IsEmpty_WhenThereAreNoRowingTargets()
	{
		RowClassPlan.Build(null, "level_6").Should().BeEmpty();
		RowClassPlan.Build(new RideTargetMetricsData(), "level_6").Should().BeEmpty();
		RowClassPlan.Build(new RideTargetMetricsData
		{
			Target_Metrics = new[] { new RideTargetSegment { Segment_Type = "running", Offsets = new RideTargetOffsets { Start = 0, End = 10 } } }
		}, "level_6").Should().BeEmpty();
	}
}
