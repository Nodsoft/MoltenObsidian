using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Nodsoft.MoltenObsidian.Tool.Commands.Manifest;

namespace Nodsoft.MoltenObsidian.Tool.Tests;

/// <summary>One working directory per test, including all input vaults and generated assets.</summary>
internal sealed class CliWorkspace : IAsyncDisposable
{
	public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("MoltenCli-");

	public string PathTo(string relativePath) => Path.Combine(Root.FullName, relativePath);
	public DirectoryInfo CreateDirectory(string relativePath) => Root.CreateSubdirectory(relativePath);
	public string ReadText(string relativePath) => File.ReadAllText(PathTo(relativePath));

	public void WriteText(string relativePath, string content) => WriteBytes(relativePath, Encoding.UTF8.GetBytes(content));

	public void WriteBytes(string relativePath, byte[] content)
	{
		string path = PathTo(relativePath);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllBytes(path, content);
	}

	public string[] Files(string relativeDirectory = ".")
	{
		string directory = PathTo(relativeDirectory);
		return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
			.Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/')).ToArray();
	}

	public ProcessStartInfo Tool(params string[] args)
	{
		// Run the executable copied by the project reference, using the test's target framework.
		ProcessStartInfo start = new("dotnet")
		{
			WorkingDirectory = Root.FullName,
			ArgumentList = { typeof(GenerateManifestCommand).Assembly.Location },
			Environment =
			{
				["NO_COLOR"] = "1",
				["NO_PROXY"] = "127.0.0.1",
				["no_proxy"] = "127.0.0.1",
				["GIT_ALLOW_PROTOCOL"] = "file"
			}
		};
		foreach (string arg in args) start.ArgumentList.Add(arg);
		return start;
	}

	public Task<CliResult> RunAsync(params string[] args) => RunAsync(Tool(args));

	public async Task<CliResult> RunAsync(ProcessStartInfo start)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current!.Execution.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		using Process process = Start(start);
		Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
		Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
		try
		{
			await process.WaitForExitAsync(timeout.Token);
		}
		catch (OperationCanceledException)
		{
			await StopAsync(process);
			TestContext.Current!.Execution.CancellationToken.ThrowIfCancellationRequested();
			throw new TimeoutException($"{start.FileName} {string.Join(' ', start.ArgumentList)} timed out.\n{await output}\n{await error}");
		}
		return new(process.ExitCode, await output, await error);
	}

	public static Process Start(ProcessStartInfo start)
	{
		start.UseShellExecute = false;
		start.CreateNoWindow = true;
		start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
		var process = Process.Start(start)!;
		process.StandardInput.Close();
		return process;
	}

	public static async Task StopAsync(Process process)
	{
		if (!process.HasExited) process.Kill(entireProcessTree: true);
		await process.WaitForExitAsync(CancellationToken.None);
	}

	public async ValueTask DisposeAsync()
	{
		// Git's read-only objects would otherwise prevent recursive deletion on Windows.
		if (OperatingSystem.IsWindows())
		{
			foreach (var file in Root.EnumerateFiles("*", SearchOption.AllDirectories))
				if (file.IsReadOnly) file.IsReadOnly = false;
		}

		// Windows can briefly retain the working directory handle after a watched process exits.
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				Root.Delete(recursive: true);
				return;
			}
			catch (IOException) when (OperatingSystem.IsWindows() && attempt < 5)
			{
				await Task.Delay(50, CancellationToken.None);
			}
		}
	}
}

internal sealed record CliResult(int ExitCode, string StdOut, string StdErr)
{
	public async Task AssertSuccessAsync()
	{
		await Assert.That(ExitCode).IsEqualTo(0).Because($"stdout: {StdOut}\nstderr: {StdErr}");
	}

	public async Task AssertFailureAsync(string message)
	{
		await Assert.That(ExitCode).IsNotEqualTo(0).Because($"stdout: {StdOut}\nstderr: {StdErr}");
		// Spectre wraps diagnostics at the current console width.
		await Assert.That(Regex.Replace($"{StdOut}\n{StdErr}", @"\s+", " ")).Contains(message);
	}
}
