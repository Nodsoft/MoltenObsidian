using Nodsoft.MoltenObsidian.Import.GitHubWiki;

namespace Nodsoft.MoltenObsidian.Tests.Import;

/// <summary>Verifies GitHub wiki acquisition without network or Git access.</summary>
public sealed class WikiRepositoryTests
{
	/// <summary>The wiki is separate from the source repository.</summary>
	[Test]
	public async Task GetCloneUrl_TargetsWikiRepository()
	{
		await Assert.That(WikiRepository.GetCloneUrl("my-org", "example_v2.docs"))
			.IsEqualTo("https://github.com/my-org/example_v2.docs.wiki.git");
	}

	/// <summary>Both arguments must be single GitHub names.</summary>
	[Test]
	[Arguments("", "repo")]
	[Arguments("owner", "..")]
	[Arguments("owner/repo", "repo")]
	[Arguments("owner", "repo?other")]
	[Arguments("owner", "repo#other")]
	[Arguments("owner", "repo%2Fother")]
	public async Task GetCloneUrl_RejectsInvalidNames(string owner, string repository)
	{
		await Assert.That(() => WikiRepository.GetCloneUrl(owner, repository)).ThrowsExactly<ArgumentException>();
	}

	/// <summary>A cancelled request must never launch Git.</summary>
	[Test]
	public async Task WithCloneAsync_HonoursPreCancellation()
	{
		await Assert.That(async () => await WikiRepository.WithCloneAsync<string>("owner", "repo", Task.FromResult, new CancellationToken(true)))
			.ThrowsExactly<OperationCanceledException>();
	}
}
