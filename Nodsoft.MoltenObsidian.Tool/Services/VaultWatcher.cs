using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Spectre.Console;

namespace Nodsoft.MoltenObsidian.Tool.Services;

internal static class VaultWatcher
{
	public static async Task WatchAsync(IVault vault, string target, Func<Task> regenerate, CancellationToken ct)
	{
		vault.VaultUpdate += OnVaultUpdateAsync;
		try
		{
			await AnsiConsole.Status().StartAsync("Watching vault for changes...", ctx =>
			{
				ctx.Spinner(Spinner.Known.Dots);
				ctx.SpinnerStyle(Style.Parse("purple bold"));
				AnsiConsole.WriteLine("Vault watcher ready.");
				return Task.Delay(Timeout.Infinite, ct);
			});
		}
		finally
		{
			vault.VaultUpdate -= OnVaultUpdateAsync;
		}

		async ValueTask OnVaultUpdateAsync(object sender, VaultUpdateEventArgs args)
		{
			if (args.Entity.Path is RemoteVaultManifest.ManifestFileName)
			{
				AnsiConsole.MarkupLine("[grey]Manifest update detected. Ignoring...[/]");
				return;
			}

			try
			{
				AnsiConsole.MarkupLineInterpolated($"[grey]Vault update detected (Entity name: [/]{args.Entity.Path}[grey], Change type: [/]{args.Type})");
				AnsiConsole.MarkupLineInterpolated($"[blue]Regenerating {target}...[/]");
				await RegenerateAsync(regenerate, ct);
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				// Watch mode is stopping.
			}
			catch (Exception e)
			{
				AnsiConsole.MarkupLineInterpolated($"[red]An error occurred while regenerating the {target}:[/]");
				AnsiConsole.WriteException(e, ExceptionFormats.ShortenEverything);
			}
		}
	}

	private static async Task RegenerateAsync(Func<Task> regenerate, CancellationToken ct)
	{
		// Windows can report a change before the editor closes its write handle.
		const int sharingViolation = unchecked((int)0x80070020);
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				await regenerate();
				return;
			}
			catch (IOException e) when (e.HResult == sharingViolation && attempt < 5)
			{
				if (attempt == 0) AnsiConsole.WriteLine("File in use. Retrying generation...");
				await Task.Delay(50 << attempt, ct);
			}
		}
	}
}
