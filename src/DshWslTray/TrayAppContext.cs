using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace DshWslTray;

internal sealed class TrayAppContext : ApplicationContext
{
    private readonly Settings _settings;
    private readonly bool _backgroundStart;
    private readonly WslClient _wsl;
    private readonly EdgeApp _edge;
    private readonly Icon _appIcon;
    private readonly NotifyIcon _tray;
    private readonly TrayMenuForm _menu;
    private readonly StartupFeedbackForm _feedback;
    private readonly Control _invoker;
    private readonly System.Windows.Forms.Timer _initTimer;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly SingleInstance _singleInstance;
    private readonly CancellationTokenSource _lifetime = new();

    private ServiceState _state = ServiceState.Stopped;
    private string _statusMessage = "";
    private string _version = "";
    private string _url = "";
    private string _distro = "";
    private string _home = "";
    private string _serverLog = "";
    private string _lastError = "";
    private bool _busy;
    private bool _exiting;
    private bool _pollBusy;
    private bool _openAfterSuccess;
    private bool _openRequestedWhileBusy;
    private bool _lastPrepareUpdated;
    private string _lastPrepareWarning = "";
    private bool _startupEnabled;
    private bool _showingStartupFeedback;
    private bool _verifyingOpenedService;
    private int _autoRecoveryAttempts;

    private const string StartupHeadline = "正在启动 WSL 中的 DSH";
    private const string ReadyDetail = "DSH 已就绪，正在打开窗口…";
    private const int MaxAutoRecoveryAttempts = 2;

    public TrayAppContext(Settings settings, bool backgroundStart)
    {
        _settings = settings;
        _backgroundStart = backgroundStart;
        _wsl = new WslClient(settings.Distro);
        _edge = new EdgeApp();

        _appIcon = LoadAppIcon();
        _feedback = new StartupFeedbackForm(_appIcon);
        _startupEnabled = ReadStartupShortcutState();
        _menu = new TrayMenuForm(_appIcon);
        _menu.ActionInvoked += OnTrayMenuAction;

        _tray = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "DeepSeek Harness (WSL)",
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                _ = OpenRequestedAsync();
            }
            else if (args.Button == MouseButtons.Right)
            {
                ShowTrayMenu();
            }
        };

        _invoker = new Control();
        _ = _invoker.Handle;

        _singleInstance = new SingleInstance(OnSingleInstanceMessage);

        _pollTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        _pollTimer.Tick += PollTimer_Tick;

        _initTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _initTimer.Tick += async (_, _) =>
        {
            _initTimer.Stop();
            _initTimer.Dispose();
            await InitializeSafeAsync();
        };

        UpdateUi();
        if (!_backgroundStart)
        {
            // Acknowledge the desktop-icon click immediately, before WSL is
            // contacted or the (slower) Edge window can exist.
            ShowStartupFeedback();
        }
        _initTimer.Start();
    }

    private static bool ReadStartupShortcutState()
    {
        try
        {
            return ShortcutHelper.StartupShortcutExists;
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to inspect startup shortcut: " + ex.Message);
            return false;
        }
    }

    private void ShowTrayMenu()
    {
        if (_exiting)
        {
            return;
        }
        _startupEnabled = ReadStartupShortcutState();
        UpdateUi();
        _menu.ShowAt(Cursor.Position);
    }

    private void OnTrayMenuAction(TrayMenuAction action)
    {
        switch (action)
        {
            case TrayMenuAction.Open:
                _ = OpenRequestedAsync();
                break;
            case TrayMenuAction.RestartService:
                _ = RestartFromMenuAsync();
                break;
            case TrayMenuAction.StopService:
                _ = StopFromMenuAsync();
                break;
            case TrayMenuAction.CheckForUpdates:
                _ = CheckForUpdatesAsync();
                break;
            case TrayMenuAction.ToggleAutoUpdate:
                ToggleAutoUpdate();
                break;
            case TrayMenuAction.ToggleStartup:
                ToggleStartup();
                break;
            case TrayMenuAction.OpenTrayLog:
                OpenTrayLog();
                break;
            case TrayMenuAction.OpenServerLog:
                _ = OpenServerLogAsync();
                break;
            case TrayMenuAction.OpenDataDirectory:
                OpenDataDirectory();
                break;
            case TrayMenuAction.OpenSettingsFile:
                OpenSettingsFile();
                break;
            case TrayMenuAction.RecreateShortcut:
                RecreateDesktopShortcut();
                break;
            case TrayMenuAction.Exit:
                _ = ExitAsync();
                break;
        }
    }

    private static Stream? _embeddedIconStream;

    private static Icon LoadAppIcon()
    {
        try
        {
            var exe = ShortcutHelper.ExecutablePath;
            if (File.Exists(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null)
                {
                    return extracted;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to extract the application icon: " + ex.Message);
        }
        try
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DshWslTray.dsh.ico");
            if (stream != null)
            {
                // Icon(Stream) keeps using the stream internally; keep it alive
                // for the lifetime of the process.
                _embeddedIconStream = stream;
                return new Icon(stream);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to load embedded icon: " + ex.Message);
        }
        return SystemIcons.Application;
    }

    private void OnSingleInstanceMessage(string message)
    {
        if (_exiting)
        {
            return;
        }
        try
        {
            _invoker.BeginInvoke(new Action(() =>
            {
                if (_exiting)
                {
                    return;
                }
                _menu.Dismiss();
                switch (message)
                {
                    case "show":
                        Log.Info("Control: open DeepSeek Harness");
                        _ = OpenRequestedAsync();
                        break;
                    case "stop":
                        Log.Info("Control: stop DSH");
                        _ = StopFromMenuAsync();
                        break;
                    case "restart":
                        Log.Info("Control: restart DSH");
                        _ = RestartFromMenuAsync();
                        break;
                    case "update":
                        Log.Info("Control: check for DSH updates");
                        _ = CheckForUpdatesAsync();
                        break;
                    case "exit":
                        Log.Info("Control: exit tray");
                        _ = ExitAsync();
                        break;
                }
            }));
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to dispatch single-instance message: " + ex.Message);
        }
    }

    private async Task InitializeSafeAsync()
    {
        try
        {
            Log.Info($"Tray starting (v{Program.Version}); background={_backgroundStart}; WSL={_wsl.Description}; " +
                     $"port={_settings.Port}; profile={_settings.Profile}; autoUpdate={_settings.AutoUpdateOnStart}");
            Log.Info("Edge: " + (_edge.EdgePath ?? "not found"));
            if (_backgroundStart)
            {
                Log.Info("Started in background mode; DSH will start when the tray is clicked");
                UpdateUi();
                return;
            }
            await OpenRequestedAsync();
        }
        catch (Exception ex)
        {
            Fail("初始化失败：" + ex.Message);
        }
    }

    private async Task OpenRequestedAsync()
    {
        if (_exiting)
        {
            return;
        }

        switch (_state)
        {
            case ServiceState.Running when !string.IsNullOrEmpty(_url):
                if (!await ProbeDshHttpAsync(_url, _lifetime.Token, attempts: 3))
                {
                    // The WSL process can still look "running" to the helper
                    // while its Node event loop is wedged (the page spins forever
                    // on 127.0.0.1). Refreshing Edge can never fix that; restart
                    // the service to get a new working process and URL instead.
                    Log.Warn("WSL DSH is running but its HTTP endpoint is not responding; restarting it automatically");
                    _autoRecoveryAttempts = Math.Min(_autoRecoveryAttempts + 1, MaxAutoRecoveryAttempts);
                    await RecoverUnresponsiveServiceAsync();
                    return;
                }
                _autoRecoveryAttempts = 0;
                OpenEdgeSafely();
                return;
            case ServiceState.Running:
                ShowStartupFeedback();
                await EnsureServiceAsync(openAfter: true, update: false);
                return;
            case ServiceState.Preparing:
            case ServiceState.Starting:
            case ServiceState.Stopping:
                _openRequestedWhileBusy = true;
                Log.Info($"Open requested while busy ({_state})");
                return;
            case ServiceState.Stopped:
            case ServiceState.Error:
            default:
                _autoRecoveryAttempts = 0;
                ShowStartupFeedback();
                await EnsureServiceAsync(openAfter: true, update: _settings.AutoUpdateOnStart);
                return;
        }
    }

    private void ShowStartupFeedback(string? initialDetail = null)
    {
        if (_exiting)
        {
            return;
        }
        _showingStartupFeedback = true;
        if (!_feedback.IsActive || _state == ServiceState.Error)
        {
            _feedback.ShowWorking(
                StartupHeadline,
                initialDetail ?? "正在连接 WSL…",
                _edge.GetOpenTargetScreen());
        }
        else if (!string.IsNullOrWhiteSpace(initialDetail))
        {
            _feedback.SetProgress(initialDetail);
        }
        else
        {
            SyncStartupFeedback();
        }
    }

    /// <summary>
    /// Checks that DSH's HTTP endpoint actually answers. A TCP connect and a
    /// PID-file status are not enough: a wedged Node process still accepts
    /// connections and looks "running" to the helper.
    /// </summary>
    private static async Task<bool> ProbeDshHttpAsync(string url, CancellationToken token, int attempts)
    {
        // Probe the unauthenticated origin with a tiny 401 response. Besides
        // avoiding sending the launch token, draining the whole response body
        // matters: aborting a GET after headers can wedge DSH's HTTP server.
        var uri = new Uri(url);
        var healthUrl = uri.GetLeftPart(UriPartial.Authority) + "/";
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false,
                    ConnectTimeout = TimeSpan.FromMilliseconds(1200),
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = TimeSpan.FromMilliseconds(1500),
                };
                using var request = new HttpRequestMessage(HttpMethod.Get, healthUrl);
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);
                await response.Content.ReadAsByteArrayAsync(token);
                if ((int)response.StatusCode < 500)
                {
                    return true;
                }
                Log.Warn($"DSH HTTP health check returned {(int)response.StatusCode} (attempt {attempt}/{attempts})");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                Log.Warn($"DSH HTTP health check timed out (attempt {attempt}/{attempts})");
            }
            catch (HttpRequestException ex)
            {
                Log.Warn($"DSH HTTP health check failed (attempt {attempt}/{attempts}): {ex.Message}");
            }
            if (attempt < attempts)
            {
                await Task.Delay(350, token);
            }
        }
        return false;
    }

    private async Task RecoverUnresponsiveServiceAsync()
    {
        if (_exiting || _busy)
        {
            return;
        }
        _busy = true;
        _openAfterSuccess = true;
        UpdateUi();
        var token = _lifetime.Token;
        try
        {
            Log.Warn($"Restarting the unresponsive WSL DSH service automatically (attempt {_autoRecoveryAttempts}/{MaxAutoRecoveryAttempts})");
            ShowStartupFeedback("DSH 没有响应，正在自动重启…");
            if (!await StopServiceInternalAsync(closeEdge: true, token))
            {
                return;
            }
            if (!await StartAndWaitReadyAsync(token))
            {
                return;
            }
            if (!await ProbeDshHttpAsync(_url, token, attempts: 3))
            {
                Fail("DSH 自动重启后仍没有响应，请稍后点击托盘重试。");
                return;
            }
            Log.Info("Unresponsive DSH service restarted; HTTP endpoint is responding again");
        }
        catch (OperationCanceledException)
        {
            Log.Info("Automatic DSH recovery canceled");
        }
        catch (Exception ex)
        {
            Fail("自动恢复 DSH 失败：" + ex.Message);
        }
        finally
        {
            FinishOperation();
        }
    }

    /// <summary>
    /// After a window opens, sample the HTTP endpoint again. On a slow machine
    /// the newly booted DSH process can wedge shortly after the page title has
    /// loaded; catch that case and recover automatically while the splash is
    /// still visible instead of leaving the user with a spinning page.
    /// </summary>
    private void SchedulePostOpenHealthCheck()
    {
        if (_exiting)
        {
            return;
        }
        _ = VerifyOpenedServiceAsync();
    }

    private async Task VerifyOpenedServiceAsync()
    {
        if (_verifyingOpenedService)
        {
            return;
        }
        _verifyingOpenedService = true;
        var recovered = false;
        try
        {
            // Give the freshly booted page several seconds to finish its
            // startup burst. Probing too early (or restarting because the
            // event loop is busy loading a megabyte of UI) would kill a
            // perfectly healthy startup.
            await Task.Delay(6000, _lifetime.Token);
            if (_exiting || _busy || _state != ServiceState.Running || string.IsNullOrEmpty(_url))
            {
                return;
            }
            if (await ProbeDshHttpAsync(_url, _lifetime.Token, attempts: 3))
            {
                _autoRecoveryAttempts = 0;
                return;
            }
            if (_autoRecoveryAttempts >= MaxAutoRecoveryAttempts)
            {
                Log.Error("DSH is still unresponsive after automatic recovery attempts; leaving the window open for a manual retry");
                return;
            }
            _autoRecoveryAttempts++;
            Log.Warn("DSH stopped responding after its window opened; restarting it automatically");
            await RecoverUnresponsiveServiceAsync();
            recovered = true;
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            Log.Warn("Post-open DSH health check failed: " + ex.Message);
        }
        finally
        {
            _verifyingOpenedService = false;
            if (recovered && !_exiting)
            {
                SchedulePostOpenHealthCheck();
            }
        }
    }

    private void DismissStartupFeedback()
    {
        _showingStartupFeedback = false;
        _feedback.Dismiss();
    }

    private void SyncStartupFeedback()
    {
        if (!_showingStartupFeedback || !_feedback.IsActive)
        {
            return;
        }
        if (_state == ServiceState.Error)
        {
            _feedback.ShowError(string.IsNullOrWhiteSpace(_lastError)
                ? "启动失败，请查看托盘日志。"
                : _lastError);
            return;
        }

        var detail = _state switch
        {
            ServiceState.Preparing => string.IsNullOrWhiteSpace(_statusMessage)
                ? "正在准备 WSL 中的运行环境…"
                : _statusMessage,
            ServiceState.Starting => string.IsNullOrWhiteSpace(_statusMessage)
                ? "正在启动 DSH 服务…"
                : _statusMessage,
            ServiceState.Stopping => string.IsNullOrWhiteSpace(_statusMessage)
                ? "正在停止 DSH 服务…"
                : _statusMessage,
            ServiceState.Running => ReadyDetail,
            _ => "",
        };
        if (!string.IsNullOrWhiteSpace(detail))
        {
            _feedback.SetProgress(detail);
        }
    }

    private async Task EnsureServiceAsync(bool openAfter, bool update)
    {
        if (_exiting)
        {
            return;
        }
        if (_busy)
        {
            if (openAfter)
            {
                _openRequestedWhileBusy = true;
            }
            return;
        }

        _busy = true;
        _openAfterSuccess = openAfter;
        UpdateUi();
        var token = _lifetime.Token;

        try
        {
            SetState(ServiceState.Preparing, "正在连接 WSL…");
            var deploy = await _wsl.DeployHelperAsync(token);
            if (!deploy.Success)
            {
                Fail("无法连接 WSL：" + deploy.Error);
                return;
            }

            var status = await _wsl.StatusAsync(token);
            if (!status.Success)
            {
                Fail("无法读取 DSH 状态：" + status.Error);
                return;
            }
            ApplyStatus(status);

            if (status.Get("state") == "running")
            {
                if (update)
                {
                    SetState(ServiceState.Preparing, "正在检查 DSH 更新…");
                    var check = await _wsl.CheckAsync(token);
                    if (check.Success)
                    {
                        if (check.Flag("update_available"))
                        {
                            Log.Info($"Updating DSH {_version} -> {check.Get("latest_version")} and restarting the service");
                            if (!await StopServiceInternalAsync(closeEdge: true, token))
                            {
                                return;
                            }
                            if (!await PrepareInternalAsync(update: true, token))
                            {
                                return;
                            }
                            if (!await StartAndWaitReadyAsync(token))
                            {
                                return;
                            }
                        }
                        else
                        {
                            Log.Info($"Running DSH {_version} is already the latest version");
                        }
                    }
                    else
                    {
                        Log.Warn("Update check failed; keeping the running DSH instance: " + check.Error);
                    }
                }

                if (_state != ServiceState.Running)
                {
                    if (!string.IsNullOrEmpty(_url))
                    {
                        SetState(ServiceState.Running, null);
                    }
                    else
                    {
                        SetState(ServiceState.Starting, "正在等待 DSH 就绪…");
                        if (!await WaitUntilReadyAsync(token))
                        {
                            return;
                        }
                    }
                }
                UpdateUi();
                return;
            }

            // Nothing is running. Make sure a foreign Windows listener does not
            // steal the localhost port WSL forwarding is about to publish.
            if (await CanConnectAsync("127.0.0.1", _settings.Port, TimeSpan.FromMilliseconds(500), token))
            {
                Fail($"本机端口 {_settings.Port} 已被其他程序占用。请修改 {_settings.FilePath} 中的 port 后重试。");
                return;
            }

            if (!await PrepareInternalAsync(update, token))
            {
                return;
            }
            if (!await StartAndWaitReadyAsync(token))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            Log.Info("Start operation canceled");
        }
        catch (Exception ex)
        {
            Fail("无法启动 DSH：" + ex.Message);
        }
        finally
        {
            FinishOperation();
        }
    }

    private async Task<bool> PrepareInternalAsync(bool update, CancellationToken token)
    {
        _lastPrepareUpdated = false;
        _lastPrepareWarning = "";
        SetState(ServiceState.Preparing, update ? "正在检查并更新 DSH…" : "正在准备 DSH…");
        var result = await _wsl.PrepareAsync(update, token);
        AddWarnings(result);
        if (!result.Success)
        {
            Fail("准备 DSH 失败：" + result.Error);
            return false;
        }
        _version = result.Get("dsh_version");
        _lastPrepareUpdated = result.Flag("updated");
        _lastPrepareWarning = result.Warnings.FirstOrDefault() ?? "";
        Log.Info($"DSH {_version} ready (node {result.Get("node_version")}, updated={_lastPrepareUpdated})");
        UpdateUi();
        return true;
    }

    private async Task<bool> StartAndWaitReadyAsync(CancellationToken token)
    {
        _url = "";
        SetState(ServiceState.Starting, "正在 WSL 中启动 DSH 服务…");
        var start = await _wsl.StartAsync(_settings.Port, _settings.Profile, _settings.Workspace, token);
        AddWarnings(start);
        if (!start.Success)
        {
            Fail("启动 DSH 失败：" + start.Error);
            return false;
        }
        ApplyStatus(start);
        SetState(ServiceState.Starting, "正在等待 DSH 就绪…");
        return await WaitUntilReadyAsync(token);
    }

    private async Task<bool> WaitUntilReadyAsync(CancellationToken token)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(500, token);
            var status = await _wsl.StatusAsync(token);
            if (!status.Success)
            {
                Log.Warn("Status check failed while waiting for DSH: " + status.Error);
                continue;
            }
            if (status.Get("state") != "running")
            {
                Fail("DSH 进程已退出。请打开 DSH 服务日志查看原因。");
                return false;
            }
            ApplyStatus(status);
            if (status.Flag("ready") && !string.IsNullOrEmpty(_url))
            {
                if (await CanConnectAsync("127.0.0.1", _settings.Port, TimeSpan.FromSeconds(2), token))
                {
                    SetState(ServiceState.Running, null);
                    Log.Info($"DSH {_version} ready on 127.0.0.1:{_settings.Port}");
                    return true;
                }
            }
        }

        Fail($"等待 DSH 启动超时（{_settings.Port} 端口没有就绪）。请打开 DSH 服务日志查看原因。");
        return false;
    }

    private async Task<bool> StopServiceInternalAsync(bool closeEdge, CancellationToken token)
    {
        if (closeEdge)
        {
            try
            {
                _edge.CloseAppWindows();
            }
            catch (Exception ex)
            {
                Log.Warn("Unable to close Edge app windows: " + ex.Message);
            }
        }

        var stop = await _wsl.StopAsync(token);
        if (!stop.Success)
        {
            Fail("停止 DSH 失败：" + stop.Error);
            return false;
        }

        _url = "";
        _version = "";
        _lastError = "";
        SetState(ServiceState.Stopped, null);
        Log.Info($"DSH stopped (helper reported stopped={stop.Get("stopped")})");
        return true;
    }

    private async Task StopFromMenuAsync()
    {
        if (_busy || _exiting)
        {
            return;
        }
        DismissStartupFeedback();
        _autoRecoveryAttempts = 0;
        _busy = true;
        _openAfterSuccess = false;
        UpdateUi();
        var token = _lifetime.Token;
        try
        {
            SetState(ServiceState.Stopping, "正在停止 DSH…");
            await StopServiceInternalAsync(closeEdge: true, token);
        }
        catch (OperationCanceledException)
        {
            Log.Info("Stop operation canceled");
        }
        catch (Exception ex)
        {
            Fail("停止 DSH 失败：" + ex.Message);
        }
        finally
        {
            FinishOperation();
        }
    }

    private async Task RestartFromMenuAsync()
    {
        if (_busy || _exiting)
        {
            return;
        }
        DismissStartupFeedback();
        _autoRecoveryAttempts = 0;
        _busy = true;
        _openAfterSuccess = true;
        UpdateUi();
        var token = _lifetime.Token;
        try
        {
            SetState(ServiceState.Stopping, "正在重启 DSH…");
            if (!await StopServiceInternalAsync(closeEdge: true, token))
            {
                return;
            }
            if (!await PrepareInternalAsync(_settings.AutoUpdateOnStart, token))
            {
                return;
            }
            if (!await StartAndWaitReadyAsync(token))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            Log.Info("Restart operation canceled");
        }
        catch (Exception ex)
        {
            Fail("重启 DSH 失败：" + ex.Message);
        }
        finally
        {
            FinishOperation();
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_busy || _exiting)
        {
            return;
        }
        DismissStartupFeedback();
        _busy = true;
        _openAfterSuccess = false;
        UpdateUi();
        var token = _lifetime.Token;
        var wasRunning = _state == ServiceState.Running && !string.IsNullOrEmpty(_url);
        var edgeWasOpen = wasRunning && _edge.HasAppWindow;

        try
        {
            if (!wasRunning)
            {
                SetState(ServiceState.Preparing, "正在检查并更新 DSH…");
                var deploy = await _wsl.DeployHelperAsync(token);
                if (!deploy.Success)
                {
                    Fail("无法连接 WSL：" + deploy.Error);
                    return;
                }
                if (!await PrepareInternalAsync(update: true, token))
                {
                    return;
                }
                if (_lastPrepareWarning.Length > 0)
                {
                    ShowBalloon("DSH 更新检查未完成", _lastPrepareWarning, ToolTipIcon.Warning);
                }
                else if (_lastPrepareUpdated)
                {
                    ShowBalloon("DSH 已更新", $"已更新到 v{_version}，点击托盘即可启动。", ToolTipIcon.Info);
                }
                else
                {
                    ShowBalloon("DSH 已是最新", $"当前版本 v{_version} 已是最新版本。", ToolTipIcon.Info);
                }
                SetState(ServiceState.Stopped, null);
                return;
            }

            var check = await _wsl.CheckAsync(token);
            if (!check.Success)
            {
                ShowBalloon("DSH 更新检查失败", check.Error, ToolTipIcon.Error);
                SetState(ServiceState.Running, null);
                return;
            }
            if (!check.Flag("update_available"))
            {
                ShowBalloon("DSH 已是最新", $"当前版本 v{_version} 已是最新版本。", ToolTipIcon.Info);
                SetState(ServiceState.Running, null);
                return;
            }

            Log.Info($"Update available: {_version} -> {check.Get("latest_version")}");
            SetState(ServiceState.Stopping, "发现新版本，正在更新 DSH…");
            if (!await StopServiceInternalAsync(closeEdge: true, token))
            {
                return;
            }
            if (!await PrepareInternalAsync(update: true, token))
            {
                return;
            }
            if (!await StartAndWaitReadyAsync(token))
            {
                return;
            }
            _openAfterSuccess = edgeWasOpen;
            if (_lastPrepareUpdated)
            {
                ShowBalloon("DSH 已更新", $"已更新到 v{_version}，服务已重启。", ToolTipIcon.Info);
            }
            else if (_lastPrepareWarning.Length > 0)
            {
                ShowBalloon("DSH 更新检查未完成", _lastPrepareWarning, ToolTipIcon.Warning);
            }
            else
            {
                ShowBalloon("DSH 已重启", $"当前版本 v{_version} 已是最新版本。", ToolTipIcon.Info);
            }
        }
        catch (OperationCanceledException)
        {
            Log.Info("Update check canceled");
        }
        catch (Exception ex)
        {
            Fail("检查更新失败：" + ex.Message);
        }
        finally
        {
            FinishOperation();
        }
    }

    private void FinishOperation()
    {
        _busy = false;
        var clickedWhileBusy = _openRequestedWhileBusy;
        _openRequestedWhileBusy = false;
        var open = _openAfterSuccess || clickedWhileBusy;
        _openAfterSuccess = false;
        UpdateUi();
        if (_exiting)
        {
            DismissStartupFeedback();
            return;
        }
        if (open && _state == ServiceState.Running && !string.IsNullOrEmpty(_url))
        {
            OpenEdgeSafely();
            return;
        }
        if (clickedWhileBusy && (_state is ServiceState.Stopped or ServiceState.Error))
        {
            _ = OpenRequestedAsync();
            return;
        }
        if (_state != ServiceState.Error)
        {
            DismissStartupFeedback();
        }
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_exiting || _busy || _pollBusy || _state != ServiceState.Running)
        {
            return;
        }
        _pollBusy = true;
        try
        {
            var status = await _wsl.StatusAsync(_lifetime.Token);
            if (_exiting || _busy)
            {
                return;
            }
            if (!status.Success)
            {
                Log.Warn("Periodic status check failed: " + status.Error);
                return;
            }
            if (status.Get("state") != "running")
            {
                Log.Warn("DSH stopped unexpectedly");
                _url = "";
                _lastError = "DSH 服务已意外停止";
                SetState(ServiceState.Error, "DSH 服务已意外停止");
                ShowBalloon("DeepSeek Harness (WSL)", "WSL 中的 DSH 已停止。点击托盘可重新启动。", ToolTipIcon.Warning);
                return;
            }
            ApplyStatus(status);
            UpdateUi();
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            Log.Warn("Periodic status check failed: " + ex.Message);
        }
        finally
        {
            _pollBusy = false;
        }
    }

    private void ApplyStatus(HelperResult status)
    {
        if (!string.IsNullOrEmpty(status.Get("distro")) && status.Get("distro") != "unknown")
        {
            _distro = status.Get("distro");
        }
        if (!string.IsNullOrEmpty(status.Get("home")))
        {
            _home = status.Get("home");
        }
        if (!string.IsNullOrEmpty(status.Get("log")))
        {
            _serverLog = status.Get("log");
        }
        if (!string.IsNullOrEmpty(status.Get("version")))
        {
            _version = status.Get("version");
        }
        _url = status.Get("url");
    }

    private void AddWarnings(HelperResult result)
    {
        foreach (var warning in result.Warnings)
        {
            Log.Warn("DSH helper: " + warning);
        }
    }

    private void SetState(ServiceState state, string? message)
    {
        _state = state;
        _statusMessage = message ?? "";
        if (state is ServiceState.Running or ServiceState.Preparing or ServiceState.Starting or ServiceState.Stopping)
        {
            _lastError = "";
        }
        SyncStartupFeedback();
        UpdateUi();
    }

    private void Fail(string message)
    {
        _lastError = Log.Redact(message);
        _url = "";
        Log.Error(_lastError);
        SetState(ServiceState.Error, _lastError);
        ShowBalloon("DeepSeek Harness (WSL)", _lastError, ToolTipIcon.Error);
    }

    private void UpdateUi()
    {
        if (_tray == null || _menu == null)
        {
            return;
        }

        var statusLabel = _state switch
        {
            ServiceState.Stopped => "已停止",
            ServiceState.Preparing => "准备中",
            ServiceState.Starting => "启动中",
            ServiceState.Running => "运行中",
            ServiceState.Stopping => "停止中",
            ServiceState.Error => "出错",
            _ => "未知",
        };
        var subtitle = _state switch
        {
            ServiceState.Stopped => $"WSL · 端口 {_settings.Port} · 服务未启动",
            ServiceState.Preparing => string.IsNullOrEmpty(_statusMessage) ? "正在准备运行环境…" : _statusMessage,
            ServiceState.Starting => string.IsNullOrEmpty(_statusMessage) ? "正在启动 WSL 中的 DSH…" : _statusMessage,
            ServiceState.Running => string.IsNullOrEmpty(_version)
                ? $"WSL · 端口 {_settings.Port} · 运行中"
                : $"WSL · DSH v{_version}",
            ServiceState.Stopping => string.IsNullOrEmpty(_statusMessage) ? "正在停止 DSH…" : _statusMessage,
            ServiceState.Error => string.IsNullOrEmpty(_lastError) ? "服务出错了，请查看服务日志" : _lastError,
            _ => "",
        };

        var shortStatus = _state switch
        {
            ServiceState.Stopped => "已停止",
            ServiceState.Preparing => "正在准备",
            ServiceState.Starting => "正在启动",
            ServiceState.Running => string.IsNullOrEmpty(_version) ? "运行中" : $"运行中 v{_version}",
            ServiceState.Stopping => "正在停止",
            ServiceState.Error => "出错",
            _ => "",
        };
        _tray.Text = Truncate($"DeepSeek Harness (WSL) - {shortStatus}", 63);

        _menu.UpdateState(new TrayMenuSnapshot
        {
            State = _state,
            StatusLabel = statusLabel,
            Subtitle = subtitle,
            IsBusy = _busy,
            IsExiting = _exiting,
            AutoUpdateEnabled = _settings.AutoUpdateOnStart,
            StartupEnabled = _startupEnabled,
        });
    }

    private void OpenEdgeSafely()
    {
        if (string.IsNullOrEmpty(_url))
        {
            DismissStartupFeedback();
            ShowBalloon("无法打开", "DSH 尚未就绪，请稍后重试。", ToolTipIcon.Warning);
            return;
        }
        try
        {
            if (_edge.Open(_url))
            {
                Log.Info($"Opened DSH app window (port {_settings.Port})");
                SchedulePostOpenHealthCheck();
            }
            else
            {
                Log.Error("Edge app window did not appear after launch");
                DismissStartupFeedback();
                ShowBalloon("无法打开 DSH 窗口", "DSH 已就绪，但 Edge 窗口没有出现。请查看托盘日志后重试。", ToolTipIcon.Error);
            }
        }
        catch (FileNotFoundException ex)
        {
            DismissStartupFeedback();
            Log.Error("Microsoft Edge not found: " + ex.Message);
            MessageBox.Show(
                ex.Message + "\n\n请安装 Microsoft Edge 后重试。",
                "DeepSeek Harness (WSL)",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            DismissStartupFeedback();
            Log.Error("Unable to open Edge app window: " + ex.Message);
            ShowBalloon("无法打开 Edge", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            DismissStartupFeedback();
        }
    }

    private void ToggleAutoUpdate()
    {
        _settings.AutoUpdateOnStart = !_settings.AutoUpdateOnStart;
        try
        {
            _settings.Save();
            Log.Info("Auto-update on start set to " + _settings.AutoUpdateOnStart);
        }
        catch (Exception ex)
        {
            _settings.AutoUpdateOnStart = !_settings.AutoUpdateOnStart;
            Log.Error("Unable to save settings: " + ex.Message);
            ShowBalloon("无法保存设置", ex.Message, ToolTipIcon.Error);
        }
        UpdateUi();
    }

    private void ToggleStartup()
    {
        try
        {
            var enable = !ReadStartupShortcutState();
            ShortcutHelper.SetStartupShortcut(enable);
            _startupEnabled = enable;
            Log.Info("Startup shortcut set to " + enable);
        }
        catch (Exception ex)
        {
            _startupEnabled = ReadStartupShortcutState();
            Log.Error("Unable to update startup shortcut: " + ex.Message);
            ShowBalloon("无法修改开机启动", ex.Message, ToolTipIcon.Error);
        }
        UpdateUi();
    }

    private void RecreateDesktopShortcut()
    {
        try
        {
            ShortcutHelper.CreateDesktopShortcut();
            Log.Info("Desktop shortcut recreated: " + ShortcutHelper.DesktopShortcutPath);
            ShowBalloon("DeepSeek Harness (WSL)", "已重新创建桌面快捷方式。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Error("Unable to create desktop shortcut: " + ex.Message);
            ShowBalloon("无法创建快捷方式", ex.Message, ToolTipIcon.Error);
        }
    }

    private static void OpenInNotepad(string path)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "notepad.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(path);
        Process.Start(startInfo);
    }

    private void OpenTrayLog()
    {
        try
        {
            if (!File.Exists(Log.LogFile))
            {
                ShowBalloon("没有托盘日志", "还没有生成托盘日志。", ToolTipIcon.Info);
                return;
            }
            OpenInNotepad(Log.LogFile);
        }
        catch (Exception ex)
        {
            ShowBalloon("无法打开日志", ex.Message, ToolTipIcon.Warning);
        }
    }

    private async Task OpenServerLogAsync()
    {
        try
        {
            if (string.IsNullOrEmpty(_distro) || string.IsNullOrEmpty(_home) || string.IsNullOrEmpty(_serverLog))
            {
                var status = await _wsl.StatusAsync(_lifetime.Token);
                if (status.Success)
                {
                    ApplyStatus(status);
                }
            }
            var distro = !string.IsNullOrEmpty(_distro) ? _distro : _settings.Distro;
            var logPath = _serverLog;
            if (string.IsNullOrEmpty(logPath) && !string.IsNullOrEmpty(_home))
            {
                logPath = _home.TrimEnd('/') + "/.local/share/dsh-wsl/logs/dsh-web.log";
            }
            if (string.IsNullOrEmpty(distro) || string.IsNullOrEmpty(logPath))
            {
                ShowBalloon("无法定位 DSH 日志", "请先启动一次 DSH，再打开日志。", ToolTipIcon.Warning);
                return;
            }
            var uncPath = $@"\\wsl$\{distro}" + logPath.Replace('/', '\\');
            if (!File.Exists(uncPath))
            {
                ShowBalloon("没有 DSH 日志", "还没有生成 DSH 服务日志。", ToolTipIcon.Info);
                return;
            }
            OpenInNotepad(uncPath);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to open DSH server log: " + ex.Message);
            ShowBalloon("无法打开 DSH 日志", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void OpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(Settings.DataDirectory);
            Process.Start(new ProcessStartInfo { FileName = Settings.DataDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBalloon("无法打开数据目录", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void OpenSettingsFile()
    {
        try
        {
            if (!File.Exists(_settings.FilePath))
            {
                _settings.Save();
            }
            Process.Start(new ProcessStartInfo { FileName = _settings.FilePath, UseShellExecute = true });
            ShowBalloon("配置文件", "修改配置后请从托盘菜单退出并重新打开本应用。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            ShowBalloon("无法打开配置文件", ex.Message, ToolTipIcon.Warning);
        }
    }

    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }
        _exiting = true;
        _openAfterSuccess = false;
        _openRequestedWhileBusy = false;
        DismissStartupFeedback();
        Log.Info("Exit requested; stopping WSL DSH");
        _menu.Dismiss();
        _pollTimer.Stop();
        _lifetime.Cancel();
        SetState(ServiceState.Stopping, "正在停止 DSH 并退出…");

        try
        {
            _edge.CloseAppWindows();
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to close Edge app windows on exit: " + ex.Message);
        }

        for (var i = 0; i < 20 && _busy; i++)
        {
            await Task.Delay(100);
        }

        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var stop = await _wsl.StopAsync(stopCts.Token);
            if (stop.Success)
            {
                Log.Info($"WSL DSH stopped on exit (stopped={stop.Get("stopped")})");
            }
            else
            {
                Log.Warn("Stop on exit failed: " + stop.Error);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Stop on exit failed: " + ex.Message);
        }
        CleanupAndExit();
    }

    private void CleanupAndExit()
    {
        try
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
        }
        catch
        {
        }
        try
        {
            _singleInstance.Dispose();
        }
        catch
        {
        }
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch
        {
        }
        try
        {
            _menu.Dismiss();
            _menu.Dispose();
        }
        catch
        {
        }
        try
        {
            _feedback.Dismiss();
            _feedback.Dispose();
        }
        catch
        {
        }
        try
        {
            _appIcon.Dispose();
        }
        catch
        {
        }
        try
        {
            _invoker.Dispose();
        }
        catch
        {
        }
        Application.ExitThread();
    }

    private static async Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout, CancellationToken token)
    {
        using var client = new TcpClient();
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        connectCts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(host, port, connectCts.Token);
            return client.Connected;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        try
        {
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = Truncate(text, 250);
            _tray.BalloonTipIcon = icon;
            _tray.ShowBalloonTip(3500);
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to show balloon tip: " + ex.Message);
        }
    }

    private static string Truncate(string text, int maxLength)
    {
        var singleLine = text.Replace("\r", " ").Replace("\n", " ");
        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 1)] + "…";
    }
}
