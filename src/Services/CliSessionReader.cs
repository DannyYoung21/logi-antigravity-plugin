namespace Loupedeck.AntigravityControllerPlugin.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Runtime.Versioning;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Loupedeck.AntigravityControllerPlugin.Models;

    // Sessions of the Antigravity CLI (agy), macOS only. The CLI hands its state to a status line command
    // (https://antigravity.google/docs/cli/statusline); the script provided here writes it to one file per
    // running CLI, which this class reads. The user adds the script to the CLI's settings once (see README);
    // the plugin never changes those settings itself and does not talk to the CLI in any other way.
    public class CliSessionReader
    {
        private static readonly TimeSpan ScriptCheckInterval = TimeSpan.FromSeconds(30);

        private readonly String _cliDir;
        private readonly String _scriptPath;
        private readonly String _sessionsDir;
        private readonly TimeSpan _keepFor;
        private readonly Dictionary<String, CachedFile> _files = new(StringComparer.Ordinal);

        private DateTime _lastScriptCheck = DateTime.MinValue;

        // Limits as last reported by a running CLI; null until one did
        public QuotaSummary Quota { get; private set; }

        private sealed class CachedFile
        {
            public DateTime WriteTime;
            public Int32 Pid;
            public AntigravitySession Session;
            public QuotaSummary Quota;
        }

        public CliSessionReader(String geminiDir, TimeSpan keepFor)
        {
            this._cliDir = Path.Combine(geminiDir, "antigravity-cli");
            this._scriptPath = Path.Combine(this._cliDir, "mx-keypad", "statusline.sh");
            this._sessionsDir = Path.Combine(this._cliDir, "mx-keypad", "sessions");
            this._keepFor = keepFor;
        }

        // One session per project: the one waiting for you, else a running CLI, else the most recent one.
        // Sessions of ended CLIs turn Idle and disappear after a while.
        public List<AntigravitySession> Read(DateTime nowUtc)
        {
            if (OperatingSystem.IsWindows() || !Directory.Exists(this._cliDir))
            {
                return new List<AntigravitySession>();
            }

            this.ProvideScript(nowUtc);
            if (!Directory.Exists(this._sessionsDir))
            {
                return new List<AntigravitySession>();
            }

            var found = new List<(AntigravitySession Session, Boolean Alive)>();
            var present = new HashSet<String>(StringComparer.Ordinal);
            CachedFile newestQuota = null;

            foreach (var path in Directory.GetFiles(this._sessionsDir))
            {
                try
                {
                    var writeTime = File.GetLastWriteTimeUtc(path);
                    var isSession = path.EndsWith(".json", StringComparison.Ordinal);
                    if (!isSession)
                    {
                        // Left behind when the CLI ended the script while it was writing
                        if (nowUtc - writeTime > TimeSpan.FromMinutes(1)) File.Delete(path);
                        continue;
                    }

                    if (!this._files.TryGetValue(path, out var file) || file.WriteTime != writeTime)
                    {
                        file = Parse(File.ReadAllText(path), writeTime);
                        this._files[path] = file;
                    }

                    var alive = file.Pid > 0 && IsAlive(file.Pid, writeTime);
                    if (!alive && nowUtc - writeTime > this._keepFor)
                    {
                        File.Delete(path);
                        continue;
                    }

                    present.Add(path);
                    if (file.Session == null)
                    {
                        continue;
                    }

                    // A fresh copy: the scanner adjusts the sessions it gets
                    found.Add((Copy(file.Session, alive), alive));
                    if (alive && file.Quota != null && (newestQuota == null || file.WriteTime > newestQuota.WriteTime))
                    {
                        newestQuota = file;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Just being replaced; read again at the next scan
                    present.Add(path);
                }
            }

            foreach (var gone in this._files.Keys.Where(k => !present.Contains(k)).ToList())
            {
                this._files.Remove(gone);
            }
            this.Quota = newestQuota?.Quota ?? this.Quota;

            return found
                .OrderByDescending(f => f.Session.IsWaitingForUser)
                .ThenByDescending(f => f.Alive)
                .ThenByDescending(f => f.Session.LastUpdated)
                .Select(f => f.Session)
                .DistinctBy(s => s.SlotKey, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // The process has to be older than the file, otherwise its id was reused by another program
        private static Boolean IsAlive(Int32 pid, DateTime writeTimeUtc)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return process.StartTime.ToUniversalTime() <= writeTimeUtc.AddSeconds(2);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        private static AntigravitySession Copy(AntigravitySession s, Boolean alive) => new()
        {
            Id = s.Id,
            DisplayName = s.DisplayName,
            Host = s.Host,
            WorkspaceUri = s.WorkspaceUri,
            LastUpdated = s.LastUpdated,
            State = alive ? s.State : AgentSessionState.Idle,
            TerminalBundleId = s.TerminalBundleId,
            InputTokens = s.InputTokens,
            OutputTokens = s.OutputTokens,
            CacheReadTokens = s.CacheReadTokens,
            ContextUsedTokens = s.ContextUsedTokens,
            ContextMaxTokens = s.ContextMaxTokens,
            ModelGroup = s.ModelGroup
        };

        // ---------------------------------------------------------------- Status line data

        // First line: "<pid> <bundle id of the terminal>", then the JSON as the CLI passed it (without the email address)
        private static CachedFile Parse(String text, DateTime writeTime)
        {
            var file = new CachedFile { WriteTime = writeTime };
            var lineEnd = text.IndexOf('\n');
            var header = Regex.Match(lineEnd < 0 ? text : text.Substring(0, lineEnd), @"^(\d+) ([A-Za-z0-9.\-]*)$");
            if (!header.Success || !Int32.TryParse(header.Groups[1].Value, out var pid))
            {
                return file;
            }

            try
            {
                using var doc = JsonDocument.Parse(text.Substring(lineEnd + 1));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    file.Pid = pid;
                    file.Session = BuildSession(doc.RootElement, pid, header.Groups[2].Value, writeTime);
                    file.Quota = ParseQuota(doc.RootElement, writeTime);
                }
            }
            catch (JsonException ex)
            {
                PluginLog.Warning($"[CLI] Status line data could not be read: {ex.Message}");
            }
            return file;
        }

        private static AntigravitySession BuildSession(JsonElement root, Int32 pid, String terminal, DateTime writeTime)
        {
            var workspace = Get(root, "workspace");
            var folder = new[] { GetString(workspace, "project_dir"), GetString(workspace, "current_dir"), GetString(root, "cwd") }
                .FirstOrDefault(p => p.Length > 0) ?? "";
            var name = Path.GetFileName(folder.TrimEnd('/'));
            if (name.Length == 0) name = GetString(root, "conversation_title");
            if (name.Length == 0) name = "New Chat";

            var id = GetString(root, "conversation_id");
            var context = Get(root, "context_window");
            var usage = Get(context, "current_usage");
            var size = (Int64)GetNumber(context, "context_window_size");

            return new AntigravitySession
            {
                Id = id.Length > 0 ? id : $"cli-{pid}",
                DisplayName = "CLI: " + (name.Length > 40 ? name.Substring(0, 40) : name), // in front, long names are cut at the end
                Host = AntigravityHost.Cli,
                WorkspaceUri = folder,
                LastUpdated = writeTime,
                State = ReadState(root, usage.ValueKind == JsonValueKind.Object),
                TerminalBundleId = terminal,
                InputTokens = (Int64)GetNumber(usage, "input_tokens"),
                OutputTokens = (Int64)GetNumber(usage, "output_tokens"),
                CacheReadTokens = (Int64)GetNumber(usage, "cache_read_input_tokens"),
                ContextUsedTokens = (Int64)(GetNumber(context, "used_percentage") / 100.0 * size),
                ContextMaxTokens = size,
                ModelGroup = ReadModelGroup(Get(root, "model"))
            };
        }

        private static AgentSessionState ReadState(JsonElement root, Boolean hasAnswered)
        {
            if (Get(root, "tool_confirmation_pending").ValueKind == JsonValueKind.True)
            {
                return AgentSessionState.Permission;
            }
            return GetString(root, "agent_state") switch
            {
                "working" or "tool_use" or "thinking" or "reviewing" => AgentSessionState.Thinking,
                "error" => AgentSessionState.Error,
                "idle" when hasAnswered => AgentSessionState.Complete,
                _ => AgentSessionState.Idle
            };
        }

        private static QuotaGroup ReadModelGroup(JsonElement model)
        {
            var id = GetString(model, "id");
            return id.Contains("claude", StringComparison.OrdinalIgnoreCase) || id.Contains("gpt", StringComparison.OrdinalIgnoreCase)
                ? QuotaGroup.ThirdParty
                : QuotaGroup.Gemini;
        }

        // Buckets as in the app: "gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly"
        private static QuotaSummary ParseQuota(JsonElement root, DateTime writeTime)
        {
            var buckets = Get(root, "quota");
            if (buckets.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var quota = new QuotaSummary();
            foreach (var bucket in buckets.EnumerateObject())
            {
                var remaining = Get(bucket.Value, "remaining_fraction");
                var (group, window) = bucket.Name switch
                {
                    "gemini-5h" => (quota.Gemini, quota.Gemini.FiveHour),
                    "gemini-weekly" => (quota.Gemini, quota.Gemini.Weekly),
                    "3p-5h" => (quota.ThirdParty, quota.ThirdParty.FiveHour),
                    "3p-weekly" => (quota.ThirdParty, quota.ThirdParty.Weekly),
                    _ => (null, null)
                };
                if (group == null || remaining.ValueKind != JsonValueKind.Number || Get(bucket.Value, "disabled").ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                window.Available = true;
                window.UsedPercent = Math.Clamp(Math.Round((1.0 - remaining.GetDouble()) * 100.0, 1), 0.0, 100.0);
                if (DateTime.TryParse(GetString(bucket.Value, "reset_time"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var reset) && reset > DateTime.UnixEpoch)
                {
                    window.ResetTimeUtc = reset;
                }
                quota.IsLive = true;
            }
            return quota.IsLive ? quota : null;
        }

        private static JsonElement Get(JsonElement parent, String name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

        private static String GetString(JsonElement parent, String name)
        {
            var value = Get(parent, name);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : "";
        }

        private static Double GetNumber(JsonElement parent, String name)
        {
            var value = Get(parent, name);
            return value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0.0;
        }

        // ---------------------------------------------------------------- Script

        // Puts the script next to the CLI's own data (only if the CLI is installed) and keeps it up to date
        [UnsupportedOSPlatform("windows")]
        private void ProvideScript(DateTime nowUtc)
        {
            if (nowUtc - this._lastScriptCheck < ScriptCheckInterval)
            {
                return;
            }
            this._lastScriptCheck = nowUtc;

            try
            {
                if (File.Exists(this._scriptPath) && File.ReadAllText(this._scriptPath) == Script)
                {
                    return;
                }
                const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(Path.GetDirectoryName(this._scriptPath), ownerOnly);

                // Replaced in one step, a running CLI may be starting it right now
                var temp = this._scriptPath + ".new";
                File.WriteAllText(temp, Script);
                File.SetUnixFileMode(temp, ownerOnly);
                File.Move(temp, this._scriptPath, overwrite: true);
                PluginLog.Info($"[CLI] Status line script written to {this._scriptPath}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                PluginLog.Warning($"[CLI] Status line script could not be written: {ex.Message}");
            }
        }

        private const String Script = """"
            #!/bin/sh
            # Antigravity Controller (Logitech MX Creative Keypad): shows Antigravity CLI sessions on the keypad.
            # Saves the state the CLI passes to its status line, for this user only and without the email address.
            # Prints nothing. To keep your own status line, pass its command as an argument; it gets the same input.
            umask 077
            dir="$HOME/.gemini/antigravity-cli/mx-keypad/sessions"
            file="$dir/$PPID.json"
            state=$(cat)
            mkdir -p "$dir" && {
              printf '%s %s\n' "$PPID" "$(printf '%s' "$__CFBundleIdentifier" | tr -cd 'A-Za-z0-9.-')"
              printf '%s' "$state" | sed 's/"email"[[:space:]]*:[[:space:]]*"[^"]*"/"email":""/g'
            } > "$file.$$" && mv -f "$file.$$" "$file"
            if [ -n "$1" ]; then
              printf '%s' "$state" | sh -c "$1"
            fi
            exit 0

            """";
    }
}
