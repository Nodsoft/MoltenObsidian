using System.Diagnostics;
using Nodsoft.MoltenObsidian.Tool.Commands.Import;

namespace Nodsoft.MoltenObsidian.Tests.Import;

/// <summary>Verifies CLI link handling and imports without contacting GitHub.</summary>
public sealed class ImportGitHubWikiCommandTests
{
	/// <summary>Every supported URL selects the same wiki, including links to a single page.</summary>
	[Test]
	[Arguments("https://github.com/my-org/example_v2.docs")]
	[Arguments("https://github.com/my-org/example_v2.docs.git")]
	[Arguments("https://github.com/my-org/example_v2.docs/wiki/")]
	[Arguments("https://github.com/my-org/example_v2.docs/wiki/Getting-Started?view=1#install")]
	[Arguments("https://github.com/my-org/example_v2.docs.wiki.git")]
	public async Task Validate_ExtractsRepository(string link)
	{
		var settings = new ImportGitHubWikiSettings { Link = link };
		await Assert.That(settings.Validate().Successful).IsTrue();
		await Assert.That(settings.Owner).IsEqualTo("my-org");
		await Assert.That(settings.Repository).IsEqualTo("example_v2.docs");
	}

	/// <summary>Reject invalid inputs before creating the destination or starting Git.</summary>
	[Test]
	[Arguments("project")]
	[Arguments("https://example.com/owner/project/wiki")]
	[Arguments("https://user@github.com/owner/project/wiki")]
	[Arguments("https://github.com/owner")]
	[Arguments("https://github.com/owner/../project/wiki")]
	[Arguments("https://github.com/owner/project/issues")]
	[Arguments("https://github.com/owner/invalid%2Fname/wiki")]
	[Arguments("https://github.com/owner/.wiki.git")]
	public async Task Validate_RejectsInvalidLink(string link)
	{
		var settings = new ImportGitHubWikiSettings { Link = link };
		await Assert.That(settings.Validate().Successful).IsFalse();
	}

	/// <summary>Exercise the actual command, including both positional arguments and link modes.</summary>
	[Test]
	public async Task Import_WritesNewAndDefaultVaultsAndProtectsExistingFiles()
	{
		DirectoryInfo root = Directory.CreateTempSubdirectory("WikiCli-");
		try
		{
			DirectoryInfo wiki = root.CreateSubdirectory("project.wiki.git");
			File.WriteAllText(Path.Join(wiki.FullName, "Home.md"), "[Read](Guide)");
			File.WriteAllText(Path.Join(wiki.FullName, "Guide.md"), "Guide");
			await Run(wiki, "git", ["init", "--quiet"]);
			await Run(wiki, "git", ["add", "."]);
			await Run(wiki, "git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "Wiki"]);

			DirectoryInfo cwd = root.CreateSubdirectory("current");
			string tool = typeof(ImportGitHubWikiCommand).Assembly.Location;
			const string link = "https://github.com/owner/project/wiki";
			await Run(cwd, "dotnet", [tool, "import", "ghwiki", link]);
			await Assert.That(File.ReadAllText(Path.Join(cwd.FullName, "index.md"))).IsEqualTo("[Read](Guide.md)");

			await Run(root, "dotnet", [tool, "import", "ghwiki", link, "./My Vault/", "--obsidian-links"]);
			await Assert.That(File.ReadAllText(Path.Join(root.FullName, "My Vault", "index.md"))).IsEqualTo("[[Guide.md|Read]]");

			DirectoryInfo occupied = root.CreateSubdirectory("occupied");
			occupied.CreateSubdirectory(".git");
			string error = await Run(occupied, "dotnet", [tool, "import", "ghwiki", link], expectedExitCode: 1);
			await Assert.That(error).Contains("must be empty");
			await Assert.That(occupied.GetFiles()).IsEmpty();
		}
		finally
		{
			if (OperatingSystem.IsWindows())
			{
				foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
					file.IsReadOnly = false;
			}
			root.Delete(recursive: true);
		}

		async Task<string> Run(DirectoryInfo directory, string command, string[] args, int expectedExitCode = 0)
		{
			var start = new ProcessStartInfo(command)
			{
				WorkingDirectory = directory.FullName,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				// Rewrite the wiki URL only for child processes and disallow network transports.
				Environment =
				{
					["GIT_ALLOW_PROTOCOL"] = "file",
					["GIT_CONFIG_NOSYSTEM"] = "1",
					["GIT_CONFIG_GLOBAL"] = Path.Join(root.FullName, "empty.gitconfig"),
					["GIT_CONFIG_COUNT"] = "1",
					["GIT_CONFIG_KEY_0"] = $"url.{new Uri(root.FullName).AbsoluteUri}/.insteadOf",
					["GIT_CONFIG_VALUE_0"] = "https://github.com/owner/"
				}
			};
			foreach (string arg in args) start.ArgumentList.Add(arg);
			using var process = Process.Start(start)!;
			Task<string> output = process.StandardOutput.ReadToEndAsync();
			string error = await process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync();
			await Assert.That(process.ExitCode).IsEqualTo(expectedExitCode).Because($"{command} wrote '{await output}{error}'");
			return error;
		}
	}
}
