using Common.Dto;
using Common.Dto.Peloton;
using HandlebarsDotNet;
using System.IO;
using System.Web;

namespace Common.Helpers;

public static class WorkoutHelper
{
	public const char SpaceSeparator = '_';
	public const char InvalidCharacterReplacer = '-';
	public const char Space = ' ';

	private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

	/// <summary>The class title to show people. Null when there is none.</summary>
	public static string GetDisplayTitle(Workout workout)
	{
		var title = workout.Ride?.Title;

		// Peloton sometimes returns the fitness discipline name as the ride title
		// (e.g. "Caesar_Bootcamp", "Circuit") rather than the actual class title.
		// Use a friendly name in those cases.
		if (title == workout.Fitness_Discipline.ToString())
			title = workout.Fitness_Discipline switch
			{
				FitnessDiscipline.Caesar_Bootcamp => "Row Bootcamp",
				FitnessDiscipline.Circuit => "Tread Bootcamp",
				FitnessDiscipline.Bike_Bootcamp => "Cycling Bootcamp",
				_ => workout.Name,
			};

		return string.IsNullOrWhiteSpace(title) ? null : title;
	}

	public static string GetTitle(Workout workout, Format settings)
	{
		var rideTitle = workout.Ride?.Title ?? workout.Id;
		var instructorName = workout.Ride?.Instructor?.Name;

		var templateData = new
		{
			PelotonWorkoutTitle = rideTitle,
			PelotonInstructorName = instructorName
		};

		var template = settings.WorkoutTitleTemplate;
		if (string.IsNullOrWhiteSpace(template))
			template = new Format().WorkoutTitleTemplate;

		var compiledTemplate = Handlebars.Compile(template);
		var title = compiledTemplate(templateData);

		var cleanedTitle = title.Replace(Space, SpaceSeparator);

		foreach (var c in InvalidFileNameChars)
		{
			cleanedTitle = cleanedTitle.Replace(c, InvalidCharacterReplacer);
		}

		var result = HttpUtility.HtmlDecode(cleanedTitle);
		return result;
	}

	public static string GetUniqueTitle(Workout workout, Format settings)
	{
		return $"{workout.Id}_{GetTitle(workout, settings)}";
	}

	public static string GetWorkoutIdFromFileName(string filePath)
	{
		var fileName = Path.GetFileNameWithoutExtension(filePath);
		var parts = fileName.Split(SpaceSeparator);
		return parts[0];
	}
}
