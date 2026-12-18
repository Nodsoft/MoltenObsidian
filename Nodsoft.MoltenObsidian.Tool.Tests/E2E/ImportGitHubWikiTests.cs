using System.Diagnostics;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Runs the import command and Git against an isolated, offline repository.</summary>
public sealed class ImportGitHubWikiTests
{
	private const string Wiki = "https://github.com/owner/project/wiki";

	/// <summary>A page URL imports the whole wiki, including navigation and binary attachments.</summary>
	[Test]
	[Property("Description", "Importing a wiki page URL creates the full vault in the selected directory, rewrites links in the requested style and preserves attachment bytes.")]
	[Arguments(null, false, "[Read](Docs/Guide.md#intro)")]
	[Arguments(null, true, "[[Docs/Guide.md#intro|Read]]")]
	[Arguments("./My Vault/", true, "[[Docs/Guide.md#intro|Read]]")]
	public async Task Import_WritesVaultWithRequestedLinkStyle(string? location, bool obsidianLinks, string expectedLink)
	{
		await using var cli = new CliWorkspace();
		byte[] image = [0, 255, 128, 1, 10];
		DirectoryInfo wiki = cli.CreateDirectory("project.wiki.git");
		cli.WriteText("project.wiki.git/Home.md", $"[Read]({Wiki}/Guide#intro)");
		cli.WriteText("project.wiki.git/_Sidebar.md", "# Docs\n- [Guide](Guide)");
		cli.WriteText("project.wiki.git/Guide.md", "# Intro\n![Image](img/photo.png)");
		cli.WriteBytes("project.wiki.git/img/photo.png", image);
		await GitAsync("init", "--quiet");
		await GitAsync("add", ".");
		await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "Wiki");

		ProcessStartInfo start = Import(cli, $"{Wiki}/Guide");
		string destination = location ?? "current";
		if (location is null) start.WorkingDirectory = cli.CreateDirectory(destination).FullName;
		else start.ArgumentList.Add(location);
		if (obsidianLinks) start.ArgumentList.Add("--obsidian-links");

		var result = await cli.RunAsync(start);
		await result.AssertSuccessAsync();
		await Assert.That(result.StdOut).Contains("Imported 3 files");
		await Assert.That(cli.Files(destination)).IsEquivalentTo(["index.md", "Docs/Guide.md", "img/photo.png"]);
		await Assert.That(cli.ReadText($"{destination}/index.md")).IsEqualTo(expectedLink);
		await Assert.That(cli.ReadText($"{destination}/Docs/Guide.md")).IsEqualTo("# Intro\n![Image](../img/photo.png)");
		await Assert.That(File.ReadAllBytes(cli.PathTo($"{destination}/img/photo.png")).SequenceEqual(image)).IsTrue();

		async Task GitAsync(params string[] args)
		{
			ProcessStartInfo git = new("git") { WorkingDirectory = wiki.FullName };
			foreach (string arg in args) git.ArgumentList.Add(arg);
			ConfigureOfflineGit(cli, git);
			var setup = await cli.RunAsync(git);
			await setup.AssertSuccessAsync();
		}
	}

	/// <summary>Parsing errors must precede any creation of the target directory.</summary>
	[Test]
	[Property("Description", "An invalid wiki URL, unknown option or extra argument produces a diagnostic and leaves the destination absent.")]
	[Arguments("https://example.com/owner/project", "", "Expected a GitHub URL")]
	[Arguments(Wiki, "--obsidian-link", "Unexpected arguments")]
	[Arguments(Wiki, "extra", "Could not match")]
	public async Task Import_InvalidArgumentsLeaveDestinationAbsent(string link, string extra, string error)
	{
		await using var cli = new CliWorkspace();
		ProcessStartInfo start = Import(cli, link, "vault");
		if (extra.Length > 0) start.ArgumentList.Add(extra);

		var result = await cli.RunAsync(start);
		await result.AssertFailureAsync(error);
		await Assert.That(Directory.Exists(cli.PathTo("vault"))).IsFalse();
	}

	/// <summary>Even an otherwise ignored empty directory prevents an import.</summary>
	[Test]
	[Property("Description", "A destination containing only an empty .git directory is rejected as occupied and remains intact.")]
	public async Task Import_ProtectsIgnoredDirectories()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.git");

		var result = await cli.RunAsync(Import(cli, Wiki, "vault"));
		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.StdErr).Contains("must be empty");
		await Assert.That(Directory.Exists(cli.PathTo("vault/.git"))).IsTrue();
		await Assert.That(cli.Files("vault")).IsEmpty();
	}

	/// <summary>Existing notes must not be overwritten when importing into a populated directory.</summary>
	[Test]
	[Property("Description", "A wiki import into a populated vault exits with an error and leaves the original index.md as the only file.")]
	public async Task Import_PreservesExistingNotes()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("vault/index.md", "Keep this note");

		var result = await cli.RunAsync(Import(cli, Wiki, "vault"));
		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.StdErr).Contains("must be empty");
		await Assert.That(cli.ReadText("vault/index.md")).IsEqualTo("Keep this note");
		await Assert.That(cli.Files("vault")).IsEquivalentTo(["index.md"]);
	}

	/// <summary>Failed clones report the repository on stderr without writing partial notes.</summary>
	[Test]
	[Property("Description", "When Git cannot clone the wiki, the command exits with code 1, identifies the clone URL on stderr and leaves the vault empty.")]
	public async Task Import_ReportsCloneFailure()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault");

		var result = await cli.RunAsync(Import(cli, Wiki, "vault"));
		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.StdErr).Contains("GitHub wiki import failed. Could not clone https://github.com/owner/project.wiki.git");
		await Assert.That(cli.Files("vault")).IsEmpty();
	}

	private static ProcessStartInfo Import(CliWorkspace cli, params string[] arguments)
	{
		ProcessStartInfo start = cli.Tool(["import", "ghwiki", .. arguments]);
		ConfigureOfflineGit(cli, start);
		return start;
	}

	private static void ConfigureOfflineGit(CliWorkspace cli, ProcessStartInfo start)
	{
		// Isolate repository state (including an inherited index) and never permit network transports.
		var env = start.Environment;
		foreach (string key in env.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
			env.Remove(key);
		env["GIT_ALLOW_PROTOCOL"] = "file";
		env["GIT_CONFIG_NOSYSTEM"] = "1";
		env["GIT_CONFIG_GLOBAL"] = cli.PathTo("empty.gitconfig");
		env["GIT_CONFIG_COUNT"] = "1";
		env["GIT_CONFIG_KEY_0"] = $"url.{new Uri(cli.Root.FullName).AbsoluteUri}/.insteadOf";
		env["GIT_CONFIG_VALUE_0"] = "https://github.com/owner/";
	}
}
