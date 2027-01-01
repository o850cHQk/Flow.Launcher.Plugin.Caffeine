using System;

namespace Flow.Launcher.Plugin.Caffeine.Settings;

/// <summary>
/// Plugin settings configuration
/// </summary>
public class Settings
{
    /// <summary>
    /// Whether to start caffeine service automatically when Flow Launcher starts
    /// </summary>
    public bool StartWithFlowLauncher { get; set; } = false;

    /// <summary>
    /// Whether to send notifications when caffeine starts/stops
    /// </summary>
    public bool SendNotifications { get; set; } = true;

    /// <summary>
    /// Whether to show tray icon when caffeine is active
    /// </summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>
    /// Whether to keep the display turned on when caffeine is active
    /// </summary>
    public bool KeepDisplayOn { get; set; } = true;

    /// <summary>
    /// Whether to keep the computer awake when the lid is closed while caffeine is active.
    /// Temporarily sets the Windows lid-close action to "Do nothing" for AC and battery.
    /// </summary>
    public bool KeepAwakeOnLidClose { get; set; } = false;
}
