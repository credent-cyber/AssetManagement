using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The scope predicates are built as expression trees rather than written, so that they compose
    /// into the caller's query and run in SQL. That makes them the one part of the scoping work
    /// that can be well-typed, compile, and still be wrong — hence these.
    /// </summary>
    public class ScopedQueryTests
    {
        private static ScopeFilter Reaching(params int[] ids) =>
            ScopeFilter.Reaching(ids, new[] { "E1" }, new[] { "a@x.com" }, new[] { "C1" });

        private static IQueryable<Allocation> Allocations(params int?[] employeeIds) =>
            employeeIds.Select((e, i) => new Allocation { Id = i + 1, EmployeeId = e }).AsQueryable();

        private static IQueryable<Employee> Employees(params int[] ids) =>
            ids.Select(id => new Employee { Id = id }).AsQueryable();

        [Fact]
        public void Unrestricted_leaves_the_query_untouched()
        {
            var query = Employees(1, 2, 3).InScope(ScopeFilter.Unrestricted, e => e.Id);

            Assert.Equal(3, query.Count());
        }

        [Fact]
        public void A_non_nullable_key_is_restricted_to_the_reachable_set()
        {
            var query = Employees(1, 2, 3).InScope(Reaching(2, 3), e => e.Id);

            Assert.Equal(new[] { 2, 3 }, query.Select(e => e.Id).ToArray());
        }

        [Fact]
        public void A_nullable_key_excludes_rows_that_name_nobody()
        {
            // The row with no employee belongs to no one's scope: only All reaches it.
            var query = Allocations(1, null, 2).InScope(Reaching(1, 2), a => a.EmployeeId);

            Assert.Equal(new[] { 1, 3 }, query.Select(a => a.Id).ToArray());
        }

        [Fact]
        public void Reaching_nobody_returns_nothing_rather_than_everything()
        {
            var empty = ScopeFilter.Reaching(
                Array.Empty<int>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

            Assert.True(empty.ReachesNobody);
            Assert.Empty(Employees(1, 2, 3).InScope(empty, e => e.Id));
        }

        [Fact]
        public void An_id_set_worked_out_elsewhere_can_be_applied_the_same_way()
        {
            Assert.Equal(3, Employees(1, 2, 3).InIds(null, e => e.Id).Count());
            Assert.Equal(new[] { 2 }, Employees(1, 2, 3).InIds(new List<int> { 2 }, e => e.Id).Select(e => e.Id).ToArray());
        }

        [Fact]
        public void Text_keys_are_matched_against_the_ids_rendered_as_text()
        {
            var records = new[] { "1", "2", "3" }
                .Select((v, i) => new CertificateGenerationRecord { Id = i + 1, EmployeeId = v })
                .AsQueryable();

            var scoped = records.InValues(Reaching(2).EmployeeIdsAsText(), r => r.EmployeeId);

            Assert.Equal(new[] { 2 }, scoped.Select(r => r.Id).ToArray());
        }

        [Fact]
        public void Membership_answers_the_same_question_in_memory_as_the_predicate_does_in_sql()
        {
            var scope = Reaching(7);

            Assert.True(scope.Reaches(7));
            Assert.False(scope.Reaches(8));
            Assert.False(scope.Reaches((int?)null));
            Assert.True(scope.ReachesCode("e1"));      // codes vary in case across the imported data
            Assert.True(scope.ReachesEmail(" A@X.com "));
            Assert.False(scope.ReachesEmail(null));

            // All reaches everything, including a row that names nobody.
            Assert.True(ScopeFilter.Unrestricted.Reaches((int?)null));
        }
    }
}
