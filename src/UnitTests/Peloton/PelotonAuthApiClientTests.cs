using Common;
using Common.Database;
using Common.Dto;
using Common.Service;
using Common.Stateful;
using FluentAssertions;
using Flurl.Http;
using Flurl.Http.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Moq;
using NUnit.Framework;
using Peloton.Auth;
using Peloton.Dto;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace UnitTests.PelotonTests
{
	public class PelotonAuthApiClientTests
	{
		/// <summary>Signs in against a fake Peloton whose credentials step answers with <paramref name="status"/>.</summary>
		private static Task<global::Common.Stateful.PelotonApiAuthentication> SignInWhenLoginAnswers(HttpTest http, string body, int status)
		{
			var settings = new Settings();
			settings.Peloton.Email = "rider@example.com";
			settings.Peloton.Password = "not-a-real-password";
			var settingsService = new Mock<ISettingsService>();
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);

			http.RespondWith("", 200, new { Set_Cookie = "_csrf=token; Path=/usernamepassword/login" });
			http.RespondWith(body, status);
			return new PelotonAuthApiClient(settingsService.Object).Authenticate();
		}

		[Test]
		public async Task Authenticate_WhenPelotonBlocksTooManyLogins_ReportsTheBlock()
		{
			using var http = new HttpTest();

			var act = () => SignInWhenLoginAnswers(http, "{\"statusCode\":429,\"name\":\"AnomalyDetected\",\"code\":\"too_many_attempts\"}", 429);

			(await act.Should().ThrowAsync<PelotonAuthenticationError>())
				.WithMessage("*too many recent login attempts (HTTP 429)*too_many_attempts*");
		}

		[Test]
		public async Task Authenticate_WhenPelotonRejectsTheLogin_ReportsTheStatus()
		{
			using var http = new HttpTest();

			var act = () => SignInWhenLoginAnswers(http, "{\"code\":\"access_denied\"}", 403);

			(await act.Should().ThrowAsync<PelotonAuthenticationError>())
				.WithMessage("*HTTP 403*access_denied*");
		}

		private const string TokenUrl = "https://auth.onepeloton.com/oauth/token";

		/// <summary>A client whose saved sign-in is <paramref name="saved"/>, using the real sign-in cache.</summary>
		private static (PelotonAuthApiClient Client, ISettingsService Settings) BuildClient(PelotonApiAuthentication saved)
		{
			var settings = new Settings();
			settings.Peloton.Email = "rider@example.com";
			settings.Peloton.Password = "not-a-real-password";
			var db = new Mock<ISettingsDb>();
			db.Setup(d => d.GetSettingsAsync(1)).ReturnsAsync(settings);
			var service = new SettingsService(db.Object, new MemoryCache(new MemoryCacheOptions()), new ConfigurationBuilder().Build(), Mock.Of<IFileHandling>());
			if (saved is not null)
				service.SetPelotonApiAuthentication(saved);
			return (new PelotonAuthApiClient(service), service);
		}

		private static PelotonApiAuthentication SavedSignIn(TimeSpan expiresIn) => new()
		{
			Email = "rider@example.com",
			Password = "not-a-real-password",
			UserId = "user1",
			Token = new Token() { AccessToken = "old-access", RefreshToken = "old-refresh" },
			ExpiresAt = DateTime.UtcNow + expiresIn,
			RefreshAt = DateTime.UtcNow + expiresIn - TimeSpan.FromHours(1),
		};

		/// <summary>Fakes a full password login: the login page, the credentials, the redirect with a code, and the token.</summary>
		private static void FakePasswordLogin(HttpTest http, int expiresIn = 172800)
		{
			http.ForCallsTo("*/authorize*").RespondWith("", 200, new { Set_Cookie = "_csrf=token; Path=/usernamepassword/login" });
			http.ForCallsTo("*/usernamepassword/login").RespondWith("", 200, new { Location = "https://members.onepeloton.com/callback?code=abc" });
			http.ForCallsTo("*/callback*").RespondWith("");
			http.ForCallsTo(TokenUrl).WithRequestBody("*authorization_code*").RespondWithJson(new { access_token = "login-access", refresh_token = "login-refresh", expires_in = expiresIn });
			http.ForCallsTo("*/api/me").RespondWithJson(new { id = "user1" });
		}

		private static void FakeRefresh(HttpTest http, object body, int status = 200) =>
			http.ForCallsTo(TokenUrl).WithRequestBody("*grant_type=refresh_token*").RespondWithJson(body, status);

		private static int PasswordLogins(HttpTest http) => http.CallLog.Count(c => c.Request.Url.Path.EndsWith("/usernamepassword/login"));

		[TestCase(172800, 48, 47)]
		[TestCase(3600, 1, 0.5)]
		public async Task Authenticate_ReadsTheTokenLifetimeAsSeconds(int expiresIn, double expiresInHours, double refreshInHours)
		{
			using var http = new HttpTest();
			FakePasswordLogin(http, expiresIn);
			var (client, _) = BuildClient(null);

			var auth = await client.Authenticate();

			auth.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(expiresInHours), TimeSpan.FromMinutes(1));
			auth.RefreshAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(refreshInHours), TimeSpan.FromMinutes(1));
		}

		[Test]
		public async Task Authenticate_WhenExpired_UsesTheRefreshToken_AndKeepsItIfNoNewOneIsSent()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { access_token = "new-access", expires_in = 172800 });
			var (client, settings) = BuildClient(SavedSignIn(TimeSpan.FromHours(-1)));

			var auth = await client.Authenticate();

			auth.Token.AccessToken.Should().Be("new-access");
			auth.UserId.Should().Be("user1");
			settings.GetPelotonApiAuthentication("rider@example.com").Token.RefreshToken.Should().Be("old-refresh");
			http.CallLog.Should().ContainSingle();
		}

		[Test]
		public async Task Authenticate_WhenRefreshFailsTemporarily_KeepsTheRefreshToken_AndDoesNotLogIn()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { error = "unavailable" }, 503);
			var (client, settings) = BuildClient(SavedSignIn(TimeSpan.FromHours(-1)));

			await client.Invoking(c => c.Authenticate()).Should().ThrowAsync<FlurlHttpException>();

			settings.GetPelotonApiAuthentication("rider@example.com").Token.RefreshToken.Should().Be("old-refresh");
			http.CallLog.Should().ContainSingle();
		}

		[Test]
		public async Task Authenticate_WhenAnEarlyRefreshFails_KeepsUsingTheCurrentToken()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { error = "unavailable" }, 503);
			var (client, _) = BuildClient(SavedSignIn(TimeSpan.FromMinutes(50)));

			(await client.Authenticate()).Token.AccessToken.Should().Be("old-access");
			(await client.Authenticate()).Token.AccessToken.Should().Be("old-access");

			http.CallLog.Should().ContainSingle();
		}

		[Test]
		public async Task Reauthenticate_WhenTheRefreshedTokenIsRefusedToo_LogsIn()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { access_token = "new-access", expires_in = 172800 });
			FakePasswordLogin(http);
			var refused = SavedSignIn(TimeSpan.FromHours(40));
			var (client, _) = BuildClient(refused);

			var refreshed = await client.ReauthenticateAsync(refused);
			var auth = await client.ReauthenticateAsync(refreshed);

			auth.Token.AccessToken.Should().Be("login-access");
			PasswordLogins(http).Should().Be(1);
		}

		[Test]
		public async Task Authenticate_WhenTheAccountChangesDuringALogin_DoesNotReuseThatLogin()
		{
			var release = new TaskCompletionSource();
			using var http = new HttpTest();
			http.ForCallsTo("*/usernamepassword/login").RespondWith(() => new HeldBackContent(release.Task, "{}"), 429);
			FakePasswordLogin(http);
			var (client, settings) = BuildClient(null);

			var first = client.Authenticate();
			(await settings.GetSettingsAsync()).Peloton.Password = "another-password";
			var second = client.Authenticate();
			release.SetResult();
			foreach (var call in new[] { first, second })
				await call.Invoking(c => c).Should().ThrowAsync<PelotonAuthenticationError>();

			PasswordLogins(http).Should().Be(2);
		}

		[Test]
		public async Task Authenticate_WhenTheRefreshTokenIsRejected_LogsInOnce()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { error = "invalid_grant" }, 403);
			FakePasswordLogin(http);
			var (client, _) = BuildClient(SavedSignIn(TimeSpan.FromHours(-1)));

			var auth = await client.Authenticate();

			auth.Token.AccessToken.Should().Be("login-access");
			PasswordLogins(http).Should().Be(1);
		}

		[Test]
		public async Task Authenticate_WhenCalledInParallel_SharesOneLogin([Values] bool loginSucceeds)
		{
			// The login can't finish until every caller has asked for one.
			var allAsked = new TaskCompletionSource();
			using var http = new HttpTest();
			if (loginSucceeds)
				http.ForCallsTo(TokenUrl).RespondWith(() => new HeldBackContent(allAsked.Task, """{"access_token":"login-access","expires_in":172800}"""));
			else
				http.ForCallsTo("*/usernamepassword/login").RespondWith(() => new HeldBackContent(allAsked.Task, "{}"), 429);
			FakePasswordLogin(http);
			var (client, _) = BuildClient(null);

			var calls = Enumerable.Range(0, 10).Select(_ => client.Authenticate()).ToList();
			allAsked.SetResult();
			try { await Task.WhenAll(calls); } catch (PelotonAuthenticationError) { }

			calls.Should().OnlyContain(c => c.IsCompletedSuccessfully == loginSucceeds);
			PasswordLogins(http).Should().Be(1);
		}

		[Test]
		public async Task Authenticate_WhenRefused_WaitsBeforeTryingTheSameAccountAgain()
		{
			using var http = new HttpTest();
			http.ForCallsTo("*/usernamepassword/login").RespondWith("{}", 429);
			FakePasswordLogin(http);
			var settings = new Settings();
			settings.Peloton.Email = "rider@example.com";
			settings.Peloton.Password = "not-a-real-password";
			var settingsService = new Mock<ISettingsService>();
			settingsService.Setup(s => s.GetSettingsAsync()).ReturnsAsync(settings);
			var clock = new Clock();
			var client = new PelotonAuthApiClient(settingsService.Object, clock);
			async Task<int> LoginsAfterAnotherTry()
			{
				await client.Invoking(c => c.Authenticate()).Should().ThrowAsync<PelotonAuthenticationError>();
				return PasswordLogins(http);
			}

			(await LoginsAfterAnotherTry()).Should().Be(1);
			clock.Now += TimeSpan.FromMinutes(14);
			(await LoginsAfterAnotherTry()).Should().Be(1);
			clock.Now += TimeSpan.FromMinutes(1);
			(await LoginsAfterAnotherTry()).Should().Be(2);

			settings.Peloton.Password = "corrected-password";
			(await LoginsAfterAnotherTry()).Should().Be(3, "new credentials are tried right away");
		}

		private class Clock : TimeProvider
		{
			public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
			public override DateTimeOffset GetUtcNow() => Now;
		}

		private class HeldBackContent(Task until, string body) : HttpContent
		{
			protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
			{
				await until;
				await stream.WriteAsync(Encoding.UTF8.GetBytes(body));
			}

			protected override bool TryComputeLength(out long length)
			{
				length = 0;
				return false;
			}
		}

		[Test]
		public async Task Reauthenticate_ReplacesARefusedSignInOnlyOnce()
		{
			using var http = new HttpTest();
			FakeRefresh(http, new { access_token = "new-access", refresh_token = "new-refresh", expires_in = 172800 });
			var refused = SavedSignIn(TimeSpan.FromHours(40));
			var (client, _) = BuildClient(refused);

			(await client.ReauthenticateAsync(refused)).Token.AccessToken.Should().Be("new-access");
			(await client.ReauthenticateAsync(refused)).Token.AccessToken.Should().Be("new-access");

			http.CallLog.Should().ContainSingle();
		}
	}
}
