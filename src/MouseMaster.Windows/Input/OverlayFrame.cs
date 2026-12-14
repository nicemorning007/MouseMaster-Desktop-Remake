using System.Drawing;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Hints;

namespace MouseMaster.Windows.Input;

internal enum Mode { Idle, Mouse, Grid, Recursive, Hints, Controls }

internal sealed record OverlayFrame(Mode Mode, Preferences Settings, Rectangle Screen, Rectangle Area,
    string Status, Target[] Targets, string Prefix);
