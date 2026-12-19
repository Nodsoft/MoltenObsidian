// See https://aka.ms/new-console-template for more information

using System.Diagnostics;
using System.Reflection;
using Nodsoft.MoltenObsidian.Tool.Commands.Export;
using Nodsoft.MoltenObsidian.Tool.Commands.Import;
using Nodsoft.MoltenObsidian.Tool.Commands.Manifest;
using Nodsoft.MoltenObsidian.Tool.Commands.SSG;
using Spectre.Console.Cli;

CommandApp app = new();

app.Configure(static config =>
{
	config.SetApplicationName("moltenobsidian");
	config.SetApplicationVersion(
		typeof(Program).Assembly
			.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
			?.InformationalVersion ?? "unknown");

#if DEBUG
	if (Debugger.IsAttached)
	{
		config.PropagateExceptions();
	}
	config.ValidateExamples();
#endif
	
	config.AddBranch("export", static exportConfig =>
	{
		exportConfig.SetDescription("Export an editable vault");
		exportConfig.AddCommand<ExportArchiveCommand>("archive")
			.WithDescription("Archive a local or remote vault as ZIP, TAR.GZ, TAR.BZ2 or TAR.ZST.")
			.WithExample("export", "archive", "--from-folder", "./Vault", "-o", "Vault.zip")
			.WithExample("export", "archive", "--from-url", "https://example.org/", "-o", "V.zip");
	});

	config.AddBranch("import", static importConfig =>
	{
		importConfig.SetDescription("Import content into a local vault");
		importConfig.AddCommand<ImportGitHubWikiCommand>("ghwiki")
			.WithDescription("Import a GitHub wiki and its attachments into a new or empty local directory.")
			.WithExample("import", "ghwiki", "https://github.com/owner/project/wiki", "./Vault");
	});

	config.AddBranch("manifest", static manifestConfig =>
	{
		manifestConfig.SetDescription("Manage manifests");
		manifestConfig.AddCommand<GenerateManifestCommand>("generate");
	});
	
	config.AddBranch("ssg", static generateConfig =>
	{
		generateConfig.SetDescription("Generate static vault assets");
		generateConfig.AddCommand<GenerateStaticSite>("generate");
	});
});

return await app.RunAsync(args);
