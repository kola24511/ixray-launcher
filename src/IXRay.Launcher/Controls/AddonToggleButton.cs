using System;
using Avalonia.Controls.Primitives;

namespace IXRay.Launcher.Controls;

public sealed class AddonToggleButton : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(ToggleButton);

    // The command commits the new state on disk before the binding updates the switch.
    protected override void Toggle() { }
}
