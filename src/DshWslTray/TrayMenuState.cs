namespace DshWslTray;

internal enum TrayMenuAction
{
    Open,
    RestartService,
    StopService,
    CheckForUpdates,
    ToggleAutoUpdate,
    ToggleStartup,
    OpenTrayLog,
    OpenServerLog,
    OpenDataDirectory,
    OpenSettingsFile,
    RecreateShortcut,
    Exit,
}

internal enum TrayMenuTarget
{
    Open,
    RestartService,
    StopService,
    CheckForUpdates,
    ToggleAutoUpdate,
    ToggleStartup,
    ToolsToggle,
    OpenTrayLog,
    OpenServerLog,
    OpenDataDirectory,
    OpenSettingsFile,
    RecreateShortcut,
    Exit,
}

internal sealed record TrayMenuSnapshot
{
    public ServiceState State { get; init; } = ServiceState.Stopped;
    public string StatusLabel { get; init; } = "已停止";
    public string Subtitle { get; init; } = "";
    public bool IsBusy { get; init; }
    public bool IsExiting { get; init; }
    public bool AutoUpdateEnabled { get; init; }
    public bool StartupEnabled { get; init; }

    public bool CanOpen => !IsExiting;
    public bool CanRestart => !IsBusy && !IsExiting && State is ServiceState.Running or ServiceState.Error;
    public bool CanStop => !IsBusy && !IsExiting && State == ServiceState.Running;
    public bool CanCheckForUpdates => !IsBusy && !IsExiting;
    public bool CanChangePreferences => !IsBusy && !IsExiting;
    public bool CanRecreateShortcut => !IsBusy && !IsExiting;
    public bool CanExit => !IsExiting;
}
