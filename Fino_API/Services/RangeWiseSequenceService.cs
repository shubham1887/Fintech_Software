using FintechApp.Entities;
using FintechApp.Interfaces.Providers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Messages;
using FintechApp.Providers;
using FintechApp.Requests.RangeWiseSequence;
using FintechApp.Responses.RangeWiseSequence;
using FintechApp.StaticModels;

namespace FintechApp.Services
{
    public class RangeWiseSequenceService : IRangeWiseSequenceService
    {
        private readonly IRangeWiseSequenceRepository _repository;
        private readonly IProviderMasterRepository _providers;
        private readonly IOperatorRepository _operators;
        private readonly IServiceRepository _services;
        private readonly IBankTransferProviderClient _bankTransfer;

        public RangeWiseSequenceService(
            IRangeWiseSequenceRepository repository,
            IProviderMasterRepository providers,
            IOperatorRepository operators,
            IServiceRepository services,
            IBankTransferProviderClient bankTransfer)
        {
            _repository = repository;
            _providers = providers;
            _operators = operators;
            _services = services;
            _bankTransfer = bankTransfer;
        }

        public async Task<List<RangeWiseSequenceResponse>> GetAll()
        {
            var list = await _repository.GetAll();
            return list.Select(MapToResponse).ToList();
        }

        public async Task<List<RangeWiseSequenceResponse>> GetByOperatorID(int operatorId)
        {
            var list = await _repository.GetByOperatorID(operatorId);
            return list.Select(MapToResponse).ToList();
        }

        public async Task<RangeWiseSequenceResponse?> GetByID(int id)
        {
            var entity = await _repository.GetByID(id);
            return entity == null ? null : MapToResponse(entity);
        }

        /// <summary>
        /// The pickers for the DMT Range Routing screen. Providers are only the money-transfer
        /// gateways the router can actually send through — a recharge or BBPS API named on a band
        /// would make every transfer in that band refuse. Each carries whether it is live right now
        /// (active in Add API and in DMT Settings), so the screen can warn before a band is saved.
        /// </summary>
        public async Task<RangeWiseSetupResponse> GetSetup()
        {
            var live = (await _bankTransfer.LiveGateways()).ToDictionary(g => g.ProviderID, g => g.Sequence);

            var providers = (await _providers.GetAll())
                .Where(p => !p.IsDelete)
                .Select(p => new { p, family = DynamicBankTransferProviderClient.DmtFamilyOf(p.ProviderName) })
                .Where(x => x.family != null)
                .Select(x => new RangeWiseProviderOption
                {
                    ProviderID = x.p.ProviderID,
                    ProviderName = x.p.ProviderName,
                    Family = x.family!,
                    IsActive = x.p.IsActive,
                    IsLive = live.ContainsKey(x.p.ProviderID),
                    Sequence = live.TryGetValue(x.p.ProviderID, out var seq) ? seq : 0
                })
                .OrderByDescending(x => x.IsLive)
                .ThenBy(x => x.IsLive ? x.Sequence : int.MaxValue)
                .ThenBy(x => x.ProviderName)
                .ToList();

            var dmtServices = (await _services.GetAllServices())
                .Where(s => !s.IsDelete && ServiceFamily.Of(s) == ServiceKinds.DMT)
                .ToDictionary(s => s.ServiceID, s => s.Name);

            var operators = (await _operators.GetAllOperators())
                .Where(o => o.IsDelete != true && dmtServices.ContainsKey(o.ServiceID))
                .Select(o => new RangeWiseOperatorOption
                {
                    OperatorID = o.OperatorID,
                    OperatorName = o.OperatorName,
                    ServiceID = o.ServiceID,
                    ServiceName = dmtServices[o.ServiceID],
                    IsActive = o.IsActive
                })
                .OrderByDescending(o => o.IsActive)
                .ThenBy(o => o.ServiceName)
                .ThenBy(o => o.OperatorName)
                .ToList();

            return new RangeWiseSetupResponse { Providers = providers, Operators = operators };
        }

        // Amount bands decide which provider a transfer is routed through. Two bands that overlap
        // for the same operator make the routing ambiguous — whichever row the engine happens to
        // read first wins — so an overlap is rejected at the point it is entered rather than
        // discovered later as transfers going out through the wrong provider. A paused band
        // (IsDelete) routes nothing, so it neither clashes nor is clashed with until resumed.
        private async Task<string> ValidateRange(int operatorId, decimal from, decimal to, bool paused, int ignoreId)
        {
            if (from < 0 || to < 0) return RangeWiseSequenceMessages.NegativeAmount;
            if (to <= from) return RangeWiseSequenceMessages.InvalidRange;
            if (paused) return StatusType.Ok;
            var existing = await _repository.GetByOperatorID(operatorId);
            bool clashes = existing.Any(x =>
                x.RangeWiseSequenceID != ignoreId && !x.IsDelete && from <= x.ToAmount && to >= x.FromAmount);
            return clashes ? RangeWiseSequenceMessages.OverlappingRange : StatusType.Ok;
        }

        // DMT range routing is read only by the money-transfer router: a band on a recharge operator
        // never fires, and a band naming a non-DMT provider refuses every transfer it covers.
        private async Task<string> ValidateDmt(int providerId, int serviceId, int operatorId)
        {
            var provider = await _providers.GetByID(providerId);
            if (provider == null || provider.IsDelete || DynamicBankTransferProviderClient.DmtFamilyOf(provider.ProviderName) == null)
                return RangeWiseSequenceMessages.NotDmtProvider;

            var op = await _operators.GetOperatorById(operatorId);
            if (op == null || op.IsDelete == true) return RangeWiseSequenceMessages.NotDmtOperator;
            if (serviceId > 0 && op.ServiceID != serviceId) return RangeWiseSequenceMessages.NotDmtOperator;
            var svc = await _services.GetServiceById(op.ServiceID);
            if (svc == null || ServiceFamily.Of(svc) != ServiceKinds.DMT) return RangeWiseSequenceMessages.NotDmtOperator;
            return StatusType.Ok;
        }

        public async Task<string> Create(CreateRangeWiseSequenceRequest request)
        {
            string invalid = await ValidateDmt(request.ProviderID, request.ServiceID, request.OperatorID);
            if (invalid != StatusType.Ok) return invalid;
            invalid = await ValidateRange(request.OperatorID, request.FromAmount, request.ToAmount, request.IsDelete, 0);
            if (invalid != StatusType.Ok) return invalid;

            var op = await _operators.GetOperatorById(request.OperatorID);
            var entity = new RangeWiseSequence
            {
                ProviderID = request.ProviderID,
                ServiceID = op?.ServiceID ?? request.ServiceID,
                OperatorID = request.OperatorID,
                FromAmount = request.FromAmount,
                ToAmount = request.ToAmount,
                IsDelete = request.IsDelete,
                DateTime = DateTime.UtcNow,
                UpdatedateTime = DateTime.UtcNow,
                IsDeleted = false
            };
            await _repository.Insert(entity);
            return StatusType.Ok;
        }

        public async Task<string> Update(UpdateRangeWiseSequenceRequest request)
        {
            var entity = await _repository.GetByID(request.RangeWiseSequenceID);
            if (entity == null) return RangeWiseSequenceMessages.NotFound;

            string invalid = await ValidateDmt(request.ProviderID, request.ServiceID, request.OperatorID);
            if (invalid != StatusType.Ok) return invalid;
            invalid = await ValidateRange(request.OperatorID, request.FromAmount, request.ToAmount, request.IsDelete, request.RangeWiseSequenceID);
            if (invalid != StatusType.Ok) return invalid;

            var op = await _operators.GetOperatorById(request.OperatorID);
            // A fresh row, not the cached one: the cached row carries its provider / service /
            // operator objects, and attaching those would write stale copies of them too.
            await _repository.Update(new RangeWiseSequence
            {
                RangeWiseSequenceID = entity.RangeWiseSequenceID,
                ProviderID = request.ProviderID,
                ServiceID = op?.ServiceID ?? request.ServiceID,
                OperatorID = request.OperatorID,
                FromAmount = request.FromAmount,
                ToAmount = request.ToAmount,
                IsDelete = request.IsDelete,
                DateTime = entity.DateTime,
                UpdatedateTime = DateTime.UtcNow,
                IsDeleted = false
            });
            return StatusType.Ok;
        }

        public async Task<string> Delete(int id)
        {
            int result = await _repository.Delete(id);
            return result > 0 ? StatusType.Ok : RangeWiseSequenceMessages.NotFound;
        }

        private static RangeWiseSequenceResponse MapToResponse(RangeWiseSequence e) => new()
        {
            RangeWiseSequenceID = e.RangeWiseSequenceID,
            ProviderID = e.ProviderID,
            ProviderName = e.ProviderMaster?.ProviderName ?? string.Empty,
            ServiceID = e.ServiceID,
            ServiceName = e.ServiceMaster?.Name ?? string.Empty,
            OperatorID = e.OperatorID,
            OperatorName = e.OperatorMaster?.OperatorName ?? string.Empty,
            FromAmount = e.FromAmount,
            ToAmount = e.ToAmount,
            IsDelete = e.IsDelete,
            DateTime = e.DateTime,
            UpdatedateTime = e.UpdatedateTime
        };
    }
}
