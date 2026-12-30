namespace AssetManagement.Dto.Auth
{
    /// <summary>
    /// Whole-directory counts for the user-management header tiles.
    ///
    /// Separate from the paged list on purpose: the tiles are about every account, and once the
    /// grid only ever holds one page there is nothing client-side left to count.
    /// </summary>
    public class UserStatsViewModel
    {
        public int Total { get; set; }
        public int Active { get; set; }
        public int Inactive { get; set; }
    }
}
