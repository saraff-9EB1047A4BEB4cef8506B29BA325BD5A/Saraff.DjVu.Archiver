using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Saraff.DjVu.Archiver.Printing.Linux;

internal static class LinuxVirtualPrinterScripts {

    public const string InboxMarker = "# dvfolio-inbox: ";
    public const string OwnershipDeviceUri = "dvfolio:/saraff-djvufolio";

    private const string ReceiverScript = """
        INBOX="$1"
        [ -d "$INBOX" ] || exit 1
        [ ! -L "$INBOX" ] || exit 1
        STAGE="$(mktemp "$INBOX/.dvfolio-print-XXXXXX.tmp")" || exit 1
        TARGET=""
        cleanup() {
            if [ -n "$STAGE" ]; then rm -f -- "$STAGE"; fi
            if [ -n "$TARGET" ]; then rm -f -- "$TARGET"; fi
        }
        trap cleanup EXIT HUP INT TERM
        cat > "$STAGE" || exit 1
        chmod 644 "$STAGE" || exit 1
        TARGET="$(mktemp "$INBOX/print-XXXXXX.pdf")" || exit 1
        mv -f -- "$STAGE" "$TARGET" || exit 1
        STAGE=""
        TARGET=""
        trap - EXIT HUP INT TERM
        exit 0
        """;

    private const string InstallOperationScript = """
        set -eu
        export LC_ALL=C
        [ "$#" -eq 8 ] || exit 64
        QUEUE="$1"
        DISPLAY_NAME="$2"
        INBOX="$3"
        RUN_UID="$4"
        RUN_GID="$5"
        BACKEND_CONTENT="$6"
        PPD_CONTENT="$7"
        CONFIG_CONTENT="$8"
        case "$QUEUE" in
            ''|*[!A-Za-z0-9._-]*) echo 'Invalid print queue name.' >&2; exit 64 ;;
        esac
        [ "${#QUEUE}" -le 127 ] || exit 64
        [ -n "$DISPLAY_NAME" ] || exit 64
        case "$RUN_UID" in ''|*[!0-9]*) exit 64 ;; esac
        case "$RUN_GID" in ''|*[!0-9]*) exit 64 ;; esac
        case "$INBOX" in /*) ;; *) exit 64 ;; esac
        for DIR in "$INBOX" "$INBOX/work" "$INBOX/processed" "$INBOX/failed"; do
            [ -d "$DIR" ] || exit 64
            [ ! -L "$DIR" ] || exit 64
            [ "$(stat -c %u:%g -- "$DIR")" = "$RUN_UID:$RUN_GID" ] || {
                echo 'The print inbox must be owned by the installing user.' >&2
                exit 64
            }
        done
        if ! command -v lpstat >/dev/null 2>&1 || ! command -v lpadmin >/dev/null 2>&1; then
            echo 'CUPS command-line tools are unavailable.' >&2
            exit 69
        fi
        if ! lpstat -r >/dev/null 2>&1; then
            echo 'The CUPS scheduler is not running.' >&2
            exit 69
        fi
        if [ -d /usr/lib/cups/backend ]; then
            BACKEND_DIR=/usr/lib/cups/backend
        elif [ -d /usr/libexec/cups/backend ]; then
            BACKEND_DIR=/usr/libexec/cups/backend
        else
            echo 'The CUPS backend directory was not found.' >&2
            exit 69
        fi
        BACKEND="$BACKEND_DIR/dvfolio"
        PPD_DIR=/usr/share/ppd/saraff-dvfolio
        PPD="$PPD_DIR/SARAFF.DjVuFolio.ppd"
        CONFIG_DIR=/etc/saraff-djvufolio
        CONFIG="$CONFIG_DIR/install.conf"
        if [ -f "$BACKEND" ] && ! grep -q '^# dvfolio-managed: 1$' "$BACKEND" 2>/dev/null; then
            echo 'A different CUPS backend already uses the dvfolio name.' >&2
            exit 73
        fi
        if [ -f "$CONFIG" ]; then
            EXISTING_QUEUE="$(sed -n 's/^queue=//p' "$CONFIG" | head -n 1)"
        else
            EXISTING_QUEUE="$(lpstat -v 2>/dev/null | awk '$1 == "device" && $2 == "for" && $4 == "dvfolio:/saraff-djvufolio" { sub(/:$/, "", $3); print $3; exit }')"
        fi
        if [ -n "$EXISTING_QUEUE" ] && [ "$EXISTING_QUEUE" != "$QUEUE" ]; then
            echo 'Another SARAFF DjVuFolio print queue is already installed.' >&2
            exit 73
        fi
        if lpstat -p "$QUEUE" >/dev/null 2>&1; then
            if ! lpstat -v "$QUEUE" 2>/dev/null | grep -F "device for $QUEUE: dvfolio:/saraff-djvufolio" >/dev/null 2>&1; then
                echo 'A print queue with this name is not managed by SARAFF DjVuFolio.' >&2
                exit 73
            fi
            lpadmin -x "$QUEUE" || {
                echo 'Failed to replace the existing SARAFF DjVuFolio print queue.' >&2
                exit 1
            }
        fi
        install -d -m 755 "$PPD_DIR" "$CONFIG_DIR"
        printf '%s' "$BACKEND_CONTENT" > "$BACKEND"
        chown root:root "$BACKEND"
        chmod 700 "$BACKEND"
        printf '%s' "$PPD_CONTENT" > "$PPD"
        chmod 644 "$PPD"
        printf '%s' "$CONFIG_CONTENT" > "$CONFIG"
        chmod 644 "$CONFIG"
        lpadmin -p "$QUEUE" -D "$DISPLAY_NAME" -v 'dvfolio:/saraff-djvufolio' -P "$PPD" -E -o printer-is-shared=false || exit 1
        """;

    private const string UninstallOperationScript = """
        set -eu
        export LC_ALL=C
        [ "$#" -eq 1 ] || exit 64
        QUEUE="$1"
        case "$QUEUE" in
            ''|*[!A-Za-z0-9._-]*) echo 'Invalid print queue name.' >&2; exit 64 ;;
        esac
        if ! command -v lpstat >/dev/null 2>&1 || ! command -v lpadmin >/dev/null 2>&1; then
            echo 'CUPS command-line tools are unavailable.' >&2
            exit 69
        fi
        if ! lpstat -r >/dev/null 2>&1; then
            echo 'The CUPS scheduler is not running.' >&2
            exit 69
        fi
        if [ -d /usr/lib/cups/backend ]; then
            BACKEND_DIR=/usr/lib/cups/backend
        elif [ -d /usr/libexec/cups/backend ]; then
            BACKEND_DIR=/usr/libexec/cups/backend
        else
            echo 'The CUPS backend directory was not found.' >&2
            exit 69
        fi
        BACKEND="$BACKEND_DIR/dvfolio"
        PPD=/usr/share/ppd/saraff-dvfolio/SARAFF.DjVuFolio.ppd
        CONFIG=/etc/saraff-djvufolio/install.conf
        if [ -f "$CONFIG" ]; then
            EXISTING_QUEUE="$(sed -n 's/^queue=//p' "$CONFIG" | head -n 1)"
            if [ -n "$EXISTING_QUEUE" ] && [ "$EXISTING_QUEUE" != "$QUEUE" ]; then
                echo 'This print queue does not own the SARAFF DjVuFolio configuration.' >&2
                exit 73
            fi
        fi
        if [ -f "$BACKEND" ] && ! grep -q '^# dvfolio-managed: 1$' "$BACKEND" 2>/dev/null; then
            echo 'The dvfolio CUPS backend is not managed by SARAFF DjVuFolio.' >&2
            exit 73
        fi
        if [ -f "$PPD" ] && ! grep -q '^\*ModelName: "SARAFF DjVuFolio"$' "$PPD" 2>/dev/null; then
            echo 'The PPD file is not managed by SARAFF DjVuFolio.' >&2
            exit 73
        fi
        if lpstat -p "$QUEUE" >/dev/null 2>&1; then
            if ! lpstat -v "$QUEUE" 2>/dev/null | grep -F "device for $QUEUE: dvfolio:/saraff-djvufolio" >/dev/null 2>&1; then
                echo 'A print queue with this name is not managed by SARAFF DjVuFolio.' >&2
                exit 73
            fi
            lpadmin -x "$QUEUE" || exit 1
        fi
        if lpstat -p "$QUEUE" >/dev/null 2>&1; then
            echo 'The print queue is still registered in CUPS.' >&2
            exit 1
        fi
        OTHER_QUEUE="$(lpstat -v 2>/dev/null | awk '$1 == "device" && $2 == "for" && $4 == "dvfolio:/saraff-djvufolio" { sub(/:$/, "", $3); print $3; exit }')"
        if [ -n "$OTHER_QUEUE" ]; then
            exit 0
        fi
        rm -f -- "$BACKEND" "$PPD" "$CONFIG"
        rmdir /usr/share/ppd/saraff-dvfolio 2>/dev/null || true
        rmdir /etc/saraff-djvufolio 2>/dev/null || true
        """;

    public static string EscapeShellSingleQuoted(string value) {
        return value.Replace("'", "'\\''");
    }

    public static string ToQueueName(string printerName) {
        var builder = new StringBuilder();
        foreach (char character in printerName ?? "") {
            if (char.IsLetterOrDigit(character) || character is '-' or '_' or '.') {
                builder.Append(character);
            } else if (builder.Length == 0 || builder[^1] != '-') {
                builder.Append('-');
            }
        }
        string result = builder.ToString().Trim('-', '.');
        if (result.Length == 0) {
            result = "SARAFF-DjVuFolio";
        }
        return result.Length > 127 ? result.Substring(0, 127) : result;
    }

    public static string BuildBackendScript(string inboxDirectory, int userId = 0, int groupId = 0) {
        string fullInbox = Path.GetFullPath(inboxDirectory);
        if (PrintPaths.ContainsControlCharacters(fullInbox)) {
            throw new ArgumentException(
                "The print inbox path must not contain control characters.",
                nameof(inboxDirectory));
        }
        string inbox = EscapeShellSingleQuoted(fullInbox);
        string receiver = EscapeShellSingleQuoted(ReceiverScript);
        return "#!/bin/sh\n"
            + "# dvfolio-managed: 1\n"
            + InboxMarker + inbox + "\n"
            + "INBOX='" + inbox + "'\n"
            + "RUN_UID='" + userId.ToString(CultureInfo.InvariantCulture) + "'\n"
            + "RUN_GID='" + groupId.ToString(CultureInfo.InvariantCulture) + "'\n"
            + "if [ $# -eq 0 ]; then\n"
            + "    echo 'direct dvfolio \"Unknown\" \"SARAFF DjVuFolio virtual printer\"'\n"
            + "    exit 0\n"
            + "fi\n"
            + "INPUT=\"$6\"\n"
            + "if [ -n \"$INPUT\" ] && [ \"$INPUT\" != \"-\" ]; then\n"
            + "    exec < \"$INPUT\" || exit 1\n"
            + "fi\n"
            + "if [ \"$(id -u)\" = \"0\" ] && [ \"$RUN_UID\" != \"0\" ]; then\n"
            + "    if command -v setpriv >/dev/null 2>&1; then\n"
            + "        exec setpriv --reuid=\"$RUN_UID\" --regid=\"$RUN_GID\" --clear-groups -- /bin/sh -c '" + receiver + "' dvfolio-print \"$INBOX\"\n"
            + "    fi\n"
            + "    RUN_USER=\"$(id -nu \"$RUN_UID\" 2>/dev/null || true)\"\n"
            + "    if [ -n \"$RUN_USER\" ] && command -v runuser >/dev/null 2>&1; then\n"
            + "        exec runuser -u \"$RUN_USER\" -- /bin/sh -c '" + receiver + "' dvfolio-print \"$INBOX\"\n"
            + "    fi\n"
            + "    echo 'Cannot drop privileges for print delivery.' >&2\n"
            + "    exit 1\n"
            + "fi\n"
            + "exec /bin/sh -c '" + receiver + "' dvfolio-print \"$INBOX\"\n";
    }

    public static string BuildPpd() {
        return "*PPD-Adobe: \"4.3\"\n"
            + "*FormatVersion: \"4.3\"\n"
            + "*FileVersion: \"1.0\"\n"
            + "*LanguageVersion: English\n"
            + "*LanguageEncoding: ISOLatin1\n"
            + "*PCFileName: \"SARAFF.PPD\"\n"
            + "*Manufacturer: \"SARAFF\"\n"
            + "*ModelName: \"SARAFF DjVuFolio\"\n"
            + "*Product: \"(DjVuFolio)\"\n"
            + "*ShortNickName: \"SARAFF DjVuFolio\"\n"
            + "*NickName: \"SARAFF DjVu Folio Virtual Printer\"\n"
            + "*PSVersion: \"(3010.000) 0\"\n"
            + "*LanguageLevel: \"3\"\n"
            + "*ColorDevice: True\n"
            + "*DefaultColorSpace: RGB\n"
            + "*FileSystem: False\n"
            + "*Throughput: \"1\"\n"
            + "*LandscapeOrientation: Plus90\n"
            + "*TTRasterizer: Type42\n"
            + "*cupsFilter: \"application/pdf 0 -\"\n"
            + "*OpenUI *PageSize/Page Size: PickOne\n"
            + "*OrderDependency: 10 AnySetup *PageSize\n"
            + "*DefaultPageSize: A4\n"
            + "*PageSize A4/A4: \"<</PageSize[595 842]>>setpagedevice\"\n"
            + "*PageSize Letter/Letter: \"<</PageSize[612 792]>>setpagedevice\"\n"
            + "*CloseUI: *PageSize\n"
            + "*DefaultImageableArea: A4\n"
            + "*ImageableArea A4/A4: \"0 0 595 842\"\n"
            + "*ImageableArea Letter/Letter: \"0 0 612 792\"\n"
            + "*DefaultPaperDimension: A4\n"
            + "*PaperDimension A4/A4: \"595 842\"\n"
            + "*PaperDimension Letter/Letter: \"612 792\"\n"
            + "*cupsVersion: 1.0\n";
    }

    public static string BuildConfiguration(string queueName, string inboxDirectory) {
        string inbox = Path.GetFullPath(inboxDirectory);
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(inbox));
        return "queue=" + queueName + "\ninbox_b64=" + encoded + "\n";
    }

    public static bool TryReadConfiguration(
        string configPath,
        out string queueName,
        out string inboxDirectory) {

        queueName = "";
        inboxDirectory = "";
        try {
            if (!File.Exists(configPath)) {
                return false;
            }
            string? queue = null;
            string? encoded = null;
            foreach (string line in File.ReadLines(configPath)) {
                if (line.StartsWith("queue=", StringComparison.Ordinal)) {
                    queue = line.Substring("queue=".Length).Trim();
                } else if (line.StartsWith("inbox_b64=", StringComparison.Ordinal)) {
                    encoded = line.Substring("inbox_b64=".Length).Trim();
                }
            }
            if (string.IsNullOrWhiteSpace(queue) || string.IsNullOrWhiteSpace(encoded)) {
                return false;
            }
            string inbox = Encoding.UTF8.GetString(Convert.FromBase64String(encoded!));
            if (string.IsNullOrWhiteSpace(inbox)) {
                return false;
            }
            queueName = queue!;
            inboxDirectory = inbox;
            return true;
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        } catch (FormatException) {
        }
        return false;
    }

    public static string? ReadConfiguredInbox(string backendPath) {
        try {
            if (!File.Exists(backendPath)) {
                return null;
            }
            foreach (string line in File.ReadLines(backendPath)) {
                if (line.StartsWith(InboxMarker, StringComparison.Ordinal)) {
                    return line.Substring(InboxMarker.Length).Trim();
                }
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
        return null;
    }

    public static string BuildInstallScript() => InstallOperationScript;

    public static string BuildUninstallScript() => UninstallOperationScript;
}

internal sealed record LinuxVirtualPrinterLayout(
    string BackendDirectory,
    string BackendPath,
    string PpdDirectory,
    string PpdPath,
    string ConfigDirectory,
    string ConfigPath,
    string QueueName);

/// <summary>
/// Linux virtual printer backed by a CUPS backend that writes PDF jobs into the print inbox.
/// </summary>
public sealed class LinuxVirtualPrinterManager : VirtualPrinterManager {

    public override string Platform => "linux";

    public override string GetPortName(string inboxDirectory) => Path.GetFullPath(inboxDirectory);

    public override VirtualPrinterStatus GetStatus(string printerName, string inboxDirectory) {
        LinuxVirtualPrinterLayout layout = ResolveLayout(printerName);
        bool hasConfiguration = LinuxVirtualPrinterScripts.TryReadConfiguration(
            layout.ConfigPath,
            out string configuredQueue,
            out string configuredInbox);
        if (hasConfiguration && !PrintPaths.TryGetFullPath(configuredInbox, out _)) {
            hasConfiguration = false;
        }
        string? reportedInbox = hasConfiguration
            && string.Equals(configuredQueue, layout.QueueName, StringComparison.Ordinal)
                ? configuredInbox
                : null;
        if (!File.Exists(layout.BackendPath)) {
            return new VirtualPrinterStatus {
                PrinterName = printerName,
                PortName = reportedInbox,
                DriverName = "CUPS dvfolio",
            };
        }
        try {
            ProcessResult queue = ProcessRunner.Run("lpstat", new[] { "-v", layout.QueueName });
            if (queue.ExitCode != 0) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = reportedInbox,
                    DriverName = "CUPS dvfolio",
                };
            }
            if (!IsManagedQueueOutput(queue.StandardOutput)) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    PortName = null,
                    DriverName = "CUPS dvfolio",
                    Message = "A print queue with this name is not managed by SARAFF DjVuFolio.",
                };
            }
            if (!hasConfiguration
                || !string.Equals(configuredQueue, layout.QueueName, StringComparison.Ordinal)) {
                return new VirtualPrinterStatus {
                    PrinterName = printerName,
                    IsInstalled = true,
                    PortName = null,
                    DriverName = "CUPS dvfolio",
                    Message = "The configured print destination could not be read.",
                };
            }
            return new VirtualPrinterStatus {
                PrinterName = printerName,
                IsInstalled = true,
                PortName = configuredInbox,
                DriverName = "CUPS dvfolio",
            };
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            return new VirtualPrinterStatus {
                PrinterName = printerName,
                PortName = reportedInbox,
                DriverName = "CUPS dvfolio",
                Message = exception.Message,
            };
        }
    }

    public override void Install(string printerName, string inboxDirectory) {
        if (string.IsNullOrWhiteSpace(printerName)) {
            throw new ArgumentException("A printer name is required.", nameof(printerName));
        }
        LinuxVirtualPrinterLayout layout = ResolveLayout(printerName);
        string fullInbox = Path.GetFullPath(inboxDirectory);
        if (PrintPaths.ContainsControlCharacters(fullInbox)) {
            throw new ArgumentException(
                "The print inbox path must not contain control characters.",
                nameof(inboxDirectory));
        }
        PrintPaths.EnsureInboxDirectories(fullInbox);
        (int userId, int groupId) = GetCurrentIdentity();
        string backendContent = LinuxVirtualPrinterScripts.BuildBackendScript(
            fullInbox,
            userId,
            groupId);
        string ppdContent = LinuxVirtualPrinterScripts.BuildPpd();
        string configContent = LinuxVirtualPrinterScripts.BuildConfiguration(layout.QueueName, fullInbox);
        RunPrivilegedOperation(
            LinuxVirtualPrinterScripts.BuildInstallScript(),
            new[] {
                layout.QueueName,
                printerName.Trim(),
                fullInbox,
                userId.ToString(CultureInfo.InvariantCulture),
                groupId.ToString(CultureInfo.InvariantCulture),
                backendContent,
                ppdContent,
                configContent,
            },
            "Failed to install the virtual printer.");
    }

    public override void Uninstall(string printerName, string inboxDirectory) {
        LinuxVirtualPrinterLayout layout = ResolveLayout(printerName);
        RunPrivilegedOperation(
            LinuxVirtualPrinterScripts.BuildUninstallScript(),
            new[] { layout.QueueName },
            "Failed to remove the virtual printer.");
    }

    private static bool IsManagedQueueOutput(string output) {
        string marker = ": " + LinuxVirtualPrinterScripts.OwnershipDeviceUri;
        return output.Contains(marker, StringComparison.Ordinal);
    }

    private static (int UserId, int GroupId) GetCurrentIdentity() {
        return (ReadId("-u"), ReadId("-g"));
    }

    private static int ReadId(string argument) {
        ProcessResult result = ProcessRunner.Run("id", new[] { argument }, timeoutMilliseconds: 30000);
        string text = result.StandardOutput.Trim();
        if (result.ExitCode != 0
            || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < 0) {
            throw new InvalidOperationException("Unable to determine the current user identity.");
        }
        return value;
    }

    private static LinuxVirtualPrinterLayout ResolveLayout(string printerName) {
        string backendDirectory = Directory.Exists("/usr/lib/cups/backend")
            ? "/usr/lib/cups/backend"
            : Directory.Exists("/usr/libexec/cups/backend")
                ? "/usr/libexec/cups/backend"
                : "/usr/lib/cups/backend";
        string ppdDirectory = "/usr/share/ppd/saraff-dvfolio";
        string configDirectory = "/etc/saraff-djvufolio";
        return new LinuxVirtualPrinterLayout(
            backendDirectory,
            Path.Combine(backendDirectory, "dvfolio"),
            ppdDirectory,
            Path.Combine(ppdDirectory, "SARAFF.DjVuFolio.ppd"),
            configDirectory,
            Path.Combine(configDirectory, "install.conf"),
            LinuxVirtualPrinterScripts.ToQueueName(printerName));
    }

    private static void RunPrivilegedOperation(
        string script,
        IReadOnlyList<string> arguments,
        string errorMessage) {

        var shellArguments = new List<string> {
            "-c",
            script,
            "dvfolio-printer-helper",
        };
        shellArguments.AddRange(arguments);
        ProcessResult result;
        if (Environment.IsPrivilegedProcess) {
            result = ProcessRunner.Run("/bin/sh", shellArguments, timeoutMilliseconds: 300000);
        } else {
            if (!HasExecutable("pkexec")) {
                throw new InvalidOperationException(
                    errorMessage + " Run the command as root (sudo).");
            }
            var elevatedArguments = new List<string> { "/bin/sh" };
            elevatedArguments.AddRange(shellArguments);
            result = ProcessRunner.Run("pkexec", elevatedArguments, timeoutMilliseconds: 300000);
        }
        if (result.ExitCode != 0) {
            string detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardOutput
                : result.StandardError;
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(detail) ? errorMessage : errorMessage + " " + detail.Trim());
        }
    }

    private static bool HasExecutable(string name) {
        try {
            ProcessResult result = ProcessRunner.Run("/bin/sh", new[] {
                "-c", "command -v " + name + " >/dev/null 2>&1",
            });
            return result.ExitCode == 0;
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            return false;
        }
    }
}
