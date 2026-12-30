namespace AssetManagement.Server.Controllers.Api.OData
{
    /// <summary>
    /// The ceiling on how much one OData request may return.
    ///
    /// Without a PageSize, <c>$top</c> is whatever the caller asks for and omitting it means the
    /// whole table — which is both a denial-of-service surface and, before these controllers were
    /// scoped, the easiest way to read everything. The grids in the client page at 5 to 10 rows, so
    /// this is far above anything the application asks for and only ever bites a hand-written URL.
    /// </summary>
    internal static class ODataPaging
    {
        public const int MaxPageSize = 200;
    }
}
