using System;
using System.Drawing;

namespace CodexToolsHost.UI
{
    internal static class HostApplicationIcon
    {
        // The window and the notification icon borrow this process-wide icon.
        private static readonly Lazy<Icon> IconResource = new Lazy<Icon>(() =>
            Icon.ExtractAssociatedIcon(typeof(HostApplicationIcon).Assembly.Location) ?? SystemIcons.Application);

        internal static Icon Shared { get { return IconResource.Value; } }
    }
}
