using Microsoft.AspNetCore.Components.Web;

namespace UIBlazor.Components;

/// <summary>
/// Keyboard event handed to <see cref="AutoGrowTextArea.OnKeyDown"/>.
/// <para>
/// The callback runs BEFORE the component's own Enter handling, so a consumer that owns the key
/// (autocomplete navigation, Escape to close a menu) sets <see cref="Handled"/> and the component
/// neither suppresses the browser default nor submits.
/// </para>
/// </summary>
public sealed class KeyDownContext
{
    public KeyDownContext(KeyboardEventArgs args)
    {
        Args = args;
    }

    public KeyboardEventArgs Args { get; }

    /// <summary>
    /// Set to <c>true</c> to consume the key: the browser default is suppressed and
    /// <see cref="AutoGrowTextArea.OnSubmit"/> is not invoked.
    /// </summary>
    public bool Handled { get; set; }
}
