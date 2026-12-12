using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Requests;
using FintechApp.Responses.WorkQueue;
using FintechApp.StaticModels;

namespace FintechApp.Services
{
    /// <summary>
    /// The counts behind the strip that sits on every screen: pending recharges, fund requests
    /// waiting on me, complaints, tickets, unread alerts.
    ///
    /// Every one of these already had a screen - and an operator who only found out there was
    /// work waiting by opening that screen and looking. The point of this service is that the
    /// answer arrives without being asked for.
    ///
    /// Two rules hold for every queue below:
    ///
    ///  1. Role decides which queues exist. A retailer has no "pending recharge" desk to work,
    ///     so they are not given a chip that would only ever read zero. The list the caller gets
    ///     back IS the list they may see - the client does no filtering of its own.
    ///
    ///  2. The count is scoped to the caller. Fund requests count the ones addressed to *me*;
    ///     complaints and tickets count mine unless I am the one who works the queue. A count a
    ///     user cannot act on is worse than no count.
    ///
    /// Adding a queue is one entry in <see cref="GetCounts"/> plus one icon on the client.
    /// </summary>
    public class WorkQueueService : IWorkQueueService
    {
        private readonly ITransactionMasterRepository _txnRepo;
        private readonly IFundTransactionRepository _fundRepo;
        private readonly IComplaintMasterRepository _complaintRepo;
        private readonly ITicketMasterRepository _ticketRepo;
        private readonly IAppNotificationService _notifications;
        private readonly IServiceRepository _serviceRepo;
        private readonly IMenuService _menu;
        private readonly Logger _logger = new();

        public WorkQueueService(
            ITransactionMasterRepository txnRepo,
            IFundTransactionRepository fundRepo,
            IComplaintMasterRepository complaintRepo,
            ITicketMasterRepository ticketRepo,
            IAppNotificationService notifications,
            IServiceRepository serviceRepo,
            IMenuService menu)
        {
            _serviceRepo = serviceRepo;
            _menu = menu;
            _txnRepo = txnRepo;
            _fundRepo = fundRepo;
            _complaintRepo = complaintRepo;
            _ticketRepo = ticketRepo;
            _notifications = notifications;
        }

        /// <summary>Admin and support work the platform's queues; everyone else works their own.</summary>
        private static bool RunsTheQueue(int userTypeId) =>
            userTypeId == UserTypeCode.Admin || userTypeId == UserTypeCode.SupportUser;

        /// <summary>
        /// Every chip is a link, so a chip may only be sent to a role whose menu actually contains
        /// the screen behind it (MenuService is the source of truth for that). A count that opens
        /// a permission error is worse than no count at all — these two lists mirror the "Fund"
        /// group's own role gates and must be changed together with it.
        /// </summary>
        private static readonly int[] FundQueueRoles =
            { UserTypeCode.Admin, UserTypeCode.SuperDistributor, UserTypeCode.Distributor,
              UserTypeCode.SDFOS, UserTypeCode.DFOS };

        private static readonly int[] FundRaiserRoles = { UserTypeCode.Retailer };

        private static bool CanOpen(int userTypeId, int[] roles) => Array.IndexOf(roles, userTypeId) >= 0;

        /// <summary>A ticket nobody has finished with. Matches the Tickets screen's own reading.</summary>
        private static bool TicketIsOpen(string? status)
        {
            string s = (status ?? string.Empty).Trim();
            return !s.EqualsIgnoreCase("Resolved") && !s.EqualsIgnoreCase("Closed");
        }

        public async Task<WorkQueueResponse> GetCounts(KeyDataModel caller)
        {
            var queues = new List<WorkQueueCount>();

            // A retailer gets no strip at all. Their pending recharges, complaints, tickets, alerts
            // and fund requests each have a screen and a report of their own, and on a counter
            // PC the row of chips under the header read as clutter, not as work to do. Empty
            // queues make the client draw nothing (WorkQueueStrip renders null on an empty list).
            if (caller.UserTypeID == UserTypeCode.Retailer)
                return new WorkQueueResponse { Queues = queues, Total = 0 };

            bool runsQueue = RunsTheQueue(caller.UserTypeID);

            // ---------------------------------------------------------- transactions
            queues.AddRange(await PendingTransactionQueues(caller, runsQueue));

            // ----------------------------------------------------------------- fund
            // Two different questions, and which one a role cares about depends on which side of
            // the request they are on:
            //
            //   an approver asks  "what is waiting for MY decision?"   (RequestToID = me)
            //   a raiser asks     "has MY request been decided yet?"   (ReceiverID  = me)
            //
            // Showing an approver's count to a retailer would be a permanent zero; showing the
            // raiser's count to an approver would bury the one number they can act on.
            if (CanOpen(caller.UserTypeID, FundQueueRoles))
            {
                queues.Add(new WorkQueueCount
                {
                    Key = "fund-request",
                    Label = "Fund requests waiting",
                    Count = await Safe(() => _fundRepo.GetPendingRequestCount(caller.UserID)),
                    Url = "/Fund",
                    Tone = "warning",
                });
            }
            else if (CanOpen(caller.UserTypeID, FundRaiserRoles))
            {
                queues.Add(new WorkQueueCount
                {
                    Key = "my-fund-request",
                    Label = "My fund requests pending",
                    Count = await MyPendingFundRequests(caller.UserID),
                    // The same queue screen: Fund/SelectRequestByFilter returns requests raised TO
                    // the caller AND requests they raised, so a retailer lands on their own list.
                    Url = "/Fund",
                    Tone = "warning",
                });
            }

            // The reverse-request REPORT is an admin screen and nobody else's menu carries it.
            if (caller.UserTypeID == UserTypeCode.Admin)
            {
                queues.Add(new WorkQueueCount
                {
                    Key = "fund-reverse-request",
                    Label = "Reverse requests waiting",
                    Count = await Safe(() => _fundRepo.GetPendingReverseRequestCount(caller.UserID)),
                    Url = "/FundReverseRequestReport",
                    Tone = "warning",
                });
            }

            // ------------------------------------------------------------ complaints
            queues.Add(new WorkQueueCount
            {
                Key = "complaint",
                Label = runsQueue ? "Open complaints" : "My open complaints",
                Count = await ComplaintCount(caller, runsQueue),
                Url = "/Complaints",
                Tone = "warning",
            });

            // --------------------------------------------------------------- tickets
            queues.Add(new WorkQueueCount
            {
                Key = "ticket",
                Label = runsQueue ? "Open tickets" : "My open tickets",
                Count = await TicketCount(caller, runsQueue),
                Url = "/TicketReport",
                Tone = "info",
            });

            // ---------------------------------------------------------------- alerts
            // The bell already carries this number, but the strip is the one place an operator
            // looks for "is anything waiting", so it belongs in the same row.
            queues.Add(new WorkQueueCount
            {
                Key = "unread-alert",
                Label = "Unread notifications",
                Count = await Safe(() => _notifications.GetUnreadCount(caller.UserID)),
                Url = "/Notifications",
                Tone = "info",
            });

            return new WorkQueueResponse
            {
                Queues = queues,
                Total = queues.Sum(q => q.Count),
            };
        }

        /// <summary>
        /// One chip per service kind (Recharge, Bill Payment, DMT, Payout, AEPS, ...) that has a
        /// transaction still awaiting a final status. Nothing here names a service: the kinds come
        /// from <see cref="ServiceKinds"/> over the admin's own ServiceMaster rows, so a service
        /// created tomorrow is counted with no code change.
        ///
        /// Every kind the install actually sells (an active, displayed service) always gets its chip,
        /// at zero too: operators read the strip as "recharge 0, DMT 0, bill 0" and a chip that only
        /// appears when something is stuck looked like the platform was not counting that service at
        /// all. "Other" stays hidden at zero - it is a catch-all, not a service anyone sells.
        ///
        /// Admin/support see the whole platform and land on the workbench that settles it. Every
        /// other role sees only their own transactions and lands on that kind's report - and only
        /// if their menu actually carries it, because every chip is a link.
        /// </summary>
        private async Task<List<WorkQueueCount>> PendingTransactionQueues(KeyDataModel caller, bool runsQueue)
        {
            var result = new List<WorkQueueCount>();
            try
            {
                var counts = await _txnRepo.GetPendingCountsByService(runsQueue ? 0 : caller.UserID);
                var services = (await _serviceRepo.GetAllServices()).Where(s => !s.IsDelete).ToList();
                HashSet<string>? menuUrls = null; // read once, only for a non-admin caller

                // Each service is counted under exactly ONE kind - the first it matches. Keyword
                // matching lets a name hit two ("Postpaid Bill Payment" is both recharge and bill),
                // and counting it twice would invent pending work. A service that matches no kind
                // (a KYC verification, a payment gateway) is still pending money, so it is kept
                // under "Other" rather than silently dropped.
                const string Other = "OTHER";
                string KindFor(ServiceMaster s) =>
                    ServiceKinds.All.FirstOrDefault(k => k != ServiceKinds.None && ServiceKinds.Matches(s, k))
                    ?? (string.IsNullOrWhiteSpace(s.ReportKind) ? Other : ServiceKinds.None);
                var byKind = services.GroupBy(KindFor).ToDictionary(g => g.Key, g => g.ToList());

                foreach (string kind in ServiceKinds.All.Append(Other))
                {
                    if (kind == ServiceKinds.None || !byKind.TryGetValue(kind, out var kindServices)) continue;
                    int count = kindServices.Sum(s => counts.TryGetValue(s.ServiceID, out int c) ? c : 0);
                    bool sold = kind != Other && kindServices.Any(s => s.IsActive && s.IsDisplay);
                    if (count == 0 && !sold) continue;

                    string? url;
                    if (runsQueue)
                    {
                        url = kind == ServiceKinds.Recharge ? "/Pending"
                            : kind == ServiceKinds.DMT ? "/PendingDmt"
                            : "/PendingQueues";
                    }
                    else if (kind == Other)
                    {
                        continue; // no report screen of its own to send a downline user to
                    }
                    else
                    {
                        menuUrls ??= Flatten(await _menu.GetMenu(caller.UserTypeID, caller.UserID));
                        url = MenuService.UrlsForService(kind).FirstOrDefault(u => menuUrls.Contains(u.ToLowerInvariant()));
                        if (url == null) continue;
                    }

                    string label = KindLabel(kind, kindServices);
                    result.Add(new WorkQueueCount
                    {
                        // Recharge/DMT keep their old keys so a remembered strip order still applies.
                        Key = $"pending-{kind.ToLowerInvariant()}",
                        Label = runsQueue ? $"Pending {label}" : $"My pending {label}",
                        Count = count,
                        Url = url,
                        Tone = "danger",
                    });
                }
            }
            catch (Exception ex) { _logger.Write(ex); }
            return result;
        }

        private static string KindLabel(string kind, List<ServiceMaster> kindServices)
        {
            // One service behind the kind → its own name is the word the operator uses.
            if (kindServices.Count == 1 && !string.IsNullOrWhiteSpace(kindServices[0].Name))
                return kindServices[0].Name;
            return kind switch
            {
                ServiceKinds.Recharge => "Recharge",
                ServiceKinds.DMT => "Money Transfer",
                ServiceKinds.BBPS => "Bill Payment",
                ServiceKinds.Payout => "Payout",
                ServiceKinds.AEPS => "AEPS",
                ServiceKinds.MicroATM => "Micro ATM",
                ServiceKinds.CashDeposit => "Cash Deposit",
                "OTHER" => "Other services",
                _ => kind,
            };
        }

        private static HashSet<string> Flatten(List<Responses.Menu.MenuItem> items)
        {
            var set = new HashSet<string>();
            void Walk(IEnumerable<Responses.Menu.MenuItem> nodes)
            {
                foreach (var n in nodes)
                {
                    if (!string.IsNullOrWhiteSpace(n.Url)) set.Add(n.Url.Trim().ToLowerInvariant());
                    if (n.Children != null) Walk(n.Children);
                }
            }
            Walk(items);
            return set;
        }

        /// <summary>
        /// Fund-load requests this user raised that nobody has decided yet. The raiser is the
        /// RECEIVER of the money (see FundService.RequestInsert), which is why this is not the
        /// same query as the approver's count.
        /// </summary>
        private Task<int> MyPendingFundRequests(int userId) =>
            Safe(() => _fundRepo.GetPendingRaisedCount(userId, FundStatusProcess,
                FundTypeTransferRequest, FundTypeReverseRequest));

        // Spellings owned by FundService; repeated here rather than made public, so this read-only
        // counter cannot become a reason to change how the fund module writes them.
        private const string FundStatusProcess = "PROCESS";
        private const string FundTypeTransferRequest = "TRANSFER_REQUEST";
        private const string FundTypeReverseRequest = "REVERSE_REQUEST";

        private Task<int> ComplaintCount(KeyDataModel caller, bool runsQueue) =>
            Safe(async () =>
            {
                var rows = runsQueue
                    ? await _complaintRepo.GetAll()
                    : await _complaintRepo.GetByUserID(caller.UserID);
                return rows.Count(c => !c.IsDeleted && ComplaintStatus.IsOpen(c.ComplaintStatus));
            });

        private Task<int> TicketCount(KeyDataModel caller, bool runsQueue) =>
            Safe(async () =>
            {
                var all = await _ticketRepo.GetAllTicketMasters();
                return all.Count(t => !t.IsDelete && !t.IsDeleted
                    && TicketIsOpen(t.Status)
                    && (runsQueue || t.UserID == caller.UserID));
            });

        /// <summary>
        /// A queue that cannot be counted contributes zero, not an exception. This strip renders on
        /// EVERY screen - one broken repository must never be able to blank the whole console.
        /// </summary>
        private async Task<int> Safe(Func<Task<int>> read)
        {
            try { return await read(); }
            catch (Exception ex) { _logger.Write(ex); return 0; }
        }
    }
}
