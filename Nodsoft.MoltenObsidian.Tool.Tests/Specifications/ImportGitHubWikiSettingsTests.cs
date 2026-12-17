using Nodsoft.MoltenObsidian.Tool.Commands.Import;

namespace Nodsoft.MoltenObsidian.Tool.Tests.Specifications;

/// <summary>Verifies how the CLI selects a wiki from a GitHub URL.</summary>
public sealed class ImportGitHubWikiSettingsTests
{
	/// <summary>Every supported URL selects the same wiki, including links to a single page.</summary>
	[Test]
	[Property("Description", "Repository, clone, wiki and page URLs resolve to the same GitHub owner and repository name.")]
	[Arguments("https://github.com/my-org/example_v2.docs")]
	[Arguments("https://github.com/my-org/example_v2.docs.git")]
	[Arguments("https://github.com/my-org/example_v2.docs/wiki/")]
	[Arguments("https://github.com/my-org/example_v2.docs/wiki/Getting-Started?view=1#install")]
	[Arguments("https://github.com/my-org/example_v2.docs.wiki.git")]
	[Arguments("https://GITHUB.COM/my-org/example_v2.docs.WIKI.GIT/")]
	public async Task Validate_ExtractsRepository(string link)
	{
		var settings = new ImportGitHubWikiSettings { Link = link };
		await Assert.That(settings.Validate().Successful).IsTrue();
		await Assert.That(settings.Owner).IsEqualTo("my-org");
		await Assert.That(settings.Repository).IsEqualTo("example_v2.docs");
	}

	/// <summary>Reject invalid inputs before creating the destination or starting Git.</summary>
	[Test]
	[Property("Description", "Invalid GitHub hosts, schemes and repository paths fail validation with guidance on the expected URL.")]
	[Arguments("project")]
	[Arguments("http://github.com/owner/project/wiki")]
	[Arguments("https://example.com/owner/project/wiki")]
	[Arguments("https://github.com.example.com/owner/project/wiki")]
	[Arguments("https://user@github.com/owner/project/wiki")]
	[Arguments("https://github.com/owner")]
	[Arguments("https://github.com//project/wiki")]
	[Arguments("https://github.com/owner/../project/wiki")]
	[Arguments("https://github.com/owner/project/wiki/../issues")]
	[Arguments("https://github.com/owner/project/issues")]
	[Arguments("https://github.com/owner/invalid%2Fname/wiki")]
	[Arguments("https://github.com/owner/.wiki.git")]
	public async Task Validate_RejectsInvalidLink(string link)
	{
		var settings = new ImportGitHubWikiSettings { Link = link };
		var validation = settings.Validate();
		await Assert.That(validation.Successful).IsFalse();
		await Assert.That(validation.Message).Contains("Expected a GitHub URL");
	}
}
