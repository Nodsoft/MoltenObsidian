using System.Text.Json;
using Nodsoft.MoltenObsidian.Tool.Commands.Manifest;

namespace Nodsoft.MoltenObsidian.Tool.Tests.Specifications;

/// <summary>Vault recognition and the overwrite decision are independent of terminal interactivity.</summary>
public sealed class ManifestCommandTests
{
	/// <summary>Only a directory directly under the selected root identifies an Obsidian vault.</summary>
	[Test]
	[Property("Description", "A nested .obsidian directory or a file named .obsidian fails vault validation unless force is enabled.")]
	public async Task Validate_RequiresARootMarkerUnlessForced()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("nested/.obsidian");
		cli.WriteText(".obsidian", "A file is not a vault marker");
		var settings = new GenerateManifestSettings { VaultPathStr = cli.Root.FullName };

		await Assert.That(settings.Validate().Successful).IsFalse();
		settings.Force = true;
		await Assert.That(settings.Validate().Successful).IsTrue();
		await Assert.That(settings.VaultPath.FullName).IsEqualTo(cli.Root.FullName);
		await Assert.That(settings.OutputPath).IsNull();
	}

	/// <summary>Only an existing file requires a decision, which must occur before truncating it.</summary>
	[Test]
	[Property("Description", "Manifest generation requests approval only for an existing file and preserves its contents when approval is denied.")]
	[Arguments(false, false)]
	[Arguments(true, false)]
	[Arguments(true, true)]
	public async Task GenerateManifest_RespectsOverwriteDecision(bool exists, bool approve)
	{
		await using var cli = new CliWorkspace();
		const string name = "moltenobsidian.manifest.json";
		if (exists) cli.WriteText(name, "Existing data");
		var prompts = new List<string>();

		await GenerateManifestCommand.GenerateManifestAsync("Vault", [], cli.Root,
			debugMode: false, includePageTrees: false, file =>
			{
				prompts.Add(file.FullName);
				return approve;
			}, TestContext.Current!.Execution.CancellationToken);

		await Assert.That(prompts).IsEquivalentTo(exists ? new[] { cli.PathTo(name) } : Array.Empty<string>());
		if (exists && !approve)
			await Assert.That(cli.ReadText(name)).IsEqualTo("Existing data");
		else
			await Assert.That(JsonElement.Parse(cli.ReadText(name)).GetProperty("name").GetString()).IsEqualTo("Vault");
	}
}
