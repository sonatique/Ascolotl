using CommunityToolkit.Mvvm.ComponentModel;

namespace Ascolotl.Core.Models;

/// <summary>One entry in the project file tree — a folder or a document.</summary>
public sealed partial class ProjectNode : ObservableObject
{
    public required string Name { get; init; }

    /// <summary>Absolute path of the file or folder.</summary>
    public required string FullPath { get; init; }

    public bool IsDirectory { get; init; }

    public List<ProjectNode> Children { get; } = [];

    /// <summary>The folder's contents show in the tree; folders keep this across runs.</summary>
    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>False while the Files filter hides this node, or everything under it.</summary>
    [ObservableProperty]
    private bool _isVisible = true;
}
