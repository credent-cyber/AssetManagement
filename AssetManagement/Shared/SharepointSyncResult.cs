namespace AssetManagement.Dto
{
    /// <summary>
    /// Small structured outcome of a SharePoint portal-access sync, so the UI can show a clear
    /// confirmation (e.g. "Portal access synced (matched by Employee ID)") instead of failing silently.
    /// </summary>
    public class SharepointSyncResult
    {
        /// <summary>True when the sync completed without error.</summary>
        public bool Success { get; set; }

        /// <summary>Portal / permission record: true = an existing record was updated, false = a new one was inserted.</summary>
        public bool Updated { get; set; }

        /// <summary>How the existing portal record was located: "Email", "EmployeeID", "AadharNumber", or "None" (inserted).</summary>
        public string MatchedBy { get; set; } = "None";

        /// <summary>Employee-master record: true = updated an existing record, false = inserted a new one.</summary>
        public bool MasterUpdated { get; set; }

        /// <summary>How the existing master record was located.</summary>
        public string MasterMatchedBy { get; set; } = "None";

        /// <summary>Human-friendly message ready to display in the UI.</summary>
        public string Message { get; set; } = string.Empty;
    }
}
