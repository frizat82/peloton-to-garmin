using Common.Stateful;
using FluentAssertions;
using Flurl.Http;
using Flurl.Http.Testing;
using Moq;
using Moq.AutoMock;
using NUnit.Framework;
using Peloton;
using Peloton.Auth;
using System.IO;
using System.Threading.Tasks;
using UnitTests.UnitTestHelpers;

namespace UnitTests.PelotonTests
{
	public class ApiClientTests
	{
		private string DataDirectory = Path.Join(FileHelper.DataDirectory, "peloton_responses");

		[Test]
		public async Task RowingWorkout_CanBe_Deserialized_To_Workout()
		{
			var autoMocker = new AutoMocker();
			var apiClient = autoMocker.CreateInstance<ApiClient>();
			autoMocker.GetMock<IPelotonAuthApiClient>().Setup(x => x.Authenticate())
			.ReturnsAsync(new PelotonApiAuthentication() { Token = new() });

			var responseData = await FileHelper.ReadTextFromFileAsync(Path.Join(DataDirectory, "rower_sample.json"));

			var httpMock = new HttpTest();
			httpMock
				.ForCallsTo("https://api.onepeloton.com/api/user/blah/workouts")
				.WithVerb("GET")
				.RespondWith(responseData, 200);

			await apiClient.GetWorkoutsAsync(5, 0);

			httpMock.ShouldHaveMadeACall();
		}

		[Test]
		public async Task RowingWorkout_CanBe_Deserialized_To_WorkoutSamples()
		{
			var autoMocker = new AutoMocker();
			var apiClient = autoMocker.CreateInstance<ApiClient>();
			autoMocker.GetMock<IPelotonAuthApiClient>().Setup(x => x.Authenticate())
			.ReturnsAsync(new PelotonApiAuthentication() { Token = new() });

			var responseData = await FileHelper.ReadTextFromFileAsync(Path.Join(DataDirectory, "rower_performance_graph.json"));

			var httpMock = new HttpTest();
			httpMock
				.ForCallsTo("https://api.onepeloton.com/api/workout/0/performance_graph")
				.WithVerb("GET")
				.RespondWith(responseData, 200);

			await apiClient.GetWorkoutSamplesByIdAsync("0");

			httpMock.ShouldHaveMadeACall();
		}

		[Test]
		public async Task WhenPelotonRefusesTheSavedSignIn_GetsANewOne_AndTriesOnceMore([Values] bool newOneWorks)
		{
			var autoMocker = new AutoMocker();
			var apiClient = autoMocker.CreateInstance<ApiClient>();
			var refused = new PelotonApiAuthentication() { Token = new() { AccessToken = "refused" } };
			var auth = autoMocker.GetMock<IPelotonAuthApiClient>();
			auth.Setup(x => x.Authenticate()).ReturnsAsync(refused);
			auth.Setup(x => x.ReauthenticateAsync(refused)).ReturnsAsync(new PelotonApiAuthentication() { Token = new() { AccessToken = "new" } });

			using var http = new HttpTest();
			http.RespondWith("", 401);
			http.RespondWith("{}", newOneWorks ? 200 : 401);

			var act = () => apiClient.GetWorkoutByIdAsync("0");

			if (newOneWorks) await act.Should().NotThrowAsync();
			else await act.Should().ThrowAsync<FlurlHttpException>();
			http.CallLog.Should().HaveCount(2);
			http.ShouldHaveCalled("*/workout/0*").WithOAuthBearerToken("new").Times(1);
		}
	}
}
