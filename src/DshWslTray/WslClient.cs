using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DshWslTray;

internal sealed class HelperResult
{
    public bool Success { get; init; }
    public int ExitCode { get; init; }
    public string Error { get; init; } = "";
    public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
    public string RawOutput { get; init; } = "";

    public string Get(string key) => Fields.TryGetValue(key, out var value) ? value : "";
    public bool Flag(string key) => Get(key) == "1";
}

internal sealed class WslClient
{
    private const string HelperCommand = "exec \"$HOME/.local/share/dsh-wsl/bin/dsh-wsl\"";
    private static readonly Lazy<string> HelperScript = new(LoadHelperScript);
    private static readonly Regex TokenRegex = new(@"(?i)([?&]token=)[^&\s""'<>]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string? _distro;
    private readonly string _wslPath;

    public WslClient(string? distro)
    {
        _distro = string.IsNullOrWhiteSpace(distro) ? null : distro.Trim();
        var systemWsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        _wslPath = File.Exists(systemWsl) ? systemWsl : "wsl.exe";
    }

    public string Description => _distro == null ? "默认 WSL 发行版" : _distro;

    public async Task<HelperResult> DeployHelperAsync(CancellationToken cancellationToken)
    {
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(HelperScript.Value));
        const string command =
            "set -e; umask 077; d=\"$HOME/.local/share/dsh-wsl/bin\"; mkdir -p \"$d\"; " +
            "tmp=\"$d/.dsh-wsl.tmp.$$\"; base64 -d > \"$tmp\"; chmod 700 \"$tmp\"; " +
            "mv -f \"$tmp\" \"$d/dsh-wsl\"";
        return await RunRawAsync(command, TimeSpan.FromSeconds(30), base64, cancellationToken);
    }

    public Task<HelperResult> PrepareAsync(bool update, CancellationToken cancellationToken) =>
        RunHelperAsync(update ? "prepare --update" : "prepare", TimeSpan.FromMinutes(20), cancellationToken);

    public Task<HelperResult> CheckAsync(CancellationToken cancellationToken) =>
        RunHelperAsync("check", TimeSpan.FromMinutes(2), cancellationToken);

    public Task<HelperResult> StatusAsync(CancellationToken cancellationToken) =>
        RunHelperAsync("status", TimeSpan.FromSeconds(20), cancellationToken);

    public Task<HelperResult> StopAsync(CancellationToken cancellationToken) =>
        RunHelperAsync("stop", TimeSpan.FromSeconds(30), cancellationToken);

    public Task<HelperResult> StartAsync(int port, string profile, string? workspace, CancellationToken cancellationToken)
    {
        var arguments = $"start --port {port.ToString(CultureInfo.InvariantCulture)} --profile {ShellQuote(profile)}";
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            arguments += " --workspace " + ShellQuote(workspace);
        }
        return RunHelperAsync(arguments, TimeSpan.FromSeconds(30), cancellationToken);
    }

    private Task<HelperResult> RunHelperAsync(string arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        RunRawAsync(HelperCommand + " " + arguments, timeout, null, cancellationToken);

    private async Task<HelperResult> RunRawAsync(
        string bashCommand,
        TimeSpan timeout,
        string? standardInput,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo;
        try
        {
            startInfo = CreateStartInfo(bashCommand, standardInput != null);
        }
        catch (Exception ex)
        {
            return Failure("无法准备 WSL 命令：" + ex.Message);
        }

        using var process = new Process { StartInfo = startInfo };
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            if (!process.Start())
            {
                return Failure("无法启动 wsl.exe");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Unable to start wsl.exe: " + ex.Message);
            return Failure("无法启动 WSL（wsl.exe）：" + ex.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            if (standardInput != null)
            {
                await process.StandardInput.WriteAsync(standardInput);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort.
            }
            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch
            {
                // Best effort.
            }
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            return Failure($"WSL 操作超时（{timeout.TotalSeconds:0} 秒）");
        }

        string stdout;
        string stderr;
        try
        {
            stdout = await stdoutTask;
            stderr = await stderrTask;
        }
        catch (Exception ex)
        {
            return Failure("无法读取 WSL 输出：" + ex.Message);
        }

        return ParseResult(process.ExitCode, stdout, stderr);
    }

    private ProcessStartInfo CreateStartInfo(string bashCommand, bool redirectInput)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _wslPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectInput,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (redirectInput)
        {
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
        }
        if (_distro != null)
        {
            startInfo.ArgumentList.Add("-d");
            startInfo.ArgumentList.Add(_distro);
        }
        // -e/--exec passes argv directly to the Linux program. Without it WSL
        // hands the rest of the command line to the distro's default shell,
        // which breaks bash -c quoting (and would depend on the user's shell).
        startInfo.ArgumentList.Add("-e");
        startInfo.ArgumentList.Add("bash");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(bashCommand);
        startInfo.Environment["WSL_UTF8"] = "1";
        return startInfo;
    }

    private static HelperResult ParseResult(int exitCode, string stdout, string stderr)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var error = "";

        foreach (var rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("DSH_WSL:", StringComparison.Ordinal))
            {
                continue;
            }
            var payload = line["DSH_WSL:".Length..];
            var separator = payload.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }
            var key = payload[..separator].Trim();
            var value = payload[(separator + 1)..].Trim();
            if (key.Equals("warning", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(value);
            }
            else if (key.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                error = value;
            }
            else
            {
                fields[key] = value;
            }
        }

        if (error.Length == 0 && exitCode != 0)
        {
            var lines = stderr
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith("dsh-wsl:", StringComparison.Ordinal))
                .TakeLast(4)
                .ToArray();
            error = lines.Length > 0
                ? string.Join(" | ", lines)
                : $"WSL helper exited with code {exitCode}";
        }

        var result = new HelperResult
        {
            Success = exitCode == 0 && error.Length == 0,
            ExitCode = exitCode,
            Error = Redact(error),
            RawOutput = Redact(stdout),
        };
        foreach (var pair in fields)
        {
            result.Fields[pair.Key] = pair.Value;
        }
        result.Warnings.AddRange(warnings.Select(Redact));
        return result;
    }

    private static HelperResult Failure(string error) => new()
    {
        Success = false,
        ExitCode = -1,
        Error = Redact(error),
    };

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Redact(string value) => TokenRegex.Replace(value, "$1***");

    private static string LoadHelperScript()
    {
        using var stream = typeof(WslClient).Assembly.GetManifestResourceStream("DshWslTray.dsh-wsl.sh")
            ?? throw new InvalidOperationException("embedded helper script is missing");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n").Replace("\r", "\n");
    }
}
