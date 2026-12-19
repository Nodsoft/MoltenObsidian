using System.ComponentModel;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Import.GitHubWiki;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Nodsoft.MoltenObsidian.Tool.Commands.Import;

[PublicAPI]
public sealed class ImportGitHubWikiSettings : CommandSettings
{
	[CommandArgument(0, "<LINK>"), Description("HTTPS URL of a GitHub wiki, wiki page, or repository.")]
	public string Link { get; set; } = "";

	[CommandArgument(1, "[LOCATION]"), Description("New or empty vault directory. Defaults to the current directory.")]
	public string Location { get; set; } = ".";

	[CommandOption("--obsidian-links"), Description("Use Obsidian wikilinks for simple internal page links.")]
	public bool UseObsidianLinks { get; set; }

	internal string Owner { get; private set; } = "";
	internal string Repository { get; private set; } = "";

	public override ValidationResult Validate()
	{
		const string invalidLink = "Expected a GitHub URL such as https://github.com/owner/project/wiki.";
		const string prefix = "https://github.com/";
		if (!Link.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !Uri.IsWellFormedUriString(Link, UriKind.Absolute))
		{
			return ValidationResult.Error(invalidLink);
		}

		// Read the original segments so URI normalization cannot silently change the repository.
		string path = Link[prefix.Length..].Split(['?', '#'], 2)[0];
		string[] parts = path.TrimEnd('/').Split('/');
		if (parts is not [var owner, var repository, ..]
			|| (parts.Length > 2 && !parts[2].Equals("wiki", StringComparison.OrdinalIgnoreCase))
			|| parts.Any(part => part is "." or ".."))
		{
			return ValidationResult.Error(invalidLink);
		}

		if (parts.Length == 2 && repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
		{
			string suffix = repository.EndsWith(".wiki.git", StringComparison.OrdinalIgnoreCase) ? ".wiki.git" : ".git";
			repository = repository[..^suffix.Length];
		}

		if (!IsName(owner) || !IsName(repository))
		{
			return ValidationResult.Error(invalidLink);
		}

		Owner = owner;
		Repository = repository;
		return ValidationResult.Success();

		static bool IsName(string value) => value is not ("" or "." or "..")
			&& value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
	}
}

[UsedImplicitly]
public sealed class ImportGitHubWikiCommand : AsyncCommand<ImportGitHubWikiSettings>
{
	public override ValidationResult Validate(CommandContext context, ImportGitHubWikiSettings settings)
		=> context.Remaining.Parsed.Any() || context.Remaining.Raw.Any()
			? ValidationResult.Error("Unexpected arguments. Run 'moltenobsidian import ghwiki --help' for usage.")
			: ValidationResult.Success();

	public override async Task<int> ExecuteAsync(CommandContext context, ImportGitHubWikiSettings settings, CancellationToken ct)
	{
		try
		{
			string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Location));
			DirectoryInfo directory = Directory.CreateDirectory(path);
			// Check the directory itself before the vault filters out ignored files and folders.
			if (directory.EnumerateFileSystemInfos().Any())
			{
				Console.Error.WriteLine($"The destination directory '{path}' must be empty.");
				return 1;
			}

			using var vault = FileSystemVault.FromDirectory(directory);
			var paths = await AnsiConsole.Status().StartAsync($"Importing {settings.Owner}/{settings.Repository} wiki...",
				_ => GitHubWikiImporter.ImportAsync(settings.Owner, settings.Repository, vault, settings.UseObsidianLinks, ct));
			AnsiConsole.MarkupLineInterpolated($"Imported [green]{paths.Count}[/] files into [green]{path}[/].");
			return 0;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
			or InvalidOperationException or InvalidDataException)
		{
			Console.Error.WriteLine($"GitHub wiki import failed. {ex.Message}");
			return 1;
		}
	}
}
