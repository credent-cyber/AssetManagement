using System.Net;
using System.Reflection;
using AssetManagement.Client.Shared.Grid;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Intrastructure;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// What a server-paged grid sends to the OData endpoints, parsed against the model those
    /// endpoints actually serve.
    ///
    /// The grid builds $filter and $orderby text in the browser, and the only other check would be
    /// a live request: a misspelled property, an unqualified enum or a bad quote would pass every
    /// build and then fail on the first search someone typed. The default parser is used because it
    /// is the strictest — case-sensitive, and it refuses an enum not written as Namespace.Type'Member'.
    /// </summary>
    public class NexGridODataTests
    {
        private static readonly IEdmModel Model = (IEdmModel)typeof(ODataHelper)
            .GetMethod("GetModel", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, null)!;

        private static readonly IReadOnlyList<NexGridColumn<Asset>> AssetColumns = new NexGridColumn<Asset>[]
        {
            new("Company", a => a.CompanyCode),          // c0 string
            new("Allocation", a => a.Status),            // c1 enum AllocationStatus
            new("Asset Status", a => a._AssetStatus),    // c2 enum AssetStatus
            new("Acquired", a => a.AcquireDate),         // c3 DateTime
            new("Allocated To", a => a.EmployeeName),    // c4 string, projected by the endpoint
            new("Id", a => a.Id),                        // c5 int
            new("Label", a => a.Brand + " " + a.Model),  // c6 computed
        };

        /// <summary>Splits the query string back into the options the endpoint receives, then parses them.</summary>
        private static (FilterClause? Filter, OrderByClause? OrderBy, IDictionary<string, string> Options) Parse(string entitySet, string queryString)
        {
            var options = queryString.Split('&')
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => p[0], p => WebUtility.UrlDecode(p[1]));

            var set = Model.EntityContainer.FindEntitySet(entitySet);
            var parser = new ODataQueryOptionParser(Model, set.EntityType(), set, options);
            return (parser.ParseFilter(), parser.ParseOrderBy(), options);
        }

        [Fact]
        public void A_sorted_searched_and_filtered_page_parses_against_the_real_model()
        {
            var query = new NexGridQuery
            {
                Page = 3,
                PageSize = 25,
                Sort = { new() { Field = "c3", Dir = "desc" }, new() { Field = "c0", Dir = "asc" } },
                Q = "O'Neil",
                Filter = new() { ["c1"] = "Allocated", ["c2"] = "active", ["c5"] = "12", ["c4"] = "ravi" }
            };
            var baseFilter = $"CompanyCode eq {NexGridOData.Literal("CIS")}";

            var qs = NexGridOData.BuildQueryString(query, AssetColumns, baseFilter, "Id desc");
            var (filter, orderBy, options) = Parse("Asset", qs);

            Assert.NotNull(filter);
            Assert.NotNull(orderBy);
            Assert.Equal("50", options["$skip"]);
            Assert.Equal("25", options["$top"]);
            Assert.Equal("true", options["$count"]);
            Assert.Equal("AcquireDate desc,CompanyCode asc", options["$orderby"]);

            var text = options["$filter"];
            Assert.Contains("CompanyCode eq 'CIS'", text);
            Assert.Contains("contains(tolower(CompanyCode),'o''neil')", text);          // quote doubled, lowered
            Assert.Contains("contains(tolower(EmployeeName),'o''neil')", text);
            Assert.Contains("Status eq AssetManagement.Dto.Models.AllocationStatus'Allocated'", text);
            Assert.Contains("_AssetStatus eq AssetManagement.Dto.Models.AssetStatus'Active'", text);  // case fixed
            Assert.Contains("Id eq 12", text);
            Assert.DoesNotContain("Brand", text);                                           // computed column stays off the server
        }

        [Fact]
        public void With_no_sort_the_default_order_applies()
        {
            var qs = NexGridOData.BuildQueryString(new NexGridQuery(), AssetColumns, null, "Id desc");
            var (_, orderBy, options) = Parse("Asset", qs);

            Assert.NotNull(orderBy);
            Assert.Equal("Id desc", options["$orderby"]);
            Assert.False(options.ContainsKey("$filter"));
        }

        [Fact]
        public void A_filter_value_that_is_not_an_enum_member_matches_nothing_rather_than_everything()
        {
            var query = new NexGridQuery { Filter = new() { ["c1"] = "NotAStatus" } };
            var (filter, _, options) = Parse("Asset", NexGridOData.BuildQueryString(query, AssetColumns, null, null));

            Assert.NotNull(filter);
            Assert.Equal("false", options["$filter"]);
        }

        [Fact]
        public void Columns_that_are_not_database_columns_have_no_server_field()
        {
            // [NotMapped], and a get-only computed property — EF cannot translate either, so a sort
            // on them would be a 500 rather than a page.
            Assert.Null(new NexGridColumn<Employee>("Pincode", e => e.Pincode).Field);
            Assert.Null(new NexGridColumn<Employee>("Worked", e => e.YearsWorked).Field);
            Assert.Null(AssetColumns[6].Field);

            Assert.Equal("CompanyCode", new NexGridColumn<Employee>("Company", e => e.CompanyCode).Field);
            Assert.Equal("Status", AssetColumns[1].Field);          // the boxing Convert is looked through
            Assert.Equal(typeof(AllocationStatus), AssetColumns[1].FieldType);
        }

        [Fact]
        public void A_navigation_column_sorts_and_searches_through_the_expanded_relation()
        {
            // AllocationsGrid: employee columns read a.Employee.X and the URL expands just those two
            // fields — the employee's Aadhaar and bank details have no place in an allocation list.
            var columns = new NexGridColumn<Allocation>[]
            {
                new("Employee", a => a.Employee!.EmployeeName),   // c0
                new("Allocation", a => a.AllocationType),         // c1
                new("Response", a => a.Responce),                 // c2
            };
            var query = new NexGridQuery
            {
                Sort = { new() { Field = "c0", Dir = "asc" } },
                Q = "ravi",
                Filter = new() { ["c1"] = "Temporary", ["c2"] = "Pending" }
            };

            var qs = "$expand=" + Uri.EscapeDataString("Employee($select=EmployeeName,CompanyCode)") + "&"
                     + NexGridOData.BuildQueryString(query, columns, null, null);
            var (filter, orderBy, options) = Parse("Allocation", qs);

            Assert.Equal("Employee/EmployeeName", columns[0].Field);
            Assert.NotNull(filter);
            Assert.NotNull(orderBy);
            Assert.Equal("Employee/EmployeeName asc", options["$orderby"]);
            Assert.Contains("contains(tolower(Employee/EmployeeName),'ravi')", options["$filter"]);
            Assert.Contains("AllocationType eq AssetManagement.Dto.Models.AllocationType'Temporary'", options["$filter"]);
            Assert.Contains("Responce eq AssetManagement.Dto.Models.Responce'Pending'", options["$filter"]);

            var set = Model.EntityContainer.FindEntitySet("Allocation");
            var expand = new ODataQueryOptionParser(Model, set.EntityType(), set, options).ParseSelectAndExpand();
            Assert.NotNull(expand);
        }

        [Theory]
        [InlineData("Yes", "IsReplied eq true")]
        [InlineData("no", "IsReplied eq false")]
        [InlineData("maybe", "false")]
        public void A_yes_no_filter_becomes_a_boolean_comparison(string picked, string expected)
        {
            var columns = new NexGridColumn<EmployeeOnboardingDto>[] { new("Replied", o => o.IsReplied) };
            var query = new NexGridQuery { Filter = new() { ["c0"] = picked } };
            var (filter, _, options) = Parse("EmployeeOnboarding", NexGridOData.BuildQueryString(query, columns, null, null));

            Assert.NotNull(filter);
            Assert.Equal(expected, options["$filter"]);
        }

        [Fact]
        public void Sort_and_filter_on_a_computed_column_are_ignored_not_sent()
        {
            var query = new NexGridQuery
            {
                Sort = { new() { Field = "c6", Dir = "asc" } },
                Filter = new() { ["c6"] = "Dell" }
            };
            var qs = NexGridOData.BuildQueryString(query, AssetColumns, null, null);

            Assert.DoesNotContain("$orderby", qs);
            Assert.DoesNotContain("$filter", qs);
        }
    }
}
