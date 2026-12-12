using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using FintechApp.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FintechApp.Services.WhatsApp
{
    /// <summary>
    /// What the panel is told about the WhatsApp link. Refreshed every few seconds by
    /// <see cref="WhatsAppBridgeSupervisor"/>, so the badge poll never has to wait on the bridge.
    /// </summary>
    public sealed record WhatsAppSnapshot
    {
        /// <summary>
        /// disabled | setup_problem | engine_starting | stopped | starting | qr | connecting | open |
        /// reconnecting | logged_out | error
        /// </summary>
        public string State { get; init; } = "engine_starting";
        public string Phone { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Qr { get; init; } = string.Empty;
        public string LastError { get; init; } = string.Empty;
        public string ConnectedSince { get; init; } = string.Empty;
        public string LastDisconnectAt { get; init; } = string.Empty;
        public bool HasSession { get; init; }
        public int Pending { get; init; }
        public string BridgeVersion { get; init; } = string.Empty;
        public string WaVersion { get; init; } = string.Empty;
        public DateTime UpdatedUtc { get; init; } = DateTime.UtcNow;

        public bool Connected => State == "open";
    }

    /// <summary>
    /// The one place that knows where the WhatsApp bridge lives and how to reach it.
    ///
    /// Everything is worked out at start-up with no configuration, because this product is
    /// installed by somebody non-technical for each client: the bridge folder ships beside the API
    /// (whatsapp-bridge\, with its own node.exe), the session is kept under ProgramData so an
    /// update that mirrors the API folder can never unlink the phone, and the port and key are
    /// derived per installation so two installs on one server do not take each other's session.
    /// Every value can still be overridden under "WhatsApp" in appsettings.
    /// </summary>
    public sealed class WhatsAppBridgeHost : IDisposable
    {
        public const int MaxMediaBytes = 10 * 1024 * 1024;

        private readonly HttpClient _http;
        private readonly Logger _logger = new();
        private readonly object _procLock = new();
        private readonly LinkedList<string> _stderrTail = new();
        private Process? _proc;
        private volatile WhatsAppSnapshot _snapshot;

        public bool Enabled { get; }
        public int Port { get; }
        public string DataPath { get; } = string.Empty;
        public string BridgeDir { get; } = string.Empty;
        public string NodePath { get; } = string.Empty;
        public string DeviceName { get; }
        public string DefaultCountryCode { get; }
        public int HistoryDays { get; }

        /// <summary>Plain-language reason the bridge cannot run here. Empty when it can.</summary>
        public string SetupProblem { get; } = string.Empty;

        public string MediaPath => Path.Combine(DataPath, "media");

        /// <summary>
        /// Names from the phone's address book, by WhatsApp id. They arrive (at link time) before
        /// most chats exist, so they are held here and applied when a chat is first created.
        /// </summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> ContactNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The ids in <see cref="ContactNames"/> whose name comes from the phone's address book (or
        /// is a group's subject), not from what the person calls themselves. Saved names win, as on
        /// WhatsApp.
        /// </summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, byte> SavedContacts { get; } = new(StringComparer.OrdinalIgnoreCase);

        // The address book only arrives when the phone is linked, so it is kept on disk beside the
        // session: an API restart must not turn every saved name back into a push name.
        private string ContactsFile => DataPath.Length > 0 ? Path.Combine(DataPath, "contacts.json") : string.Empty;
        private int _contactsDirty;

        public void MarkContactsDirty() => Interlocked.Exchange(ref _contactsDirty, 1);

        public void SaveContactNamesIfDirty()
        {
            if (Interlocked.Exchange(ref _contactsDirty, 0) == 0 || ContactsFile.Length == 0) return;
            try
            {
                var data = new { names = ContactNames.ToDictionary(k => k.Key, k => k.Value), saved = SavedContacts.Keys.ToList() };
                string tmp = ContactsFile + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(data));
                File.Move(tmp, ContactsFile, overwrite: true);
            }
            catch (Exception ex) { _logger.Write(ex); }
        }

        private void LoadContactNames()
        {
            if (ContactsFile.Length == 0 || !File.Exists(ContactsFile)) return;
            try
            {
                var data = JObject.Parse(File.ReadAllText(ContactsFile));
                if (data["names"] is JObject names)
                    foreach (var p in names.Properties())
                        if (p.Value.Type == JTokenType.String) ContactNames[p.Name] = p.Value.ToString();
                if (data["saved"] is JArray saved)
                    foreach (var j in saved.Values<string>())
                        if (!string.IsNullOrEmpty(j)) SavedContacts[j] = 1;
            }
            catch (Exception ex) { _logger.Write(ex); }
        }

        /// <summary>The account was unlinked: none of its names may stay behind.</summary>
        public void ForgetContactNames()
        {
            ContactNames.Clear();
            SavedContacts.Clear();
            Interlocked.Exchange(ref _contactsDirty, 0);
            try { if (ContactsFile.Length > 0 && File.Exists(ContactsFile)) File.Delete(ContactsFile); }
            catch (Exception ex) { _logger.Write(ex); }
        }

        // ------------------------------------------------------------ automatic messages

        private readonly SemaphoreSlim _spacedGate = new(1, 1);
        private DateTime _lastSpacedUtc = DateTime.MinValue;

        /// <summary>
        /// Runs automatic sends one at a time with at least <paramref name="gap"/> between them. A
        /// personal number that fires a burst of identical-looking messages gets blocked by WhatsApp.
        /// </summary>
        public async Task RunSpaced(TimeSpan gap, Func<Task> work, CancellationToken ct)
        {
            await _spacedGate.WaitAsync(ct);
            try
            {
                var wait = _lastSpacedUtc + gap - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                await work();
            }
            finally
            {
                _lastSpacedUtc = DateTime.UtcNow;
                _spacedGate.Release();
            }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Jid, DateTime At)> _onWhatsApp = new();

        /// <summary>
        /// The WhatsApp id for a number, or null when the number is not on WhatsApp. Remembered for
        /// a day, so a customer's tenth receipt does not cost another lookup.
        /// </summary>
        public async Task<string?> LookupWhatsAppJid(string phone, Func<Task<(bool Exists, string Jid, string Error)>> check)
        {
            if (_onWhatsApp.TryGetValue(phone, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromHours(24)) return hit.Jid;
            var (exists, jid, error) = await check();
            if (error.Length > 0) return phone + "@s.whatsapp.net"; // could not ask - try sending anyway
            string? result = exists ? (jid.Length > 0 ? jid : phone + "@s.whatsapp.net") : null;
            if (_onWhatsApp.Count > 50000) _onWhatsApp.Clear();
            _onWhatsApp[phone] = (result, DateTime.UtcNow);
            return result;
        }

        public WhatsAppSnapshot Snapshot
        {
            get => _snapshot;
            set
            {
                var before = _snapshot;
                _snapshot = value;
                // A link going up or down is news for the badge too.
                if (before == null || before.State != value.State) NotifyChanged();
            }
        }

        // ------------------------------------------------------------ change signal

        // Starts at the clock (milliseconds - small enough for a JavaScript number) so a restarted
        // API never hands out a version a waiting browser already holds.
        private long _version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _changeLock = new();

        /// <summary>Bumped whenever the inbox changes (message stored, chat read, unlinked, link state).</summary>
        public long Version => Interlocked.Read(ref _version);

        /// <summary>Wake every summary call that is waiting for news.</summary>
        public void NotifyChanged()
        {
            TaskCompletionSource fired;
            lock (_changeLock)
            {
                Interlocked.Increment(ref _version);
                fired = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            fired.TrySetResult();
        }

        /// <summary>
        /// Returns as soon as <see cref="Version"/> differs from <paramref name="seen"/>, or after
        /// <paramref name="max"/>. This is what lets the panel hear a message the moment it is
        /// stored instead of on its next poll.
        /// </summary>
        public async Task WaitForChange(long seen, TimeSpan max, CancellationToken ct)
        {
            Task signal;
            lock (_changeLock)
            {
                if (Interlocked.Read(ref _version) != seen) return;
                signal = _changed.Task;
            }
            try { await signal.WaitAsync(max, ct); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }

        public WhatsAppBridgeHost(IConfiguration configuration, IHostEnvironment environment)
        {
            var section = configuration.GetSection("WhatsApp");
            Enabled = section.GetValue("Enabled", true);
            DeviceName = section.GetValue("DeviceName", "Desktop") ?? "Desktop";
            DefaultCountryCode = new string((section.GetValue("DefaultCountryCode", "91") ?? "91").Where(char.IsDigit).ToArray());
            HistoryDays = Math.Clamp(section.GetValue("HistoryDays", 14), 0, 365);

            string contentRoot = environment.ContentRootPath;
            string installId = ShortHash(contentRoot.TrimEnd('\\', '/').ToLowerInvariant());

            int configuredPort = section.GetValue("Port", 0);
            Port = configuredPort > 0 ? configuredPort : 5390 + (int)(Convert.ToUInt32(installId[..4], 16) % 400);

            DataPath = ResolveDataPath(section.GetValue<string>("DataPath"), contentRoot, installId);
            BridgeDir = ResolveBridgeDir(section.GetValue<string>("BridgePath"), contentRoot);
            NodePath = ResolveNode(section.GetValue<string>("NodePath"), BridgeDir);

            if (!Enabled) SetupProblem = "WhatsApp is switched off for this installation (WhatsApp:Enabled = false).";
            else if (DataPath.Length == 0) SetupProblem = "The server has no folder it may write the WhatsApp session to. Give the site's app-pool account write access to C:\\ProgramData\\Fino.";
            else if (BridgeDir.Length == 0) SetupProblem = "The WhatsApp engine (whatsapp-bridge folder) is missing from this installation. Re-run the update package.";
            else if (NodePath.Length == 0) SetupProblem = "The WhatsApp engine's runtime (node.exe) was not found. Re-run the update package.";

            string key = string.Empty;
            if (DataPath.Length > 0)
            {
                string keyFile = Path.Combine(DataPath, "bridge.key");
                try
                {
                    if (File.Exists(keyFile)) key = File.ReadAllText(keyFile).Trim();
                    if (key.Length < 32)
                    {
                        key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                        File.WriteAllText(keyFile, key);
                    }
                }
                catch (Exception ex) { _logger.Write(ex); }
            }

            _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Port}/"), Timeout = TimeSpan.FromSeconds(90) };
            _http.DefaultRequestHeaders.Add("x-bridge-key", key);

            _snapshot = new WhatsAppSnapshot
            {
                State = !Enabled ? "disabled" : SetupProblem.Length > 0 ? "setup_problem" : "engine_starting",
                LastError = SetupProblem,
            };

            LoadContactNames();
        }

        public bool CanRun => Enabled && SetupProblem.Length == 0;

        // ------------------------------------------------------------------ bridge calls

        public sealed class BridgeResult
        {
            public bool Ok { get; init; }
            public int StatusCode { get; init; }
            public JObject? Body { get; init; }
            public string Error { get; init; } = string.Empty;
            /// <summary>The bridge did not answer at all (not running / starting).</summary>
            public bool Unreachable { get; init; }
        }

        public async Task<BridgeResult> GetAsync(string path, CancellationToken ct = default)
        {
            try
            {
                using var res = await _http.GetAsync(path.TrimStart('/'), ct);
                return await Read(res, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return new BridgeResult { Unreachable = true, Error = "The WhatsApp engine is not running yet." };
            }
        }

        public async Task<BridgeResult> PostAsync(string path, object? body, CancellationToken ct = default)
        {
            try
            {
                using var content = new StringContent(JsonConvert.SerializeObject(body ?? new { }), Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using var res = await _http.PostAsync(path.TrimStart('/'), content, ct);
                return await Read(res, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return new BridgeResult { Unreachable = true, Error = "The WhatsApp engine is not running yet." };
            }
        }

        private static async Task<BridgeResult> Read(HttpResponseMessage res, CancellationToken ct)
        {
            string text = await res.Content.ReadAsStringAsync(ct);
            JObject? body = null;
            try { body = string.IsNullOrWhiteSpace(text) ? null : JObject.Parse(text); } catch { /* not JSON */ }
            if (res.IsSuccessStatusCode) return new BridgeResult { Ok = true, StatusCode = (int)res.StatusCode, Body = body };

            string error = body?.Value<string>("error") ?? $"WhatsApp engine answered {(int)res.StatusCode}.";
            if ((int)res.StatusCode == 401)
                error = $"Another program is using the WhatsApp engine's port ({res.RequestMessage?.RequestUri?.Port}). Set WhatsApp:Port in appsettings to a free port.";
            return new BridgeResult { Ok = false, StatusCode = (int)res.StatusCode, Body = body, Error = error };
        }

        public static WhatsAppSnapshot ToSnapshot(JObject s) => new()
        {
            State = s.Value<string>("state") ?? "error",
            Phone = s["me"]?.Type == JTokenType.Object ? s["me"]!.Value<string>("phone") ?? "" : "",
            Name = s["me"]?.Type == JTokenType.Object ? s["me"]!.Value<string>("name") ?? "" : "",
            Qr = s.Value<string>("qr") ?? "",
            LastError = s.Value<string>("lastError") ?? "",
            ConnectedSince = s.Value<string>("connectedSince") ?? "",
            LastDisconnectAt = s.Value<string>("lastDisconnectAt") ?? "",
            HasSession = s.Value<bool?>("hasSession") ?? false,
            Pending = s.Value<int?>("pending") ?? 0,
            BridgeVersion = s.Value<string>("bridgeVersion") ?? "",
            WaVersion = s.Value<string>("waVersion") ?? "",
            UpdatedUtc = DateTime.UtcNow,
        };

        // ------------------------------------------------------------------ process

        public bool ProcessAlive
        {
            get
            {
                lock (_procLock)
                {
                    try { return _proc is { HasExited: false }; }
                    catch { return false; }
                }
            }
        }

        /// <summary>The bridge's last words on stderr - shown to the admin when it keeps dying.</summary>
        public string StderrTail
        {
            get { lock (_stderrTail) return string.Join("\n", _stderrTail); }
        }

        public int? LastExitCode { get; private set; }

        public bool StartProcess()
        {
            if (!CanRun) return false;
            lock (_procLock)
            {
                try
                {
                    if (_proc is { HasExited: false }) return true;
                    if (_proc != null) { LastExitCode = SafeExitCode(_proc); _proc.Dispose(); _proc = null; }

                    var psi = new ProcessStartInfo(NodePath)
                    {
                        WorkingDirectory = BridgeDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add(Path.Combine(BridgeDir, "bridge.mjs"));
                    psi.Environment["WA_PORT"] = Port.ToString();
                    psi.Environment["WA_KEY"] = _http.DefaultRequestHeaders.GetValues("x-bridge-key").FirstOrDefault() ?? "";
                    psi.Environment["WA_DATA"] = DataPath;
                    psi.Environment["WA_PARENT_PID"] = Environment.ProcessId.ToString();
                    psi.Environment["WA_DEVICE_NAME"] = DeviceName;
                    psi.Environment["WA_HISTORY_DAYS"] = HistoryDays.ToString();
                    psi.Environment["WA_MEDIA_MAX_MB"] = (MaxMediaBytes / 1024 / 1024).ToString();

                    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    p.OutputDataReceived += (_, _) => { };
                    p.ErrorDataReceived += (_, e) =>
                    {
                        if (string.IsNullOrWhiteSpace(e.Data)) return;
                        lock (_stderrTail)
                        {
                            _stderrTail.AddLast(e.Data.Length > 400 ? e.Data[..400] : e.Data);
                            while (_stderrTail.Count > 15) _stderrTail.RemoveFirst();
                        }
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    _proc = p;
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Write(ex);
                    lock (_stderrTail) { _stderrTail.AddLast("Could not start the WhatsApp engine: " + ex.Message); }
                    return false;
                }
            }
        }

        public void StopProcess()
        {
            lock (_procLock)
            {
                try
                {
                    if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true);
                }
                catch { /* already gone */ }
                _proc?.Dispose();
                _proc = null;
            }
        }

        private static int? SafeExitCode(Process p)
        {
            try { return p.HasExited ? p.ExitCode : null; } catch { return null; }
        }

        public void Dispose()
        {
            StopProcess();
            _http.Dispose();
        }

        // ------------------------------------------------------------------ resolution

        private static string ShortHash(string value) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12].ToLowerInvariant();

        private static string ResolveDataPath(string? configured, string contentRoot, string installId)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configured))
                candidates.Add(Path.IsPathRooted(configured) ? configured : Path.Combine(contentRoot, configured));
            // Outside the site folder on purpose: deploys mirror that folder, and wiping the session
            // would make the admin scan the QR code again after every update.
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Fino", "whatsapp", installId));
            candidates.Add(Path.Combine(contentRoot, "App_Data", "whatsapp"));

            foreach (string dir in candidates)
            {
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "media"));
                    string probe = Path.Combine(dir, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return dir;
                }
                catch { /* try the next one */ }
            }
            return string.Empty;
        }

        private static bool IsBridgeDir(string dir) =>
            File.Exists(Path.Combine(dir, "bridge.mjs")) && Directory.Exists(Path.Combine(dir, "node_modules"));

        private static string ResolveBridgeDir(string? configured, string contentRoot)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
            candidates.Add(Path.Combine(contentRoot, "whatsapp-bridge"));
            // Running from source (dotnet run in Fino_API): the bridge is a sibling project.
            candidates.Add(Path.GetFullPath(Path.Combine(contentRoot, "..", "Fino_WhatsAppBridge")));
            return candidates.FirstOrDefault(IsBridgeDir) ?? string.Empty;
        }

        private static string ResolveNode(string? configured, string bridgeDir)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
            if (bridgeDir.Length > 0)
            {
                candidates.Add(Path.Combine(bridgeDir, "node", "node.exe"));
                candidates.Add(Path.Combine(bridgeDir, "node.exe"));
            }
            string exe = OperatingSystem.IsWindows() ? "node.exe" : "node";
            foreach (string p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { candidates.Add(Path.Combine(p.Trim('"'), exe)); } catch { /* malformed PATH entry */ }
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"));
            return candidates.FirstOrDefault(File.Exists) ?? string.Empty;
        }
    }
}
