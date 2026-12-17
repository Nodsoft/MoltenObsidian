using System.Text;
using System.Text.Json;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercises filesystem notifications from a separate process with output outside the vault.</summary>
public sealed class WatchTests
{
	/// <summary>Watch mode must replace a stale manifest and refresh outlines and site content on edit.</summary>
	[Test]
	[Property("Description", "Both watch commands replace stale output, refresh the page tree after a heading edit and keep running. Site generation also refreshes the HTML.")]
	[Arguments("manifest")]
	[Arguments("ssg")]
	public async Task Watch_RebuildsAfterANoteChanges(string command)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.obsidian");
		cli.WriteText("vault/Guide.md", "# Before");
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
			await WaitForMessageAsync("Watching vault for changes");
			await AssertExportAsync("Before");
			cli.WriteText("vault/Guide.md", "# After");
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
			// The manifest command logs completion just before disposing its output stream.
			string json;
			while (true)
			{
				try
				{
					json = cli.ReadText(manifest);
					break;
				}
				catch (IOException) when (!timeout.IsCancellationRequested)
				{
					await Task.Delay(20, timeout.Token);
				}
			}
			var tree = JsonElement.Parse(json).GetProperty("pageTrees").GetProperty("Guide.md");
			await Assert.That(tree.GetProperty("roots")[0].GetProperty("title").GetString()).IsEqualTo(heading);
			if (command == "ssg")
				await Assert.That(cli.ReadText("site/Guide.html")).Contains($">{heading}</h1>");
		}
	}
}
