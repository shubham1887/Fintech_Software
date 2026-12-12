using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using Newtonsoft.Json.Linq;

namespace FintechApp.Services.WhatsApp
{
    /// <summary>
    /// Keeps the WhatsApp bridge alive and empties its journal into SQL - the "24x7" half of the
    /// feature.
    ///
    ///  - Every two seconds it asks the bridge for its status (that is what the panel's badge and
    ///    connection dot show; the badge poll itself never touches the bridge).
    ///  - If the bridge does not answer it starts it, backing off when it keeps dying, and keeps
    ///    the bridge's last stderr lines so the admin is told WHY rather than "not connected".
    ///  - Whenever the bridge holds events it pulls them, stores them, and only then acknowledges
    ///    them - so a message is never dropped between the two processes, even across a crash.
    /// </summary>
    public sealed class WhatsAppBridgeSupervisor : BackgroundService
    {
        private static readonly TimeSpan[] Backoff =
        {
            TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60),
        };

        private readonly WhatsAppBridgeHost _host;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WhatsAppBridgeSupervisor> _log;
        private readonly Logger _fileLogger = new();
        private string _lastStoreError = string.Empty;
        private bool _purgedWhileUnlinked;

        public WhatsAppBridgeSupervisor(WhatsAppBridgeHost host, IServiceScopeFactory scopeFactory, ILogger<WhatsAppBridgeSupervisor> log)
        {
            _host = host;
            _scopeFactory = scopeFactory;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_host.CanRun)
            {
                _log.LogInformation("WhatsApp bridge not started: {Reason}", _host.SetupProblem);
                return;
            }

            _log.LogInformation("WhatsApp bridge supervisor started (port {Port}, data {Data}).", _host.Port, _host.DataPath);
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); } catch (OperationCanceledException) { return; }

            int starts = 0;
            DateTime nextStartAllowed = DateTime.MinValue;
            DateTime upSince = DateTime.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                TimeSpan wait = TimeSpan.FromSeconds(2);
                try
                {
                    var status = await _host.GetAsync("status", stoppingToken);

                    if (status.Unreachable)
                    {
                        upSince = DateTime.MinValue;
                        if (!_host.ProcessAlive && DateTime.UtcNow >= nextStartAllowed)
                        {
                            _host.StartProcess();
                            nextStartAllowed = DateTime.UtcNow + Backoff[Math.Min(starts, Backoff.Length - 1)];
                            starts++;
                        }
                        string why = starts > 2 && _host.StderrTail.Length > 0
                            ? "The WhatsApp engine keeps stopping: " + _host.StderrTail
                            : "Starting the WhatsApp engine…";
                        _host.Snapshot = _host.Snapshot with { State = "engine_starting", Qr = "", LastError = why, UpdatedUtc = DateTime.UtcNow };
                    }
                    else if (!status.Ok || status.Body == null)
                    {
                        _host.Snapshot = _host.Snapshot with { State = "error", Qr = "", LastError = status.Error, UpdatedUtc = DateTime.UtcNow };
                        wait = TimeSpan.FromSeconds(5);
                    }
                    else
                    {
                        if (upSince == DateTime.MinValue) upSince = DateTime.UtcNow;
                        // Only forgive past crashes once it has stayed up for a minute.
                        if (DateTime.UtcNow - upSince > TimeSpan.FromMinutes(1)) starts = 0;

                        var snap = WhatsAppBridgeHost.ToSnapshot(status.Body);
                        if (_lastStoreError.Length > 0 && snap.LastError.Length == 0)
                            snap = snap with { LastError = "Messages are arriving but cannot be saved: " + _lastStoreError };
                        _host.Snapshot = snap;

                        if (snap.Pending > 0)
                        {
                            bool more = await Drain(stoppingToken);
                            wait = more ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(1);
                        }
                        else
                        {
                            await EnforceUnlinkedIsEmpty(snap, stoppingToken);
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _log.LogError(ex, "WhatsApp supervisor loop failed.");
                    _fileLogger.Write(ex);
                    wait = TimeSpan.FromSeconds(5);
                }

                try { await Task.Delay(wait, stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>
        /// The standing rule behind logout: no linked account, no stored chats. Catches every way
        /// of becoming unlinked that produced no event this process saw - a logout made before
        /// this build, a session folder that was deleted, a different number about to be linked.
        /// Only once the journal is empty, so nothing still queued is lost or re-created after.
        /// </summary>
        private async Task EnforceUnlinkedIsEmpty(WhatsAppSnapshot snap, CancellationToken ct)
        {
            bool unlinked = snap.State == "logged_out" || (snap.State == "stopped" && !snap.HasSession);
            if (!unlinked) { _purgedWhileUnlinked = false; return; }
            if (_purgedWhileUnlinked) return;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var inbox = scope.ServiceProvider.GetRequiredService<IWhatsAppInboxService>();
                int removed = await inbox.PurgeAll(ct);
                if (removed > 0) _log.LogInformation("WhatsApp is not linked: removed {Rows} stored chat/message rows.", removed);
                _purgedWhileUnlinked = true;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not clear WhatsApp chats after unlink.");
                _fileLogger.Write(ex);
            }
        }

        /// <summary>Store one batch of bridge events; acknowledge only what was saved. True when more are waiting.</summary>
        private async Task<bool> Drain(CancellationToken ct)
        {
            var res = await _host.GetAsync("events?limit=200", ct);
            if (!res.Ok || res.Body?["events"] is not JArray events || events.Count == 0) return false;

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var inbox = scope.ServiceProvider.GetRequiredService<IWhatsAppInboxService>();
                await inbox.ApplyBridgeEvents(events, ct);
                _lastStoreError = string.Empty;
                _purgedWhileUnlinked = false; // something was stored - re-check the unlinked rule
                _host.NotifyChanged();        // wake the panels waiting on the summary
            }
            catch (Exception ex)
            {
                string msg = ex.GetBaseException().Message;
                if (msg != _lastStoreError)
                {
                    _log.LogError(ex, "Could not store WhatsApp events.");
                    _fileLogger.Write(ex);
                }
                _lastStoreError = msg;
                return false; // not acknowledged - the bridge keeps them until the database is back
            }

            long upTo = events.Max(e => e.Value<long?>("seq") ?? 0);
            await _host.PostAsync("ack", new { upTo }, ct);
            int pending = res.Body.Value<int?>("pending") ?? 0;
            return pending > events.Count;
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await base.StopAsync(cancellationToken);
            // Free node.exe right away so an update can overwrite it. Nothing is lost: the session
            // and any unread journal are on disk, and the next start picks both up.
            _host.StopProcess();
        }
    }
}
