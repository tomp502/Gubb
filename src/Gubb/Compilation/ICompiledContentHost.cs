using Gubb.Ui;

namespace Gubb.Compilation;

/// <summary>Provides the stable destination for caller-authored children of a compiled component.</summary>
/// <remarks>
/// When a component placement has caller-authored nodes, the loader reads <see cref="Content"/> once. The returned element must be
/// live, empty, and part of the component's private subtree without crossing a nested <see cref="UiInstance"/>. The loader does not
/// read this property when the placement has no caller-authored nodes.
/// </remarks>
public interface ICompiledContentHost
{
    /// <summary>Gets the empty element that receives caller-authored children.</summary>
    UiElement Content { get; }
}
