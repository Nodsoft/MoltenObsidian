using System.ComponentModel;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Tool.Commands.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Spectre.Console;
using Spectre.Console.Cli;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Tool.Services;

namespace Nodsoft.MoltenObsidian.Tool.Commands.SSG;

/// <summary>
/// Specifies the command line arguments for the <see cref="GenerateStaticSite"/>.
/// </summary>
[PublicAPI]
public sealed class GenerateStaticSiteCommandSettings : CommandSettings
{
    [CommandOption("--from-folder <PATH_TO_VAULT>"), Description("Path to the local moltenobsidian vault")]
    public string LocalVaultPathString { get; private set; } = "";
    public DirectoryInfo? LocalVaultPath { get; private set; }

    [CommandOption("--from-url <PATH_TO_MANIFEST>"), Description("Full url to the manifest file for remote vault")]
    public string RemoteManifestUrlString { get; private set; } = "";
    public Uri? RemoteManifestUri { get; private set; }

    [CommandOption("-o|--output-path <OUTPUT_PATH>"), Description("Directory to write the output files to")]
    public string OutputPathString { get; private set; } = "";
    public DirectoryInfo? OutputPath { get; private set; }

    /// <summary>
    /// Prints Ignored folders, input and output directory
    /// </summary>
    [CommandOption("--debug", IsHidden = true)]
    public bool DebugMode { get; set; }

    [CommandOption("--ignored-files <IGNONRED_FOLDER>"), Description("Ignore these files when creating the static site.")]
    public string[]? IgnoredFiles { get; private set; } = [..FileSystemVault.DefaultIgnoredFiles];
    
    [CommandOption("--ignored-folders <IGNORED_FILES>"), Description("Ignore an entire directory when creating the static site.")]
    public string[]? IgnoredFolders { get; private set; } = [..FileSystemVault.DefaultIgnoredFolders];

    [CommandOption("--generate-manifest"), Description("Generate a manifest file for the local vault")]
    public bool GenerateManifest { get; private set; }

    [CommandOption("--include-page-trees"), Description("Include each note's heading tree in the manifest. Requires --generate-manifest.")]
    public bool IncludePageTrees { get; private set; }
    
    [CommandOption("--watch"), Description("Watch the vault for changes and regenerate the static site")]
    public bool Watch { get; private set; }
    
    public override ValidationResult Validate()
    {
        if (LocalVaultPathString is not "" && RemoteManifestUrlString is not "")
        {
            return ValidationResult.Error("--from-url and --from-folder options cannot be used together");
        }

        if (LocalVaultPathString is not (null or "") && (LocalVaultPath = new(LocalVaultPathString)) is { Exists: false })
        {
	        return ValidationResult.Error($"The vault path {LocalVaultPathString} does not exist");
        }

        if (OutputPathString is not (null or "") && (OutputPath = new(OutputPathString)) is { Exists: false })
        {
	        return ValidationResult.Error($"The output path '{OutputPath}' does not exist.");
        }
        
        if (GenerateManifest && RemoteManifestUrlString is not (null or ""))
        {
	        return ValidationResult.Error("Cannot generate a manifest for a remote vault");
        }

        if (IncludePageTrees && !GenerateManifest)
        {
            return ValidationResult.Error("--include-page-trees requires --generate-manifest.");
        }

        if (Watch && LocalVaultPath is null)
		{
	        return ValidationResult.Error("You can only use --watch with local vaults.");
		}
        
        OutputPath ??= new(Environment.CurrentDirectory);

        if (!string.IsNullOrEmpty(RemoteManifestUrlString))
        {
	        if (!Uri.IsWellFormedUriString(RemoteManifestUrlString, UriKind.Absolute))
            {
                return ValidationResult.Error($"The url {RemoteManifestUrlString} is not valid or is not an absolute path");
            }
            
            RemoteManifestUri = new(RemoteManifestUrlString);
            
            if (RemoteManifestUri.Scheme is not ("ftp" or "ftps" or "http" or "https"))
            {
				return ValidationResult.Error("The url protocol must be http or ftp");
            }
        }

        return ValidationResult.Success();
    }

}

/// <summary>
/// Provides a command that allows you to generate static vault assets that can be used anywhere <see cref="GenerateStaticSite"/>.
/// </summary>
[UsedImplicitly]
public sealed class GenerateStaticSite : AsyncCommand<GenerateStaticSiteCommandSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, GenerateStaticSiteCommandSettings settings, CancellationToken ct)
	{
		IVault vault = await StaticSiteGenerator.CreateReadVaultAsync(settings);
		
		if (settings.DebugMode)
        {
        	AnsiConsole.Console.MarkupLine(/*lang=md*/$"[grey]Ignoring folders:[/] {string.Join("[grey], [/]", settings.IgnoredFolders ?? ["*None*"])}");
        	AnsiConsole.Console.MarkupLine(/*lang=md*/$"[grey]Ignoring files:[/] {string.Join("[grey], [/]", settings.IgnoredFiles ?? ["*None*"])}");

        	AnsiConsole.Console.MarkupLine(settings.OutputPath is null
        		? /*lang=md*/$"[grey]Output path defaulted to current directory: [/]{Environment.CurrentDirectory}"
        		: /*lang=md*/$"[grey]Output path set: [/]{settings.OutputPath}"
        	);
        }

		string[] ignoredFiles = settings.IgnoredFiles ?? [..FileSystemVault.DefaultIgnoredFiles];
		string[] ignoredFolders = settings.IgnoredFolders ?? [..FileSystemVault.DefaultIgnoredFolders];

		async Task GenerateSiteAsync()
		{
			// Use the same selection for the outline, file list and exported assets on each rebuild.
			var files = vault.Files.Where(pair => !StaticSiteGenerator.IsIgnored(pair.Key, ignoredFolders, ignoredFiles)).ToArray();
			if (settings.GenerateManifest)
			{
				await GenerateManifestCommand.GenerateManifestAsync(vault.Name, files.Select(pair => pair.Value), settings.OutputPath!,
					settings.DebugMode, settings.IncludePageTrees, _ => true, ct);
			}

			await WriteStaticFilesAsync(files, settings.OutputPath!, ct);
		}

		await GenerateSiteAsync();

		if (settings.Watch)
		{
			await AnsiConsole.Console.Status().StartAsync("Watching vault for changes...", async ctx =>
			{
				ctx.Spinner(Spinner.Known.Dots);
				ctx.SpinnerStyle(Style.Parse("purple bold"));

				// Watch for changes
				vault.VaultUpdate += async (_, args) =>
				{
					try
					{
						if (args.Entity.Path is RemoteVaultManifest.ManifestFileName)
						{
							AnsiConsole.MarkupLine(/*lang=md*/"[grey]Manifest update detected. Ignoring...[/]");
							return;
						}
					
						// Print a status message.
						AnsiConsole.MarkupLine(/*lang=md*/$"[grey]Vault update detected (Entity name: [/]{args.Entity.Path}[grey], Change type: [/]{args.Type})");
						AnsiConsole.MarkupLine(/*lang=md*/"[blue]Regenerating SSG assets...[/]");

						await GenerateSiteAsync();
					}
					catch (Exception e)
					{
						// Print an error message.
						AnsiConsole.MarkupLine(/*lang=md*/"[red]An error occurred while regenerating the manifest:[/]");
						AnsiConsole.WriteException(e, ExceptionFormats.ShortenEverything);
					}
				};
				
				await Task.Delay(-1, ct);
			});
		}
		
		return 0;
	}

    private static async Task WriteStaticFilesAsync(IEnumerable<KeyValuePair<string, IVaultFile>> files, DirectoryInfo outputDirectory, CancellationToken ct)
	{
		AnsiConsole.MarkupLine(/*lang=md*/"Generating static assets...");
		
		foreach (KeyValuePair<string, IVaultFile> pathFilePair in files)
		{
			List<InfoDataPair> fileData = await StaticSiteGenerator.CreateOutputFilesAsync(outputDirectory.ToString(), pathFilePair, ct);
			await Task.WhenAll(fileData.Select(idp => WriteDataAsync(idp, ct)));
		}
		
		AnsiConsole.Console.MarkupLine(/*lang=md*/$"Wrote static files to [green link]{outputDirectory.FullName}[/].");
	}
    
    private static async Task WriteDataAsync(InfoDataPair pair, CancellationToken ct)
    {
	    if (!pair.FileInfo.Directory!.Exists)
	    {
		    pair.FileInfo.Directory.Create();
	    }
	    
	    await using FileStream stream = pair.FileInfo.Open(FileMode.Create, FileAccess.Write);
	    await stream.WriteAsync(pair.FileData, ct);
	    await stream.FlushAsync(ct);
    }
}
