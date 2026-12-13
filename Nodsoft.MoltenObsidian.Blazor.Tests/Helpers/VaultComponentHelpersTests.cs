using Microsoft.AspNetCore.Components;
using Nodsoft.MoltenObsidian.Blazor.Helpers;

namespace Nodsoft.MoltenObsidian.Blazor.Tests.Helpers;

/// <summary>
/// Provides tests for the <see cref="VaultComponentHelpers"/> class.
/// </summary>
/// <seealso cref="VaultComponentHelpers"/>
// The component path cache is shared and does not support concurrent writes.
[NotInParallel]
public sealed class VaultComponentHelpersTests
{
	/// <summary>
	/// A fake component with a route that has a catch-all slug segment.
	/// </summary>
	[Route("/vault/{*slug}")]
	private sealed class ComponentWithSlugRoute : IComponent
	{
		public void Attach(RenderHandle renderHandle) { }
		public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
	}

	/// <summary>
	/// A fake component with a simple route that has no trailing slug.
	/// </summary>
	[Route("/docs")]
	private sealed class ComponentWithSimpleRoute : IComponent
	{
		public void Attach(RenderHandle renderHandle) { }
		public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
	}

	/// <summary>
	/// A fake component with a nested route that has a catch-all slug segment.
	/// </summary>
	[Route("/content/section/{*slug}")]
	private sealed class ComponentWithNestedSlugRoute : IComponent
	{
		public void Attach(RenderHandle renderHandle) { }
		public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
	}

	/// <summary>
	/// A fake component with no <see cref="RouteAttribute"/>.
	/// </summary>
	private sealed class ComponentWithoutRouteAttribute : IComponent
	{
		public void Attach(RenderHandle renderHandle) { }
		public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
	}

	/// <summary>
	/// Tests that a component with a slug segment at the end has the slug stripped,
	/// returning just the base path with a trailing slash.
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_ComponentWithSlugRoute_ReturnsBasePath()
	{
		// Act
		string basePath = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithSlugRoute>();

		// Assert
		await Assert.That(basePath).IsEqualTo("/vault/");
	}

	/// <summary>
	/// Tests that a component with a simple route (no slug) returns the route with a trailing slash appended.
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_ComponentWithSimpleRoute_ReturnsRouteWithTrailingSlash()
	{
		// Act
		string basePath = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithSimpleRoute>();

		// Assert
		await Assert.That(basePath).IsEqualTo("/docs/");
	}

	/// <summary>
	/// Tests that a component with a nested slug route returns the correct base path.
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_ComponentWithNestedSlugRoute_ReturnsNestedBasePath()
	{
		// Act
		string basePath = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithNestedSlugRoute>();

		// Assert
		await Assert.That(basePath).IsEqualTo("/content/section/");
	}

	/// <summary>
	/// Tests that calling the method twice for the same component type returns the same value (caching).
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_SameComponentType_ReturnsCachedResult()
	{
		// Act
		string first = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithSlugRoute>();
		string second = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithSlugRoute>();

		// Assert
		await Assert.That(second).IsEqualTo(first);
	}

	/// <summary>
	/// Tests that a component without a <see cref="RouteAttribute"/> throws <see cref="ArgumentException"/>.
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_ComponentWithoutRouteAttribute_ThrowsArgumentException()
	{
		// Act & Assert
		await Assert.That(() => VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithoutRouteAttribute>()).ThrowsExactly<ArgumentException>();
	}

	/// <summary>
	/// Tests that the base path always ends with a trailing slash.
	/// </summary>
	[Test]
	public async Task GetCallingBaseVaultPath_ResultAlwaysHasTrailingSlash()
	{
		// Act
		string basePath = VaultComponentHelpers.GetCallingBaseVaultPath<ComponentWithSimpleRoute>();

		// Assert
		await Assert.That(basePath).EndsWith("/");
	}
}
