using Nodsoft.MoltenObsidian.Blazor.Services;

namespace Nodsoft.MoltenObsidian.Blazor.Tests;

/// <summary>
/// Provides tests for the <see cref="ObsidianDependencyInjectionExtensions"/> class.
/// </summary>
/// <seealso cref="ObsidianDependencyInjectionExtensions"/>
public sealed class ObsidianDependencyInjectionExtensionsTests
{
	/// <summary>
	/// Tests that <see cref="ObsidianDependencyInjectionExtensions.AddMoltenObsidianBlazorIntegration"/>
	/// registers <see cref="VaultRouterFactory"/> as a singleton service.
	/// </summary>
	[Test]
	public async Task AddMoltenObsidianBlazorIntegration_RegistersVaultRouterFactory()
	{
		// Arrange
		ServiceCollection services = new();

		// Act
		services.AddMoltenObsidianBlazorIntegration();
		ServiceProvider provider = services.BuildServiceProvider();

		// Assert
		VaultRouterFactory? factory = provider.GetService<VaultRouterFactory>();
		await Assert.That(factory).IsNotNull();
	}

	/// <summary>
	/// Tests that <see cref="VaultRouterFactory"/> is registered as a singleton
	/// (the same instance is returned on successive resolutions).
	/// </summary>
	[Test]
	public async Task AddMoltenObsidianBlazorIntegration_VaultRouterFactory_IsSingleton()
	{
		// Arrange
		ServiceCollection services = new();
		services.AddMoltenObsidianBlazorIntegration();
		ServiceProvider provider = services.BuildServiceProvider();

		// Act
		VaultRouterFactory first = provider.GetRequiredService<VaultRouterFactory>();
		VaultRouterFactory second = provider.GetRequiredService<VaultRouterFactory>();

		// Assert – singleton: same instance every time
		await Assert.That(second).IsSameReferenceAs(first);
	}

	/// <summary>
	/// Tests that <see cref="ObsidianDependencyInjectionExtensions.AddMoltenObsidianBlazorIntegration"/>
	/// returns the same <see cref="IServiceCollection"/> instance to allow call chaining.
	/// </summary>
	[Test]
	public async Task AddMoltenObsidianBlazorIntegration_ReturnsServiceCollection()
	{
		// Arrange
		ServiceCollection services = new();

		// Act
		IServiceCollection result = services.AddMoltenObsidianBlazorIntegration();

		// Assert
		await Assert.That(result).IsSameReferenceAs(services);
	}
}
