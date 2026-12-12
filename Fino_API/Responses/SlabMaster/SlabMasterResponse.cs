namespace FintechApp.Responses.SlabMaster
{
    public class SlabMasterResponse
    {
        public int SlabMasterID { get; set; }
        public string SlabName { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public DateTime DateTime { get; set; }

        // ── Delegation ─────────────────────────────────────────────────────────────────────
        // Carried on the admin listing so the operator can tell their OWN rate cards from the
        // ones resellers cut below them. Without it the list is a flat set of names and the
        // operator cannot see, at a glance, which card is theirs to edit.
        public string OwnerName { get; set; } = "Admin";
        public bool IsDelegatedSlab { get; set; }
        public string ParentSlabName { get; set; } = string.Empty;

        /// <summary>ACTIVE, or INVALID when a band on it exceeds the card it was cut from.</summary>
        public string Status { get; set; } = string.Empty;

        // ── Register columns ───────────────────────────────────────────────────────────────
        // What the Commission Slabs register needs to answer "what is this card and who is on
        // it" without opening it: who owns it (and at which tier), how many users hold it, how
        // much of the catalogue it prices, and whether any of it has stopped paying.

        public int? OwnerUserID { get; set; }
        /// <summary>UserTypeCode of the owner when the slab was made; 1 (Admin) for an operator card.</summary>
        public int OwnerUserType { get; set; }
        public int? ParentSlabID { get; set; }
        public DateTime UpdatedateTime { get; set; }

        /// <summary>Distinct live users this slab is assigned to.</summary>
        public int UserCount { get; set; }
        /// <summary>Of <see cref="UserCount"/>, how many accounts are active.</summary>
        public int ActiveUserCount { get; set; }
        /// <summary>Assigned users per role (UserTypeCode → count), for the "2 SD · 14 RT" split.</summary>
        public Dictionary<int, int> UsersByRole { get; set; } = new();

        /// <summary>Commission bands (rate rows) on the card.</summary>
        public int BandCount { get; set; }
        public int ServiceCount { get; set; }
        public int OperatorCount { get; set; }
        /// <summary>Service names the card prices, alphabetical.</summary>
        public List<string> ServiceNames { get; set; } = new();
        /// <summary>Bands currently refused by the engine because they exceed the parent card.</summary>
        public int InvalidBandCount { get; set; }

        /// <summary>Reseller cards cut from this one.</summary>
        public int ChildSlabCount { get; set; }
    }

    public class SlabMasterDropdownResponse
    {
        public int SlabMasterID { get; set; }
        public string SlabName { get; set; } = string.Empty;
    }
}
