using Common;
using Common.Dto;
using Common.Dto.Peloton;
using Common.Service;
using Common.Stateful;
using Conversion;
using Core.GitHub;
using FluentAssertions;
using Garmin;
using Garmin.Dto;
using Moq;
using Moq.AutoMock;
using NUnit.Framework;
using Peloton;
using Philosowaffle.Capability.ReleaseChecks.Model;
using Sync;
using Sync.Database;
using Sync.Dto;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnitTests.UnitTestHelpers;

namespace UnitTests.Sync
{
	public class SyncServiceTests
	{

		[Test]
		public async Task SyncAsync_When_PelotonStep_Fails_Should_ReturnCorrectResponse()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var settingsService = mocker.GetMock<ISettingsService>();
			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).Throws(new Exception());

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeFalse();
			response.PelotonDownloadSuccess.Should().BeFalse();
			response.Errors.Should().NotBeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_Conversion_StepFails_Should_ReturnCorrectResponse()
		{
			// SETUP
			var mocker = new AutoMocker();

			var config = new Settings();
			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var settingsService = mocker.GetMock<ISettingsService>();
			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { new Workout() { Status = "COMPLETE", Id = "1" } }.AsServiceResult());
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() });
			converter.Setup(x => x.ConvertAsync(It.IsAny<P2GWorkout>())).Throws(new Exception());

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeFalse();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeFalse();
			response.Errors.Should().NotBeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_GarminUpload_StepFails_Should_ReturnCorrectResponse()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { new Workout() { Status = "COMPLETE", Id = "1" } }.AsServiceResult());
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() });
			garmin.Setup(x => x.UploadToGarminAsync()).Throws(new Exception());

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeFalse();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeFalse();
			response.Errors.Should().NotBeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Once);
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_SyncSuccess_Should_ReturnCorrectResponse()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var fileHandler = mocker.GetMock<IFileHandling>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { new Workout() { Status = "COMPLETE", Id = "1" } }.AsServiceResult());
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() { Workout = new Workout() { Id = "1" } } });

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeTrue();
			response.Errors.Should().BeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Once);
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
			fileHandler.Verify(x => x.Cleanup(It.IsAny<string>()), Times.Exactly(3));
		}

		[Test]
		public async Task SyncAsync_Should_ExcludeInProgress()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var fileHandler = mocker.GetMock<IFileHandling>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() { Workout = new Workout() { Id = "1" } } });

			peloton.Setup(x => x.GetRecentWorkoutsAsync(It.IsAny<int>()))
				.ReturnsAsync(new List<Workout>()
					{
						new Workout() { Status = "COMPLETE", Id = "1" },
						new Workout() { Status = "IN PROGRESS", Id = "2" }
					}.AsServiceResult())
				.Verifiable();

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeTrue();
			response.Errors.Should().BeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Once);
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
			fileHandler.Verify(x => x.Cleanup(It.IsAny<string>()), Times.Exactly(3));
		}

		[Test]
		public async Task SyncAsync_WhenNoWorkouts_Should_NotThrow()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var fileHandler = mocker.GetMock<IFileHandling>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settings.Peloton.NumWorkoutsToDownload = 5;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() });

			var result = new ServiceResult<ICollection<Workout>>();
			result.Result = null;
			peloton.Setup(x => x.GetRecentWorkoutsAsync(It.IsAny<int>()))
					.ReturnsAsync(result)
					.Verifiable();

			// ACT
			var response = await service.SyncAsync(5);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeTrue();
			response.Errors.Should().BeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(5), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Once);
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Once);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
			fileHandler.Verify(x => x.Cleanup(It.IsAny<string>()), Times.Exactly(3));
		}

		[Test]
		public async Task SyncAsync_When_CheckForUpdates_Disabled_Should_NotCheck()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var settingsService = mocker.GetMock<ISettingsService>();
			var ghService = mocker.GetMock<IGitHubReleaseCheckService>();

			var settings = new Settings();
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>().AsServiceResult());

			ghService.Setup(x => x.GetLatestReleaseInformationAsync("philosowaffle", "peloton-to-garmin", Constants.AppVersion))
				.ReturnsAsync(new LatestReleaseInformation());

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			ghService.Verify(x => x.GetLatestReleaseInformationAsync("philosowaffle", "peloton-to-garmin", Constants.AppVersion), Times.Never);
		}

		[Test]
		public async Task SyncAsync_When_EnrichmentReturnsMatchedIds_Should_PopulateEnrichedWorkoutIds()
		{
			// SETUP
			var mocker = new AutoMocker();
			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var enrichmentService = mocker.GetMock<IGarminActivityEnrichmentService>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { new Workout() { Status = "COMPLETE", Id = "1" } }.AsServiceResult());
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() });
			enrichmentService.Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
				.ReturnsAsync(new List<GarminEnrichmentResult> { new GarminEnrichmentResult { PelotonWorkoutId = "workout1", HasMatch = true } });

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.MergeResults.Should().ContainSingle().Which.PelotonWorkoutId.Should().Be("workout1");
			enrichmentService.Verify(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_EnrichmentThrows_Should_FallbackToNormalUpload()
		{
			// SETUP
			var mocker = new AutoMocker();
			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var enrichmentService = mocker.GetMock<IGarminActivityEnrichmentService>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			converter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { new Workout() { Status = "COMPLETE", Id = "1" } }.AsServiceResult());
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { new P2GWorkout() });
			enrichmentService.Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
				.ThrowsAsync(new Exception("Garmin API unavailable"));

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeTrue();
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_Should_Excluded_ExcludedWorkoutTypes()
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var db = mocker.GetMock<ISyncStatusDb>();
			var converter = mocker.GetMock<IConverter>();
			var garmin = mocker.GetMock<IGarminUploader>();
			var fileHandler = mocker.GetMock<IFileHandling>();
			var settingsService = mocker.GetMock<ISettingsService>();

			var settings = new Settings();
			settings.Format.Fit = true;
			settings.App.CheckForUpdates = false;
			settings.Peloton.ExcludeWorkoutTypes = new List<WorkoutType>() { WorkoutType.OutdoorCycling };
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			var syncStatus = new SyncServiceStatus();
			db.Setup(x => x.GetSyncStatusAsync()).Returns(Task.FromResult(syncStatus));

			var workout = new Workout() { Status = "COMPLETE", Id = "1", Is_Outdoor = true, Fitness_Discipline = FitnessDiscipline.Cycling };
			peloton.Setup(x => x.GetRecentWorkoutsAsync(0)).ReturnsAsync(new List<Workout>() { workout }.AsServiceResult());

			var p2gWorkout = new P2GWorkout() { Workout = workout };
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { p2gWorkout });

			// ACT
			var response = await service.SyncAsync(0);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.PelotonDownloadSuccess.Should().BeTrue();
			response.ConversionSuccess.Should().BeTrue();
			response.UploadToGarminSuccess.Should().BeNull();
			response.Errors.Should().BeNullOrEmpty();

			peloton.Verify(x => x.GetRecentWorkoutsAsync(0), Times.Once);
			converter.Verify(x => x.ConvertAsync(It.IsAny<P2GWorkout>()), Times.Never);
			garmin.Verify(x => x.UploadToGarminAsync(), Times.Never);
			db.Verify(x => x.UpsertSyncStatusAsync(It.IsAny<SyncServiceStatus>()), Times.Once);
			fileHandler.Verify(x => x.Cleanup(It.IsAny<string>()), Times.Never);
		}

		[TestCase("bad", new[] { "good", "bad" }, TestName = "SyncAsync_When_WorkoutFailsToConvert_Should_OnlyMarkConvertedWorkoutsSynced")]
		[TestCase("a,b", new[] { "good", "a", "b" }, TestName = "SyncAsync_When_StackedWorkoutFailsToConvert_Should_NotMarkAnyStackMemberSynced")]
		public async Task SyncAsync_When_WorkoutFailsToConvert_Should_NotMarkItSynced(string failingId, string[] requestedIds)
		{
			// SETUP
			var mocker = new AutoMocker();

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var converter = mocker.GetMock<IConverter>();
			var syncedDb = mocker.GetMock<ISyncedWorkoutsDb>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());

			var good = new P2GWorkout() { Workout = new Workout() { Id = "good" } };
			var bad = new P2GWorkout() { Workout = new Workout() { Id = failingId } };
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new[] { good, bad });

			converter.Setup(c => c.ConvertAsync(good)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });
			converter.Setup(c => c.ConvertAsync(bad)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Failed, ErrorMessage = "boom" });

			// ACT
			var response = await service.SyncAsync(requestedIds);

			// ASSERT
			response.SyncSuccess.Should().BeTrue();
			response.Errors.Should().ContainSingle(e => e.Message == "boom");
			syncedDb.Verify(x => x.MarkSyncedAsync(It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { "good" }))), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_UploadFormatConverterFails_Should_NotMarkSynced_Or_Enrich_EvenIfOtherFormatsSucceed()
		{
			// SETUP
			var mocker = new AutoMocker();

			var uploadConverter = new Mock<IConverter>();
			var otherConverter = new Mock<IConverter>();
			mocker.Use<IEnumerable<IConverter>>(new[] { uploadConverter.Object, otherConverter.Object });

			var service = mocker.CreateInstance<SyncService>();
			var peloton = mocker.GetMock<IPelotonService>();
			var syncedDb = mocker.GetMock<ISyncedWorkoutsDb>();
			var enrichment = mocker.GetMock<IGarminActivityEnrichmentService>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());

			var good = new P2GWorkout() { Workout = new Workout() { Id = "good" } };
			var bad = new P2GWorkout() { Workout = new Workout() { Id = "bad" } };
			peloton.Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new[] { good, bad });

			uploadConverter.Setup(c => c.ConvertAsync(good)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success, IsUploadFormat = true });
			uploadConverter.Setup(c => c.ConvertAsync(bad)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Failed, IsUploadFormat = true, ErrorMessage = "boom" });
			otherConverter.Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });

			enrichment.Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>())).ReturnsAsync(new List<GarminEnrichmentResult>());

			// ACT
			await service.SyncAsync(new[] { "good", "bad" });

			// ASSERT
			syncedDb.Verify(x => x.MarkSyncedAsync(It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { "good" }))), Times.Once);
			enrichment.Verify(e => e.EnrichAsync(It.Is<IEnumerable<P2GWorkout>>(w => w.SequenceEqual(new[] { good }))), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_NonUploadFormatFails_But_UploadFormatSucceeds_Should_MarkSynced()
		{
			// SETUP
			var mocker = new AutoMocker();

			var uploadConverter = new Mock<IConverter>();
			var otherConverter = new Mock<IConverter>();
			mocker.Use<IEnumerable<IConverter>>(new[] { uploadConverter.Object, otherConverter.Object });

			var service = mocker.CreateInstance<SyncService>();
			var syncedDb = mocker.GetMock<ISyncedWorkoutsDb>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());

			var workout = new P2GWorkout() { Workout = new Workout() { Id = "1" } };
			mocker.GetMock<IPelotonService>().Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new[] { workout });

			uploadConverter.Setup(c => c.ConvertAsync(workout)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success, IsUploadFormat = true });
			otherConverter.Setup(c => c.ConvertAsync(workout)).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Failed, ErrorMessage = "json failed" });

			// ACT
			await service.SyncAsync(new[] { "1" });

			// ASSERT
			syncedDb.Verify(x => x.MarkSyncedAsync(It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { "1" }))), Times.Once);
		}

		[Test]
		public async Task SyncAsync_SyncsFtp_EvenWithNoWorkouts_AndIgnoresFtpFailures()
		{
			var mocker = new AutoMocker();
			var service = mocker.CreateInstance<SyncService>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());
			var userData = new UserData { Cycling_Ftp_Source = CyclingFtpSource.Ftp_Workout_Source, Cycling_Workout_Ftp = 149 };
			mocker.GetMock<IPelotonService>().Setup(p => p.GetUserDataAsync()).ReturnsAsync(userData);
			mocker.GetMock<IPelotonService>().Setup(p => p.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>())).ReturnsAsync(new P2GWorkout[] { });
			var ftp = mocker.GetMock<IGarminFtpSyncService>();
			ftp.Setup(f => f.SyncCyclingFtpAsync(It.IsAny<UserData>())).ThrowsAsync(new Exception("Garmin down"));

			var response = await service.SyncAsync(new List<string>());

			response.SyncSuccess.Should().BeTrue();
			ftp.Verify(f => f.SyncCyclingFtpAsync(userData), Times.Once);
		}

		[Test]
		public async Task SyncAsync_When_PelotonReportsFailure_Should_FailTheSync_AndNotCallPelotonAgain()
		{
			var mocker = new AutoMocker();
			var service = mocker.CreateInstance<SyncService>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());
			var lastSuccess = new DateTime(2026, 1, 2);
			var syncStatus = new SyncServiceStatus() { LastSuccessfulSyncTime = lastSuccess };
			var db = mocker.GetMock<ISyncStatusDb>();
			db.Setup(x => x.GetSyncStatusAsync()).ReturnsAsync(syncStatus);
			var peloton = mocker.GetMock<IPelotonService>();
			peloton.Setup(x => x.GetRecentWorkoutsAsync(5)).ReturnsAsync(new ServiceResult<ICollection<Workout>>()
			{
				Successful = false,
				Error = new ServiceError() { Message = "Peloton blocked sign-in" },
			});

			var response = await service.SyncAsync(5);

			response.SyncSuccess.Should().BeFalse();
			response.PelotonDownloadSuccess.Should().BeFalse();
			response.Errors.Should().ContainSingle().Which.Message.Should().Contain("Peloton blocked sign-in");
			syncStatus.SyncStatus.Should().Be(Status.UnHealthy);
			syncStatus.LastErrorMessage.Should().Contain("Peloton blocked sign-in");
			syncStatus.LastSuccessfulSyncTime.Should().Be(lastSuccess);
			db.Verify(x => x.UpsertSyncStatusAsync(syncStatus), Times.Once);
			peloton.Verify(x => x.GetRecentWorkoutsAsync(5), Times.Once);
			peloton.VerifyNoOtherCalls();
		}

		[Test]
		public async Task SyncAsync_When_AWorkoutCannotBeDownloaded_Should_NotMarkItSynced()
		{
			var (service, mocker, synced) = BuildSync("good");

			var response = await service.SyncAsync(new[] { "good", "missing" });

			response.SyncSuccess.Should().BeTrue();
			response.Errors.Should().ContainSingle().Which.Message.Should().Contain("missing");
			synced.Should().Equal("good");
		}

		[TestCase(MergeStatus.Success, false, true, 0)]
		[TestCase(MergeStatus.OriginalRestored, false, true, 1)]
		[TestCase(MergeStatus.RestoreFailed, false, true, 1)]
		[TestCase(MergeStatus.NotMerged, false, true, 1)]
		[TestCase(MergeStatus.NotMerged, true, false, 1)]
		public async Task SyncAsync_MarksAMergedWorkoutSynced_UnlessItShouldBeRetried(MergeStatus status, bool shouldRetry, bool expectSynced, int expectedErrors)
		{
			var (service, mocker, synced) = BuildSync("other", "a,b");
			mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
				.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "a,b", HasMatch = true, MergeStatus = status, ShouldRetry = shouldRetry } });

			var response = await service.SyncAsync(new[] { "other", "a", "b" });

			response.Errors.Should().HaveCount(expectedErrors);
			synced.Distinct().Should().BeEquivalentTo(expectSynced ? new[] { "other", "a", "b" } : new[] { "other" });
		}

		[Test]
		public async Task SyncAsync_When_MergeFails_Should_NotUploadASecondActivity()
		{
			var (service, mocker, _) = BuildSync("a");
			var workingDir = Directory.CreateTempSubdirectory("p2g_test_");
			var originalWorkingDir = Statics.DefaultTempDirectory;
			Statics.DefaultTempDirectory = workingDir.FullName;
			try
			{
				var settings = new Settings();
				Directory.CreateDirectory(settings.App.UploadDirectory);
				var file = Path.Join(settings.App.UploadDirectory, "a_ride.fit");
				File.WriteAllText(file, "");
				mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);
				mocker.GetMock<IFileHandling>().Setup(f => f.DirExists(settings.App.UploadDirectory)).Returns(true);
				mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
					.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "a", HasMatch = true, MergeStatus = MergeStatus.NotMerged } });

				await service.SyncAsync(new[] { "a" });

				File.Exists(file).Should().BeFalse();
			}
			finally
			{
				Statics.DefaultTempDirectory = originalWorkingDir;
				workingDir.Delete(recursive: true);
			}
		}

		[Test]
		public async Task SyncAsync_When_UploadFailsAfterAMerge_Should_OnlyMarkTheMergedWorkoutSynced()
		{
			var (service, mocker, synced) = BuildSync("merged", "other");
			mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
				.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "merged", HasMatch = true } });
			mocker.GetMock<IGarminUploader>().Setup(x => x.UploadToGarminAsync()).ThrowsAsync(new Exception("Garmin down"));

			var response = await service.SyncAsync(new[] { "merged", "other" });

			response.SyncSuccess.Should().BeFalse();
			synced.Should().Equal("merged");
		}

		[TestCase(FitnessDiscipline.Caesar_Bootcamp, "Caesar_Bootcamp", "Row Bootcamp")]
		[TestCase(FitnessDiscipline.Caesar, "20 min Intervals Row", "20 min Intervals Row")]
		[TestCase(FitnessDiscipline.Caesar, null, "Just Row")]
		public void SyncedWorkoutInfo_UsesAReadableTitle(FitnessDiscipline discipline, string rideTitle, string expected)
			=> SyncedWorkoutInfo.From(new P2GWorkout { Workout = new Workout { Fitness_Discipline = discipline, Title = "Just Row", Ride = new Ride { Title = rideTitle } } })
				.Title.Should().Be(expected);

		private static P2GWorkout Row(string id, double? distance) => new()
		{
			Workout = new Workout { Id = id, Fitness_Discipline = FitnessDiscipline.Caesar, Ride = new Ride { Title = $"{id} class" } },
			WorkoutSamples = new WorkoutSamples
			{
				Duration = 1800,
				Summaries = new List<Summary> { new() { Slug = "distance", Value = distance, Display_Unit = "m" } },
				Metrics = new List<Metric> { new() { Slug = "stroke_rate", Values = new double?[] { null, 0 } } },
			},
		};

		[TestCase(false, TestName = "SyncAsync_DoesNotUploadARow_WithoutRowingData")]
		[TestCase(true, TestName = "SyncAsync_StillMergesARow_WithoutRowingData")]
		public async Task SyncAsync_EmptyRow(bool merged)
		{
			var (service, mocker, synced) = BuildSync();
			mocker.GetMock<IPelotonService>().Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>()))
				.ReturnsAsync(new[] { Row("empty", 0), Row("real", 6512) });
			var workingDir = Directory.CreateTempSubdirectory("p2g_test_");
			var originalWorkingDir = Statics.DefaultTempDirectory;
			Statics.DefaultTempDirectory = workingDir.FullName;
			try
			{
				var settings = new Settings();
				Directory.CreateDirectory(settings.App.UploadDirectory);
				foreach (var id in new[] { "empty", "real" })
					File.WriteAllText(Path.Join(settings.App.UploadDirectory, $"{id}_row.fit"), "");
				mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);
				mocker.GetMock<IFileHandling>().Setup(f => f.DirExists(settings.App.UploadDirectory)).Returns(true);
				if (merged)
					mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
						.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "empty", HasMatch = true } });

				var response = await service.SyncAsync(new[] { "empty", "real" });

				Directory.GetFiles(settings.App.UploadDirectory).Select(Path.GetFileName).Should().Equal("real_row.fit");
				response.SyncedWorkouts.Select(w => w.ToString()).Should().BeEquivalentTo(merged
					? new[] { "empty class (30 min)", "real class (30 min, 6,512 m)" }
					: new[] { "real class (30 min, 6,512 m)" });
				response.EmptyWorkouts.Should().HaveCount(merged ? 0 : 1);
				synced.Distinct().Should().BeEquivalentTo(new[] { "empty", "real" }, "an empty row stays empty, so it isn't tried again");
			}
			finally
			{
				Statics.DefaultTempDirectory = originalWorkingDir;
				workingDir.Delete(recursive: true);
			}
		}

		[Test]
		public async Task SyncAsync_When_GarminCannotBeSearched_Should_KeepAnEmptyRowForLater([Values] bool throws)
		{
			var (service, mocker, synced) = BuildSync();
			mocker.GetMock<IPelotonService>().Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>()))
				.ReturnsAsync(new[] { Row("empty", 0), Row("real", 6512) });
			var enrich = mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()));
			if (throws)
				enrich.ThrowsAsync(new Exception("Garmin down"));
			else
				enrich.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "empty", SearchFailed = true }, new() { PelotonWorkoutId = "real", SearchFailed = true } });

			var response = await service.SyncAsync(new[] { "empty", "real" });

			synced.Should().Equal("real");
			response.SyncedWorkouts.Select(w => w.Title).Should().Equal("real class");
			response.MergeResults.Should().BeEmpty();
			response.EmptyWorkouts.Should().BeEmpty();
			response.Errors.Should().ContainSingle().Which.Message.Should().Contain("empty class");
		}

		[Test]
		public async Task SyncAsync_When_MergeFailsForGood_Should_NotListItAsSynced()
		{
			var (service, mocker, _) = BuildSync("a");
			mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>()))
				.ReturnsAsync(new List<GarminEnrichmentResult> { new() { PelotonWorkoutId = "a", HasMatch = true, MergeStatus = MergeStatus.NotMerged } });

			(await service.SyncAsync(new[] { "a" })).SyncedWorkouts.Should().BeEmpty();
		}

		/// <summary>A sync where Peloton returns the given workouts and they all convert. Synced collects the IDs marked as synced.</summary>
		private static (SyncService Service, AutoMocker Mocker, List<string> Synced) BuildSync(params string[] workoutIds)
		{
			var mocker = new AutoMocker();
			var service = mocker.CreateInstance<SyncService>();
			mocker.GetMock<ISettingsService>().Setup(s => s.GetSettingsAsync()).ReturnsAsync(new Settings());
			// Stacked workouts carry every member's ID, joined with commas; Peloton returns them one by one.
			mocker.GetMock<IPelotonService>().Setup(x => x.GetWorkoutDetailsAsync(It.IsAny<ICollection<Workout>>()))
				.ReturnsAsync(workoutIds.SelectMany(id => id.Split(',')).Select(id => new P2GWorkout() { Workout = new Workout() { Id = id } }).ToArray());
			mocker.GetMock<IConverter>().Setup(c => c.ConvertAsync(It.IsAny<P2GWorkout>())).ReturnsAsync(new ConvertStatus() { Result = ConversionResult.Success });
			mocker.GetMock<IGarminActivityEnrichmentService>().Setup(e => e.EnrichAsync(It.IsAny<IEnumerable<P2GWorkout>>())).ReturnsAsync(new List<GarminEnrichmentResult>());
			var synced = new List<string>();
			mocker.GetMock<ISyncedWorkoutsDb>().Setup(x => x.MarkSyncedAsync(It.IsAny<IEnumerable<string>>()))
				.Callback((IEnumerable<string> ids) => synced.AddRange(ids)).Returns(Task.CompletedTask);
			return (service, mocker, synced);
		}
	}
}
