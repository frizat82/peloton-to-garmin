namespace SharedUI;

public static class PaceFormat
{
	/// <summary>Seconds as m:ss.</summary>
	public static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

	/// <summary>A target pace, e.g. "2:15–2:24". Without a slow limit any slower pace is fine.</summary>
	public static string Range(int? fast, int? slow) => (fast, slow) switch
	{
		(int f, int s) => $"{Clock(f)}–{Clock(s)}",
		(int f, null) => $"{Clock(f)} or slower",
		_ => "",
	};
}
