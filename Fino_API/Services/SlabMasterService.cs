using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.SlabMaster;
using FintechApp.Responses.SlabMaster;
using FintechApp.StaticModels;

namespace FintechApp.Services
{
    public class SlabMasterService : ISlabMasterService
    {
        private readonly ISlabMasterRepository _repository;
        // Owner names, and who each assigned user is (role, active) for the register columns.
        private readonly IUserRepository _userRepository;
        // Both read from their repositories' list caches — the same lists the commission engine
        // and the assign screen already hold — so the register's counts cost no extra query.
        private readonly IUserSlabMappingRepository _mappingRepository;
        private readonly ISlabDetailRepository _detailRepository;

        public SlabMasterService(
            ISlabMasterRepository repository,
            IUserRepository userRepository,
            IUserSlabMappingRepository mappingRepository,
            ISlabDetailRepository detailRepository)
        {
            _repository = repository;
            _userRepository = userRepository;
            _mappingRepository = mappingRepository;
            _detailRepository = detailRepository;
        }

        public async Task<List<SlabMasterResponse>> GetAll()
        {
            var ctx = await LoadContext();
            return ctx.Slabs.Select(e => MapToResponse(e, ctx)).ToList();
        }

        public async Task<SlabMasterResponse?> GetByID(int slabMasterId)
        {
            var entity = await _repository.GetByID(slabMasterId);
            if (entity == null) return null;
            return MapToResponse(entity, await LoadContext());
        }

        public async Task<List<SlabMasterDropdownResponse>> GetDropdown()
        {
            var all = await _repository.GetAll();
            return all.Where(x => x.IsActive)
                      .Select(x => new SlabMasterDropdownResponse
                      {
                          SlabMasterID = x.SlabMasterID,
                          SlabName = x.SlabName
                      }).ToList();
        }

        public async Task<string> Create(CreateSlabMasterRequest request)
        {
            string name = (request.SlabName ?? string.Empty).Trim();
            if (name.Length == 0) return Messages.SlabMasterMessages.NameRequired;

            var existing = await _repository.GetByName(name);
            if (existing != null)
                return Messages.SlabMasterMessages.AlreadyExists;

            var entity = new SlabMaster
            {
                SlabName = name,
                IsActive = request.IsActive,
                DateTime = DateTime.UtcNow,
                UpdatedateTime = DateTime.UtcNow
            };

            int result = await _repository.Insert(entity);
            return result > 0 ? StatusType.Ok : Messages.Common.Message.Failed;
        }

        public async Task<string> Update(UpdateSlabMasterRequest request)
        {
            var entity = await _repository.GetByID(request.SlabMasterID);
            if (entity == null) return Messages.SlabMasterMessages.NotFound;

            string name = (request.SlabName ?? string.Empty).Trim();
            if (name.Length == 0) return Messages.SlabMasterMessages.NameRequired;

            // A rename onto another card's name would make the two indistinguishable in every
            // dropdown that lists slabs by name.
            var clash = await _repository.GetByName(name);
            if (clash != null && clash.SlabMasterID != entity.SlabMasterID)
                return Messages.SlabMasterMessages.AlreadyExists;

            entity.SlabName = name;
            entity.IsActive = request.IsActive;
            entity.UpdatedateTime = DateTime.UtcNow;

            int result = await _repository.Update(entity);
            return result > 0 ? StatusType.Ok : Messages.Common.Message.Failed;
        }

        public async Task<string> Delete(int slabMasterId)
        {
            var entity = await _repository.GetByID(slabMasterId);
            if (entity == null) return Messages.SlabMasterMessages.NotFound;

            // The delete is a soft delete, so a user still mapped to the card would keep pointing
            // at a slab that no list shows any more and silently stop earning. Refuse while it is
            // in use; the operator moves those users first.
            var users = await _userRepository.GetAllUsers();
            var liveUserIds = users.Select(u => u.UserMasterID).ToHashSet();
            int assigned = (await _mappingRepository.GetAll())
                .Where(m => m.SlabMasterID == slabMasterId && liveUserIds.Contains(m.UserID))
                .Select(m => m.UserID).Distinct().Count();
            if (assigned > 0)
                return string.Format(Messages.SlabMasterMessages.InUseByUsers, assigned);

            int children = (await _repository.GetAll()).Count(s => s.ParentSlabID == slabMasterId);
            if (children > 0)
                return string.Format(Messages.SlabMasterMessages.HasChildSlabs, children);

            int result = await _repository.Delete(slabMasterId);
            return result > 0 ? StatusType.Ok : Messages.Common.Message.Failed;
        }

        // ── Register ───────────────────────────────────────────────────────────────────────

        private sealed class RegisterContext
        {
            public List<SlabMaster> Slabs = new();
            public Dictionary<int, SlabMaster> SlabById = new();
            public Dictionary<int, UserMaster> UserById = new();
            public ILookup<int, UserSlabMapping> MappingsBySlab = null!;
            public ILookup<int, SlabDetail> BandsBySlab = null!;
            public ILookup<int, SlabMaster> ChildrenBySlab = null!;
        }

        private async Task<RegisterContext> LoadContext()
        {
            var slabs = await _repository.GetAll();
            var users = await _userRepository.GetAllUsers();
            var mappings = await _mappingRepository.GetAll();
            var details = await _detailRepository.GetAll();

            return new RegisterContext
            {
                Slabs = slabs,
                SlabById = slabs.GroupBy(s => s.SlabMasterID).ToDictionary(g => g.Key, g => g.First()),
                UserById = users.GroupBy(u => u.UserMasterID).ToDictionary(g => g.Key, g => g.First()),
                MappingsBySlab = mappings.ToLookup(m => m.SlabMasterID),
                BandsBySlab = details.Where(d => d.IsActive).ToLookup(d => d.SlabMasterID),
                ChildrenBySlab = slabs.Where(s => s.ParentSlabID != null).ToLookup(s => s.ParentSlabID!.Value),
            };
        }

        private static SlabMasterResponse MapToResponse(SlabMaster e, RegisterContext ctx)
        {
            UserMaster? owner = e.OwnerUserID is int oid && oid > 0
                && ctx.UserById.TryGetValue(oid, out var o) ? o : null;

            // Only users that still exist count — a mapping left behind by a deleted account is
            // not someone holding the card.
            var holders = ctx.MappingsBySlab[e.SlabMasterID]
                .Select(m => m.UserID).Distinct()
                .Select(id => ctx.UserById.TryGetValue(id, out var u) ? u : null)
                .Where(u => u != null).Select(u => u!)
                .ToList();

            var bands = ctx.BandsBySlab[e.SlabMasterID].ToList();

            return new SlabMasterResponse
            {
                SlabMasterID = e.SlabMasterID,
                SlabName = e.SlabName,
                IsActive = e.IsActive,
                DateTime = e.DateTime,
                UpdatedateTime = e.UpdatedateTime,
                // No owner recorded = the platform operator's own card, which is what every
                // pre-delegation row reads as.
                OwnerName = owner == null
                    ? "Admin"
                    : (!string.IsNullOrWhiteSpace(owner.FirmName) ? owner.FirmName
                        : owner.PersonName ?? $"User {owner.UserMasterID}"),
                OwnerUserID = owner?.UserMasterID,
                OwnerUserType = owner == null
                    ? UserTypeCode.Admin
                    : (e.OwnerUserType > 0 ? e.OwnerUserType : owner.UserTypeID ?? 0),
                IsDelegatedSlab = e.IsDelegatedSlab,
                ParentSlabID = e.ParentSlabID,
                ParentSlabName = e.ParentSlabID is int pid && ctx.SlabById.TryGetValue(pid, out var parent)
                    ? parent.SlabName
                    : string.Empty,
                Status = SlabRowStatus.Normalize(e.Status),

                UserCount = holders.Count,
                ActiveUserCount = holders.Count(u => u.IsActive),
                UsersByRole = holders
                    .GroupBy(u => u.UserTypeID ?? 0)
                    .ToDictionary(g => g.Key, g => g.Count()),

                BandCount = bands.Count,
                ServiceCount = bands.Select(b => b.ServiceID).Distinct().Count(),
                OperatorCount = bands.Select(b => b.OperatorID).Distinct().Count(),
                ServiceNames = bands
                    .Select(b => b.ServiceMaster?.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                InvalidBandCount = bands.Count(b => SlabRowStatus.IsInvalid(b.Status)),
                ChildSlabCount = ctx.ChildrenBySlab[e.SlabMasterID].Count(),
            };
        }
    }
}
