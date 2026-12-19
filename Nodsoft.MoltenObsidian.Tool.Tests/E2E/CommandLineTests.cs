using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nodsoft.MoltenObsidian.Tool.Commands.Manifest;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercises the public command tree, version and diagnostics through the real entry point.</summary>
public sealed class CommandLineTests
{
	private const string Remote = "http://127.0.0.1:1/moltenobsidian.manifest.json";

	// Spectre underlines command names on GitHub Actions even with NO_COLOR set.
	private static string PlainHelp(string output) => Regex.Replace(output, @"\x1B\[[0-9;]*m", "");

	/// <summary>The default invocation and both help aliases list every branch.</summary>
	[Test]
	[Property("Description", "Running moltenobsidian with no arguments, -h or --help lists export, import, manifest and ssg alongside the help and version options.")]
	[Arguments(null)]
	[Arguments("-h")]
	[Arguments("--help")]
	public async Task RootHelp_ListsAllCommands(string? option)
	{
		await using var cli = new CliWorkspace();
		var result = await cli.RunAsync(option is null ? [] : [option]);
		await result.AssertSuccessAsync();

		string help = PlainHelp(result.StdOut);
		await Assert.That(help).Contains("moltenobsidian");
		await Assert.That(help).Contains("--help");
		await Assert.That(help).Contains("--version");
		var commands = help.Split('\n').Select(line => line.TrimStart().Split(' ')[0]).ToArray();
		foreach (string name in new[] { "export", "import", "manifest", "ssg" })
			await Assert.That(commands).Contains(name);
	}

	/// <summary>Command help must be available without any inputs and omit the hidden debug switch.</summary>
	[Test]
	[Property("Description", "Each command lists its public arguments and options with --help, hides --debug and creates no files.")]
	[Arguments("export", "archive", new[] { "--from-folder", "--from-url", "--output", "--format", "tar.zst", "--zstd-level", "--exclude-obsidian", "--force" })]
	[Arguments("import", "ghwiki", new[] { "<LINK>", "[LOCATION]", "--obsidian-links" })]
	[Arguments("manifest", "generate", new[] { "<VAULT_PATH>", "--output", "--force", "--ignore-folder", "--ignore-file", "--include-page-trees", "--watch" })]
	[Arguments("ssg", "generate", new[] { "--from-folder", "--from-url", "--output-path", "--ignored-files", "--ignored-folders", "--generate-manifest", "--include-page-trees", "--watch" })]
	public async Task Help_DescribesPublicArgumentsAndOptions(string branch, string command, string[] options)
	{
		await using var cli = new CliWorkspace();
		var result = await cli.RunAsync(branch, command, "--help");
		await result.AssertSuccessAsync();

		string help = PlainHelp(result.StdOut);
		await Assert.That(help).Matches($@"(?m)^USAGE:\s+moltenobsidian {branch} {command}(?=\s|$)");
		foreach (string option in options)
			await Assert.That(help).Contains(option);
		await Assert.That(help).DoesNotContain("--debug");
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>Report the tool's build version, including any prerelease or commit suffix.</summary>
	[Test]
	[Property("Description", "Both -v and --version print the exact informational version embedded in the tool assembly.")]
	[Arguments("-v")]
	[Arguments("--version")]
	public async Task Version_ReportsTheToolBuild(string option)
	{
		await using var cli = new CliWorkspace();
		var result = await cli.RunAsync(option);
		await result.AssertSuccessAsync();

		string version = typeof(GenerateManifestCommand).Assembly
			.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
		await Assert.That(result.StdOut.Trim()).IsEqualTo(version);
	}

	/// <summary>Debug diagnostics describe the configured exclusions and the resulting JSON is indented.</summary>
	[Test]
	[Property("Description", "With --debug, both generators report the ignored file and omit it from the indented JSON manifest.")]
	[Arguments("manifest", new[] { "vault", "--ignore-file", "Draft.md" })]
	[Arguments("ssg", new[] { "--from-folder", "vault", "--ignored-files", "Draft.md", "--generate-manifest" })]
	public async Task Debug_PrintsFiltersAndFormatsManifest(string command, string[] options)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.obsidian");
		cli.CreateDirectory("site");
		cli.WriteText("vault/Draft.md", "# Draft");

		var result = await cli.RunAsync([command, "generate", .. options, "-o", "site", "--debug"]);
		await result.AssertSuccessAsync();

		await Assert.That(result.StdOut).Contains("Ignoring files: Draft.md");
		string json = cli.ReadText("site/moltenobsidian.manifest.json");
		await Assert.That(json).Contains("\n  \"files\"");
		await Assert.That(JsonElement.Parse(json).GetProperty("files").GetArrayLength()).IsEqualTo(0);
	}

	/// <summary>Reject syntax and validation errors without altering source notes or producing output.</summary>
	[Test]
	[Property("Description", "Invalid commands, paths and option combinations return a nonzero exit code and a relevant diagnostic without changing the vault or creating output.")]
	[Arguments(new[] { "unknown" }, "Unknown command 'unknown'")]
	[Arguments(new[] { "manifest", "unknown" }, "Unknown command 'unknown'")]
	[Arguments(new[] { "import", "ghwiki" }, "missing required argument 'LINK'")]
	[Arguments(new[] { "manifest", "generate" }, "missing required argument 'VAULT_PATH'")]
	[Arguments(new[] { "manifest", "generate", "vault", "--output" }, "no value has been provided")]
	[Arguments(new[] { "manifest", "generate", "missing", "--force" }, "vault path 'missing' does not exist")]
	[Arguments(new[] { "manifest", "generate", "vault" }, "does not appear to be a valid Obsidian vault")]
	[Arguments(new[] { "manifest", "generate", "vault", "-f", "-o", "missing" }, "output path 'missing' does not exist")]
	[Arguments(new[] { "ssg", "generate" }, "Failed to create vault")]
	[Arguments(new[] { "ssg", "generate", "--from-folder" }, "no value has been provided")]
	[Arguments(new[] { "ssg", "generate", "--from-folder", "missing" }, "vault path missing does not exist")]
	[Arguments(new[] { "ssg", "generate", "--from-folder", "vault", "-o", "missing" }, "output path 'missing' does not exist")]
	[Arguments(new[] { "ssg", "generate", "--from-folder", "vault", "--from-url", Remote }, "cannot be used together")]
	[Arguments(new[] { "ssg", "generate", "--from-folder", "vault", "--include-page-trees" }, "--include-page-trees requires --generate-manifest")]
	[Arguments(new[] { "ssg", "generate", "--from-url", Remote, "--watch" }, "only use --watch with local vaults")]
	[Arguments(new[] { "ssg", "generate", "--from-url", Remote, "--generate-manifest" }, "Cannot generate a manifest for a remote vault")]
	[Arguments(new[] { "ssg", "generate", "--from-url", "relative/path" }, "not valid or is not an absolute path")]
	[Arguments(new[] { "ssg", "generate", "--from-url", "file:///vault" }, "url protocol")]
	public async Task InvalidInvocation_ExplainsFailureWithoutWriting(string[] arguments, string diagnostic)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("vault/Note.md", "# Original");

		var result = await cli.RunAsync(arguments);
		await result.AssertFailureAsync(diagnostic);

		await Assert.That(cli.Files()).IsEquivalentTo(["vault/Note.md"]);
		await Assert.That(cli.ReadText("vault/Note.md")).IsEqualTo("# Original");
		await Assert.That(Directory.Exists(cli.PathTo("missing"))).IsFalse();
	}
}
