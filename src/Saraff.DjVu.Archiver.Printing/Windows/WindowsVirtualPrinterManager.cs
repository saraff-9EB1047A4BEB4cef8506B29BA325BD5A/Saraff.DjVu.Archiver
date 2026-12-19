#pragma warning disable CA1416
using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Saraff.DjVu.Archiver.Printing.Windows;

internal static class WindowsVirtualPrinterScripts {

    public const string DriverName = "Microsoft Print To PDF";
    public const string OwnershipComment = "SARAFF.DjVuFolio managed";

    private const string QueryScriptTemplate = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $ErrorActionPreference = 'Stop'
        $name = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('__PRINTER_NAME_B64__'))
        if ([string]::IsNullOrWhiteSpace($name)) { throw 'Printer name is required.' }
        $items = @(Get-Printer | Where-Object { $_.Name -eq $name })
        if ($items.Count -eq 0) { Write-Output '{"installed":false}'; exit 0 }
        if ($items.Count -ne 1) { throw 'Ambiguous printer name.' }
        $p = $items[0]
        $managed = ($null -ne $p.Comment) -and ($p.Comment -eq 'SARAFF.DjVuFolio managed')
        $value = @{ installed = $true; driver = $p.DriverName; port = $p.PortName; managed = $managed } | ConvertTo-Json -Compress
        Write-Output $value
        """;

    private const string InstallScriptTemplate = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $ErrorActionPreference = 'Stop'
        $name = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('__PRINTER_NAME_B64__'))
        $port = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('__PORT_NAME_B64__'))
        $driver = 'Microsoft Print To PDF'
        $marker = 'SARAFF.DjVuFolio managed'
        $registry = 'HKLM:\SOFTWARE\SARAFF\DjVuFolio'
        if ([string]::IsNullOrWhiteSpace($name)) { throw 'Printer name is required.' }
        if ([string]::IsNullOrWhiteSpace($port)) { throw 'Printer port is required.' }
        if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) {
            Add-PrinterDriver -Name $driver
        }
        $existing = @(Get-Printer | Where-Object { $_.Name -eq $name })
        if ($existing.Count -gt 1) { throw 'Ambiguous printer name.' }
        $state = Get-ItemProperty -Path $registry -ErrorAction SilentlyContinue
        $portCreated = $false
        $previousPort = $null
        if ($existing.Count -eq 1) {
            if ($null -eq $existing[0].Comment -or $existing[0].Comment -ne $marker) {
                throw 'A print queue with this name is not managed by SARAFF DjVuFolio.'
            }
            if ($null -ne $state -and $state.PrinterName -eq $name -and $state.CreatedPort -eq '1') {
                if ($state.PortName -eq $port) {
                    $portCreated = $true
                } else {
                    $previousPort = $state.PortName
                }
            }
            Remove-Printer -InputObject $existing[0]
        }
        if ($null -ne $previousPort -and -not [string]::IsNullOrWhiteSpace($previousPort)) {
            $oldPorts = @(Get-PrinterPort | Where-Object { $_.Name -eq $previousPort })
            if ($oldPorts.Count -eq 1) {
                $oldUsers = @(Get-Printer | Where-Object { $_.PortName -eq $previousPort })
                if ($oldUsers.Count -eq 0) {
                    Remove-PrinterPort -InputObject $oldPorts[0]
                }
            }
        }
        $ports = @(Get-PrinterPort | Where-Object { $_.Name -eq $port })
        if ($ports.Count -gt 1) { throw 'Ambiguous printer port name.' }
        if ($ports.Count -eq 0) {
            Add-PrinterPort -Name $port
            $portCreated = $true
        }
        Add-Printer -Name $name -DriverName $driver -PortName $port -Comment $marker
        New-Item -Path $registry -Force | Out-Null
        New-ItemProperty -Path $registry -Name PrinterName -Value $name -PropertyType String -Force | Out-Null
        New-ItemProperty -Path $registry -Name PortName -Value $port -PropertyType String -Force | Out-Null
        New-ItemProperty -Path $registry -Name CreatedPort -Value $(if ($portCreated) { '1' } else { '0' }) -PropertyType String -Force | Out-Null
        Write-Output 'OK'
        """;

    private const string UninstallScriptTemplate = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $ErrorActionPreference = 'Stop'
        $name = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('__PRINTER_NAME_B64__'))
        $port = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('__PORT_NAME_B64__'))
        $marker = 'SARAFF.DjVuFolio managed'
        $registry = 'HKLM:\SOFTWARE\SARAFF\DjVuFolio'
        if ([string]::IsNullOrWhiteSpace($name)) { throw 'Printer name is required.' }
        if ([string]::IsNullOrWhiteSpace($port)) { throw 'Printer port is required.' }
        $existing = @(Get-Printer | Where-Object { $_.Name -eq $name })
        if ($existing.Count -gt 1) { throw 'Ambiguous printer name.' }
        if ($existing.Count -eq 1) {
            if ($null -eq $existing[0].Comment -or $existing[0].Comment -ne $marker) {
                throw 'A print queue with this name is not managed by SARAFF DjVuFolio.'
            }
            Remove-Printer -InputObject $existing[0]
        }
        $state = Get-ItemProperty -Path $registry -ErrorAction SilentlyContinue
        if ($null -ne $state -and $state.PrinterName -eq $name) {
            if (-not [string]::IsNullOrWhiteSpace($state.PortName)) {
                $port = $state.PortName
            }
            if ($state.CreatedPort -eq '1') {
                $ports = @(Get-PrinterPort | Where-Object { $_.Name -eq $port })
                if ($ports.Count -eq 1) {
                    $users = @(Get-Printer | Where-Object { $_.PortName -eq $port })
                    if ($users.Count -eq 0) {
                        Remove-PrinterPort -InputObject $ports[0]
                    }
                }
            }
            Remove-Item -Path $registry -Force -ErrorAction SilentlyContinue
        }
        Write-Output 'OK'
        """;

    private const string LauncherScriptTemplate = """
        $ErrorActionPreference = 'Stop'
        $command = '__COMMAND_B64__'
        $arguments = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-EncodedCommand',$command)
        $process = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments -Wait -PassThru
        exit $process.ExitCode
        """;

    public static string BuildQueryScript(string printerName) {
        return QueryScriptTemplate.Replace("__PRINTER_NAME_B64__", EncodeData(printerName), StringComparison.Ordinal);
    }

    public static string BuildInstallScript(string printerName, string portName) {
        return InstallScriptTemplate
            .Replace("__PRINTER_NAME_B64__", EncodeData(printerName), StringComparison.Ordinal)
            .Replace("__PORT_NAME_B64__", EncodeData(portName), StringComparison.Ordinal);
    }

    public static string BuildUninstallScript(string printerName, string portName) {
        return UninstallScriptTemplate
            .Replace("__PRINTER_NAME_B64__", EncodeData(printerName), StringComparison.Ordinal)
            .Replace("__PORT_NAME_B64__", EncodeData(portName), StringComparison.Ordinal);
    }

    public static string BuildLauncherScript(string encodedCommand) {
        return LauncherScriptTemplate.Replace(
            "__COMMAND_B64__",
            encodedCommand,
            StringComparison.Ordinal);
    }

    private static string EncodeData(string value) {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? ""));
    }
}

/// <summary>
/// Windows virtual printer backed by the built-in Microsoft Print To PDF driver and a local file port.
/// </summary>
public sealed class WindowsVirtualPrinterManager : VirtualPrinterManager {

    private const string PowerShell = "powershell.exe";

    public override string Platform => "windows";

    public override string GetPortName(string inboxDirectory) {
        return Path.Combine(Path.GetFullPath(inboxDirectory), PrintPaths.IncomingFileName);
    }

    public override VirtualPrinterStatus GetStatus(string printerName, string inboxDirectory) {
        string port = this.GetPortName(inboxDirectory);
        try {
            ProcessResult result = RunPowerShell(
                WindowsVirtualPrinterScripts.BuildQueryScript(printerName),
                elevate: false);
            if (result.ExitCode != 0) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = null,
                    Message = FirstNonEmpty(result.StandardError, result.StandardOutput),
                };
            }
            string output = ExtractJson(result.StandardOutput);
            if (string.IsNullOrWhiteSpace(output)) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = null,
                    Message = FirstNonEmpty(result.StandardError, result.StandardOutput),
                };
            }
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement root = document.RootElement;
            bool installed = root.TryGetProperty("installed", out JsonElement installedElement)
                && installedElement.ValueKind == JsonValueKind.True;
            if (!installed) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = null,
                    DriverName = WindowsVirtualPrinterScripts.DriverName,
                };
            }
            bool managed = root.TryGetProperty("managed", out JsonElement managedElement)
                && managedElement.ValueKind == JsonValueKind.True;
            if (!managed) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = null,
                    Message = "A print queue with this name is not managed by SARAFF DjVuFolio.",
                };
            }
            string? actualPort = root.TryGetProperty("port", out JsonElement portElement)
                ? portElement.GetString()
                : null;
            string? driver = root.TryGetProperty("driver", out JsonElement driverElement)
                ? driverElement.GetString()
                : null;
            return new VirtualPrinterStatus {
                PrinterName = printerName,
                IsInstalled = true,
                PortName = actualPort,
                DriverName = driver,
            };
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is JsonException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            return new VirtualPrinterStatus {
                PrinterName = printerName,
                PortName = null,
                Message = exception.Message,
            };
        }
    }

    public override void Install(string printerName, string inboxDirectory) {
        if (string.IsNullOrWhiteSpace(printerName)) {
            throw new ArgumentException("A printer name is required.", nameof(printerName));
        }
        string fullInbox = Path.GetFullPath(inboxDirectory);
        if (PrintPaths.ContainsControlCharacters(fullInbox)) {
            throw new ArgumentException(
                "The print inbox path must not contain control characters.",
                nameof(inboxDirectory));
        }
        Directory.CreateDirectory(fullInbox);
        string port = this.GetPortName(fullInbox);
        ProcessResult result = RunPowerShell(
            WindowsVirtualPrinterScripts.BuildInstallScript(printerName.Trim(), port),
            elevate: true);
        EnsureSuccess(result, "Failed to install the virtual printer.");
    }

    public override void Uninstall(string printerName, string inboxDirectory) {
        string port = this.GetPortName(inboxDirectory);
        ProcessResult result = RunPowerShell(
            WindowsVirtualPrinterScripts.BuildUninstallScript(printerName, port),
            elevate: true);
        EnsureSuccess(result, "Failed to remove the virtual printer.");
    }

    private static ProcessResult RunPowerShell(string script, bool elevate) {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        if (!elevate || Environment.IsPrivilegedProcess) {
            return ProcessRunner.Run(
                PowerShell,
                new[] {
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded,
                },
                timeoutMilliseconds: 300000);
        }
        string launcher = WindowsVirtualPrinterScripts.BuildLauncherScript(encoded);
        string launcherEncoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher));
        return ProcessRunner.Run(
            PowerShell,
            new[] {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-EncodedCommand",
                launcherEncoded,
            },
            timeoutMilliseconds: 300000);
    }

    private static void EnsureSuccess(ProcessResult result, string message) {
        if (result.ExitCode == 0) {
            return;
        }
        string detail = FirstNonEmpty(result.StandardError, result.StandardOutput);
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(detail) ? message : message + " " + detail.Trim());
    }

    private static string ExtractJson(string text) {
        if (string.IsNullOrWhiteSpace(text)) {
            return "";
        }
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text.Substring(start, end - start + 1) : text.Trim();
    }

    private static string FirstNonEmpty(string first, string second) {
        if (!string.IsNullOrWhiteSpace(first)) {
            return first.Trim();
        }
        return second?.Trim() ?? "";
    }
}
