using System.Text.Json.Serialization;

namespace Nodsoft.MoltenObsidian;

/// <summary>
/// A heading in a <see cref="PageTree"/>.
/// </summary>
[PublicAPI]
public sealed class PageHeading
{
	private List<PageHeading>? _children;

	[JsonConstructor]
	internal PageHeading(int level, string title, string displayTitle, string? id = null, IReadOnlyList<PageHeading>? children = null)
	{
		Level = level;
		Title = title;
		DisplayTitle = displayTitle;
		Id = id;
		if (children is { Count: > 0 })
		{
			_children = [.. children];
			Children = _children.AsReadOnly();
		}
	}

	/// <summary>
	/// The original Markdown heading level, starting at 1, even when levels are skipped.
	/// </summary>
	public int Level { get; }

	/// <summary>
	/// The heading's plain text, without Markdown formatting.
	/// </summary>
	public string Title { get; }

	/// <summary>
	/// The heading's inline Markdown, excluding heading markers and block attributes.
	/// </summary>
	public string DisplayTitle { get; }

	/// <summary>
	/// The HTML element ID without a leading <c>#</c>, or <see langword="null"/> if the pipeline assigned none.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Id { get; }

	/// <summary>
	/// The direct subheadings, in document order.
	/// </summary>
	public IReadOnlyList<PageHeading> Children { get; private set; } = [];

	internal void AddChild(PageHeading child)
	{
		if (_children is null)
		{
			_children = [];
			Children = _children.AsReadOnly();
		}

		_children.Add(child);
	}
}
