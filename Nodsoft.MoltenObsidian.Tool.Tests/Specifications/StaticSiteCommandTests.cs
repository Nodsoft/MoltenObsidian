using Nodsoft.MoltenObsidian.Tool.Commands.SSG;
using Nodsoft.MoltenObsidian.Tool.Services;
using Spectre.Console.Cli;

namespace Nodsoft.MoltenObsidian.Tool.Tests.Specifications;

/// <summary>Specifies the accepted remote sources and how vault-relative filters are matched.</summary>
public sealed class StaticSiteCommandTests
{
	/// <summary>Bind the real settings via Spectre without opening a connection to any remote service.</summary>
	[Test]
	[Property("Description", "A supported remote URL sets the manifest URI, leaves the local vault unset and defaults output to the working directory.")]
	[Arguments("http")]
	[Arguments("https")]
	[Arguments("ftp")]
	[Arguments("ftps")]
	public async Task FromUrl_AcceptsSupportedManifestSchemes(string scheme)
	{
		string url = $"{scheme}://example.invalid/docs/moltenobsidian.manifest.json";
		GenerateStaticSiteCommandSettings? parsed = null;
		var app = new CommandApp();
		app.Configure(config =>
		{
			config.PropagateExceptions();
			config.AddDelegate<GenerateStaticSiteCommandSettings>("generate", (_, settings, _) =>
			{
				parsed = settings;
				return 0;
			});
		});

		int result = await app.RunAsync(["generate", "--from-url", url], TestContext.Current!.Execution.CancellationToken);
		await Assert.That(result).IsEqualTo(0);
		await Assert.That(parsed!.RemoteManifestUri).IsEqualTo(new Uri(url));
		await Assert.That(parsed.LocalVaultPath).IsNull();
		await Assert.That(parsed.OutputPath!.FullName).IsEqualTo(Environment.CurrentDirectory);
	}

	/// <summary>Folder prefixes end at a slash and file filters match the entire ordinal path.</summary>
	[Test]
	[Property("Description", "Exclude descendants of Docs/Drafts and the exact file Docs/Secret.md while preserving similarly named paths.")]
	[Arguments("Docs/Drafts/Private.md", true)]
	[Arguments("Docs/Drafts/Sub/Private.md", true)]
	[Arguments("Docs/Drafts.md", false)]
	[Arguments("Docs/DraftsPublished/Note.md", false)]
	[Arguments("More/Docs/Drafts/Note.md", false)]
	[Arguments("Docs/Secret.md", true)]
	[Arguments("Docs/secret.md", false)]
	[Arguments("Secret.md", false)]
	public async Task IsIgnored_MatchesOnlySelectedPaths(string path, bool ignored)
	{
		await Assert.That(StaticSiteGenerator.IsIgnored(path, ["Docs/Drafts"], ["Docs/Secret.md"])).IsEqualTo(ignored);
	}
}
