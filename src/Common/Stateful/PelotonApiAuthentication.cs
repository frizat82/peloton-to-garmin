using Common.Dto;
using System;

namespace Common.Stateful
{
	public class PelotonApiAuthentication
	{
		public string Email { get; set; }
		public string Password { get; set; }
		public string UserId { get; set; }
		public Token Token { get; set; }
		public DateTime ExpiresAt { get; set; }
		/// <summary>From when to look for a new access token, while this one still works.</summary>
		public DateTime RefreshAt { get; set; }
		/// <summary>The access token came from the refresh token, not from a login.</summary>
		public bool IsRefreshed { get; set; }

		public bool IsValid(PelotonSettings settings)
		{
			return IsFor(settings)
				&& !string.IsNullOrEmpty(UserId)
				&& !string.IsNullOrEmpty(Token.AccessToken)
				&& ExpiresAt > DateTime.UtcNow;
		}

		public bool CanRefresh(PelotonSettings settings)
		{
			return IsFor(settings)
				&& !string.IsNullOrEmpty(UserId)
				&& !string.IsNullOrWhiteSpace(Token?.RefreshToken);
		}

		private bool IsFor(PelotonSettings settings) => Email == settings.Email && Password == settings.Password;
	}

	public class Token
	{
		[System.Text.Json.Serialization.JsonPropertyName("access_token")]
		public string AccessToken { get; set; }

		[System.Text.Json.Serialization.JsonPropertyName("refresh_token")]
		public string RefreshToken { get; set; }

		[System.Text.Json.Serialization.JsonPropertyName("id_token")]
		public string IdToken { get; set; }

		public string Scope { get; set; }

		[System.Text.Json.Serialization.JsonPropertyName("token_type")]
		public string TokenType { get; set; }

		[System.Text.Json.Serialization.JsonPropertyName("expires_in")]
		public int ExpiresIn { get; set; }
	}
}
