using System.ComponentModel;
using System.Diagnostics;

namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

internal static class WikiRepository
{
	internal static string GetCloneUrl(string owner, string repository)
	{
		ValidateName(owner, nameof(owner));
		ValidateName(repository, nameof(repository));
		return $"https://github.com/{owner}/{repository}.wiki.git";

		static void ValidateName(string name, string parameter)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(name, parameter);
			if (name is "." or ".." || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
			{
				throw new ArgumentException("Expected a GitHub name without a path or URL.", parameter);
			}
		}
	}

	internal static async Task<T> WithCloneAsync<T>(string owner, string repository, Func<string, Task<T>> import, CancellationToken ct)
	{
		string url = GetCloneUrl(owner, repository);
		ct.ThrowIfCancellationRequested();
		DirectoryInfo directory = Directory.CreateTempSubdirectory("MoltenObsidian-");
		try
		{
			await CloneAsync(url, directory.FullName, ct);
			ct.ThrowIfCancellationRequested();
			return await import(directory.FullName);
		}
		finally
		{
			// Git marks pack files read-only, which prevents recursive deletion on Windows.
			if (OperatingSystem.IsWindows())
			{
				EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
				foreach (FileInfo file in directory.EnumerateFiles("*", options))
				{
					if (file.IsReadOnly)
					{
						file.IsReadOnly = false;
					}
				}
			}

			directory.Delete(recursive: true);
		}
	}

	private static async Task CloneAsync(string url, string destination, CancellationToken ct)
	{
		ProcessStartInfo startInfo = new("git")
		{
			ArgumentList = { "-c", "core.autocrlf=false", "clone", "--quiet", "--depth=1", "--no-tags", "--", url, destination },
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardError = true,
			Environment = { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "Never" }
		};

		using Process git = new() { StartInfo = startInfo };
		try
		{
			git.Start();
		}
		catch (Win32Exception ex)
		{
			throw new InvalidOperationException("Failed to start Git. Ensure git is installed and available on PATH.", ex);
		}

		Task<string> readError = git.StandardError.ReadToEndAsync(CancellationToken.None);
		try
		{
			await git.WaitForExitAsync(ct);
			string error = await readError.WaitAsync(ct);
			if (git.ExitCode != 0)
			{
				throw new IOException($"Could not clone {url} (Git exit code {git.ExitCode}). {error.Trim()}");
			}
		}
		catch (OperationCanceledException)
		{
			if (!git.HasExited)
			{
				git.Kill(entireProcessTree: true);
			}

			await git.WaitForExitAsync(CancellationToken.None);
			throw;
		}
	}
}
