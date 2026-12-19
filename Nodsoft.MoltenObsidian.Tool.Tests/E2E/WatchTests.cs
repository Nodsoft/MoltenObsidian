using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercises filesystem notifications from a separate process with output outside the vault.</summary>
public sealed class WatchTests
{
	/// <summary>Exercise the CLI in a child process because exceptions on a watcher thread terminate the process.</summary>
	[Test]
	[Property("Description", "Creating a Git lock file during local export leaves a complete archive without Git metadata or temporary siblings.")]
	public async Task Export_IgnoresConcurrentGitChanges()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.git");
		// Keep the writer busy while the parent process creates the lock.
		byte[] attachment = new byte[8 * 1024 * 1024];
		new Random(42).NextBytes(attachment);
		cli.WriteBytes("vault/attachment.bin", attachment);

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current!.Execution.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		using var process = CliWorkspace.Start(cli.Tool("export", "archive", "--from-folder", "vault", "-o", "backup.zip"));
		var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
		try
		{
			while (await process.StandardOutput.ReadLineAsync().WaitAsync(timeout.Token) is { } line)
			{
				if (!line.StartsWith("Archiving ", StringComparison.Ordinal)) continue;
				cli.WriteText("vault/.git/index.lock", "updating");
				break;
			}
			await process.WaitForExitAsync(timeout.Token);
			await Assert.That(process.ExitCode).IsEqualTo(0).Because(await error);
			// A background exception can race with a successful exit.
			await Assert.That(await error).DoesNotContain("Unhandled exception");
			await Assert.That(cli.Files()).IsEquivalentTo(["vault/attachment.bin", "vault/.git/index.lock", "backup.zip"]);
			using var archive = ZipFile.OpenRead(cli.PathTo("backup.zip"));
			var entry = archive.Entries.Single();
			await Assert.That(entry.FullName).IsEqualTo("attachment.bin");
			await Assert.That(entry.Length).IsEqualTo(attachment.LongLength);
		}
		finally
		{
			await CliWorkspace.StopAsync(process);
		}
	}

	/// <summary>Watch mode must replace a stale manifest and refresh outlines and site content on edit.</summary>
	[Test]
	[Property("Description", "Both watch commands refresh page trees after an edit, even when a Windows writer temporarily locks a file. Site generation also refreshes the HTML.")]
	[Arguments("manifest")]
	[Arguments("ssg")]
	public async Task Watch_RebuildsAfterANoteChanges(string command)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.obsidian");
		cli.WriteText("vault/Guide.md", "# Start");
		cli.WriteText("vault/asset.txt", "Attachment");
		const string manifest = "site/moltenobsidian.manifest.json";
		cli.WriteText(manifest, "Old manifest");
		string[] source = command == "ssg" ? ["--from-folder", "vault", "--generate-manifest"] : ["vault"];

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current!.Execution.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		using var process = CliWorkspace.Start(cli.Tool([command, "generate", .. source, "-o", "site", "--include-page-trees", "--watch"]));
		var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
		var output = new StringBuilder();
		try
		{
			await WaitForMessageAsync("Vault watcher ready.");
			await AssertExportAsync("Start");

			// Lock a different input so the notification can arrive even on systems that wait for writer close.
			using (var locked = OperatingSystem.IsWindows() ? File.Open(cli.PathTo("vault/asset.txt"), FileMode.Open, FileAccess.Read, FileShare.None) : null)
			{
				// Replace the heading in one write without a separate truncation event.
				using (var note = File.Open(cli.PathTo("vault/Guide.md"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
					note.Write("# After"u8);
				if (locked is not null) await WaitForMessageAsync("File in use. Retrying generation");
			}

			await WaitForMessageAsync(command == "ssg" ? "Wrote static files" : "Wrote manifest");
			await AssertExportAsync("After");
			await Assert.That(process.HasExited).IsFalse();
		}
		finally
		{
			await CliWorkspace.StopAsync(process);
			await error;
		}

		async Task WaitForMessageAsync(string message)
		{
			// Polling the files during a rebuild can deny the CLI exclusive write access on Windows.
			try
			{
				// WaitAsync also bounds reads on platforms where an outstanding pipe read can't be cancelled.
				while (await process.StandardOutput.ReadLineAsync().WaitAsync(timeout.Token) is { } line)
				{
					output.AppendLine(line);
					if (line.Contains(message)) return;
				}
			}
			catch (OperationCanceledException) when (!TestContext.Current!.Execution.CancellationToken.IsCancellationRequested)
			{
				throw new TimeoutException($"Waiting for '{message}'.\n{output}");
			}
			throw new InvalidOperationException($"CLI stopped before '{message}'.\n{output}\n{await error}");
		}

		async Task AssertExportAsync(string heading)
		{
			var tree = JsonElement.Parse(cli.ReadText(manifest)).GetProperty("pageTrees").GetProperty("Guide.md");
			await Assert.That(tree.GetProperty("roots")[0].GetProperty("title").GetString()).IsEqualTo(heading);
			if (command == "ssg")
				await Assert.That(cli.ReadText("site/Guide.html")).Contains($">{heading}</h1>");
		}
	}
}
