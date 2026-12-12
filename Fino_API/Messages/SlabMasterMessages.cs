namespace FintechApp.Messages
{
    public static class SlabMasterMessages
    {
        public const string NotFound = "Slab not found.";
        public const string AlreadyExists = "Slab with this name already exists.";
        public const string CreatedSuccessfully = "Slab created successfully.";
        public const string UpdatedSuccessfully = "Slab updated successfully.";
        public const string DeletedSuccessfully = "Slab deleted successfully.";
        public const string NameRequired = "Slab name is required.";
        public const string InUseByUsers = "This slab is assigned to {0} user(s). Move them to another slab before deleting it.";
        public const string HasChildSlabs = "{0} reseller slab(s) are cut from this slab. Remove or re-parent them before deleting it.";
    }
}
