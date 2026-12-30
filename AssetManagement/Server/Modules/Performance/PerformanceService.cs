using AssetManagement.DataContext;  
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Performance;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Performance
{
    /// <summary>
    /// Derives a monthly performance score for each employee from attendance facts plus manager
    /// feedback, and powers the mobile leaderboard / breakdown / feedback screens.
    ///
    /// The score is the sum of four weighted factors that total 100, so the leaderboard number and
    /// the per-factor breakdown always agree — one <see cref="Compute"/> produces both:
    ///   Attendance % (40) + Working hours vs 8h/day (30) + Punctuality (15) + Manager feedback (15).
    /// There is no separate stored score; it is recomputed from live data on every read.
    /// </summary>
    public class PerformanceService
    {
        private readonly AppDbContext _db;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _config;

        /// <summary>Signs avatar URLs. The mobile app draws them with an image component that
        /// cannot send credentials, so the URL carries its own authority.</summary>
        private readonly AssetManagement.Server.Security.PrivateFileUrl _fileUrl;

        public PerformanceService(AppDbContext db, Microsoft.Extensions.Configuration.IConfiguration config,
            AssetManagement.Server.Security.PrivateFileUrl? fileUrl = null)
        {
            _db = db;
            _config = config;
            _fileUrl = fileUrl ?? AssetManagement.Server.Security.PrivateFileUrl.Ephemeral();
        }

        /// <summary>Allows unit tests to inject a stable clock.</summary>
        public Func<DateTime> CurrentDateProvider { get; set; } = () => DateTime.Today;
        private DateTime GetToday() => CurrentDateProvider();

        /// <summary>Allows unit tests to inject an explicit counting start date override.</summary>
        public DateOnly? YearlyCountingStartDateOverride { get; set; }

        /// <summary>
        /// Earliest date for counting months towards yearly performance calculations.
        /// Months starting before this date are excluded from yearly averages and marked as uncounted.
        /// Defaults to 2026-09-01 (when attendance tracking system went live).
        /// </summary>
        public DateOnly YearlyCountingStartDate
        {
            get
            {
                if (YearlyCountingStartDateOverride.HasValue)
                    return YearlyCountingStartDateOverride.Value;

                var raw = _config?["Performance:YearlyCountingStartDate"];
                if (!string.IsNullOrWhiteSpace(raw) && DateOnly.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
                return new DateOnly(2026, 9, 1);
            }
        }

        /// <summary>Allows unit tests to inject an explicit yearly minimum coverage override.</summary>
        public double? YearlyMinCoverageOverride { get; set; }

        /// <summary>
        /// Minimum coverage ratio required for an employee to be ranked in yearly performance.
        /// An employee is ranked if MonthsCounted >= max(1, ceil(coverage * maxMonths)).
        /// Defaults to 0.75 (75%). Read from configuration key Performance:YearlyMinCoverage.
        /// </summary>
        public double YearlyMinCoverage
        {
            get
            {
                if (YearlyMinCoverageOverride.HasValue)
                {
                    double val = YearlyMinCoverageOverride.Value;
                    return (val > 0.0 && val <= 1.0) ? val : 0.75;
                }

                var raw = _config?["Performance:YearlyMinCoverage"];
                if (!string.IsNullOrWhiteSpace(raw) && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    if (parsed > 0.0 && parsed <= 1.0) return parsed;
                }
                return 0.75;
            }
        }

        /// <summary>
        /// Applies standard competition ranking (1, 2, 2, 4) to rows based on score descending.
        /// Ties share the same rank number. Within ties, rows are ordered alphabetically by EmployeeName for display.
        /// Rows with zero score share rank (positiveCount + 1), are sorted alphabetically, and receive no medal.
        /// </summary>
        public static List<LeaderboardRow> ApplyStandardCompetitionRanking(IEnumerable<LeaderboardRow> rows)
        {
            var list = rows.ToList();
            if (list.Count == 0) return list;

            var positive = list.Where(r => r.Score > 0)
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.EmployeeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int i = 0; i < positive.Count; i++)
            {
                if (i == 0)
                {
                    positive[i].Rank = 1;
                }
                else if (positive[i].Score == positive[i - 1].Score)
                {
                    positive[i].Rank = positive[i - 1].Rank;
                }
                else
                {
                    positive[i].Rank = i + 1;
                }
                positive[i].IsRanked = true;
            }

            var zeroScores = list.Where(r => r.Score <= 0)
                .OrderBy(r => r.EmployeeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int sharedZeroRank = positive.Count + 1;
            foreach (var z in zeroScores)
            {
                z.Rank = sharedZeroRank;
                z.IsRanked = true;
            }

            return positive.Concat(zeroScores).ToList();
        }

        // ---- reads ----

        /// <summary>The whole company's ranking for a month, best score first.</summary>
        public async Task<List<LeaderboardRow>> LeaderboardAsync(string? companyCode, int year, int month)
        {
            var employees = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned
                         && (string.IsNullOrEmpty(companyCode) || e.CompanyCode == companyCode))
                .Select(e => new { e.Id, e.EmployeeId, e.EmployeeName, e.Department })
                .ToListAsync();
            if (employees.Count == 0) return new List<LeaderboardRow>();

            var ids = employees.Select(e => e.Id).ToList();
            var statsById = await AttendanceStatsAsync(ids, year, month);
            var feedbackById = await FeedbackAsync(ids, Period(year, month));

            var baseUrl = (_config["ExternalApi:PublicAssetBaseUrl"] ?? "https://credenthr.credentinfotech.com").TrimEnd('/');
            var photoMap = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => ids.Contains(f.EmployeeId))
                .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);

            var rows = employees.Select(e =>
            {
                var stats = statsById.GetValueOrDefault(e.Id, EmptyStats(year, month));
                feedbackById.TryGetValue(e.Id, out var fb);
                var (score, level, _, attPct, avgHours) = Compute(stats, fb?.Rating);

                photoMap.TryGetValue(e.Id, out var photoFile);
                var photoUrl = string.IsNullOrWhiteSpace(photoFile)
                    ? string.Empty
                    : _fileUrl.Signed(baseUrl, "EmployeesZone", photoFile);

                return new LeaderboardRow
                {
                    EmployeeId = e.EmployeeId,
                    EmployeeName = e.EmployeeName,
                    Department = e.Department ?? "General",
                    ProfilePhotoUrl = photoUrl,
                    Score = score,
                    PerformanceLevel = level,
                    AttendancePercentage = attPct,
                    AverageWorkingHours = avgHours,
                    FeedbackRating = fb?.Rating,
                    FeedbackComments = fb?.Comments
                };
            }).ToList();

            return ApplyStandardCompetitionRanking(rows);
        }

        /// <summary>The signed-in employee's own score split into its weighted factors.</summary>
        public async Task<PerformanceBreakdown> MyBreakdownAsync(int employeeId, int year, int month)
        {
            var statsById = await AttendanceStatsAsync(new List<int> { employeeId }, year, month);
            var stats = statsById.GetValueOrDefault(employeeId, EmptyStats(year, month));
            var feedbackById = await FeedbackAsync(new List<int> { employeeId }, Period(year, month));
            feedbackById.TryGetValue(employeeId, out var fb);

            var (score, level, factors, _, _) = Compute(stats, fb?.Rating);
            return new PerformanceBreakdown { Score = score, PerformanceLevel = level, Factors = factors };
        }

        /// <summary>The whole company's ranking for a full calendar year, based on the average of monthly scores.</summary>
        public async Task<List<LeaderboardRow>> YearlyLeaderboardAsync(string? companyCode, int year)
        {
            var employees = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned
                         && (string.IsNullOrEmpty(companyCode) || e.CompanyCode == companyCode))
                .Select(e => new { e.Id, e.EmployeeId, e.EmployeeName, e.Department, e.DateOfJoin })
                .ToListAsync();
            if (employees.Count == 0) return new List<LeaderboardRow>();

            var ids = employees.Select(e => e.Id).ToList();
            var summaries = await YearlySummariesAsync(employees.Select(e => (e.Id, (DateTime?)e.DateOfJoin)).ToList(), year);

            var baseUrl = (_config["ExternalApi:PublicAssetBaseUrl"] ?? "https://credenthr.credentinfotech.com").TrimEnd('/');
            var photoMap = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => ids.Contains(f.EmployeeId))
                .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);

            var rows = employees.Select(e =>
            {
                var summary = summaries.GetValueOrDefault(e.Id, EmptyYearlySummary(year));

                photoMap.TryGetValue(e.Id, out var photoFile);
                var photoUrl = string.IsNullOrWhiteSpace(photoFile)
                    ? string.Empty
                    : _fileUrl.Signed(baseUrl, "EmployeesZone", photoFile);

                var countedMonths = summary.MonthlyScores.Where(m => m.HasData && m.Score.HasValue).ToList();
                int avgAtt = countedMonths.Count > 0 ? (int)Math.Round(countedMonths.Average(m => m.AttendancePercentage)) : 0;
                double avgHours = countedMonths.Count > 0 ? Math.Round(countedMonths.Average(m => m.AverageWorkingHours), 1) : 0;

                return new LeaderboardRow
                {
                    EmployeeId = e.EmployeeId,
                    EmployeeName = e.EmployeeName,
                    Department = e.Department ?? "General",
                    ProfilePhotoUrl = photoUrl,
                    Score = summary.Score,
                    PerformanceLevel = summary.Level,
                    AttendancePercentage = avgAtt,
                    AverageWorkingHours = avgHours,
                    MonthsCounted = summary.MonthsCounted,
                    HasData = summary.HasData,
                    MonthlyScores = summary.MonthlyScores
                };
            }).ToList();

            int maxMonths = rows.Count > 0 ? rows.Max(r => r.MonthsCounted) : 0;
            double coverage = YearlyMinCoverage;
            int minMonths = Math.Max(1, (int)Math.Ceiling(coverage * maxMonths));

            foreach (var r in rows)
            {
                r.RequiredMonths = minMonths;
            }

            // Employees meeting the coverage threshold are ranked using standard competition ranking
            var eligible = rows.Where(r => r.HasData && r.MonthsCounted >= minMonths).ToList();
            var ranked = ApplyStandardCompetitionRanking(eligible);

            // Employees below the coverage threshold are placed after ranked employees, sorted by score descending, then name
            var belowThreshold = rows.Where(r => r.HasData && r.MonthsCounted < minMonths)
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.EmployeeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var r in belowThreshold)
            {
                r.Rank = 0;
                r.IsRanked = false;
            }

            // Employees with no data are placed at the bottom, sorted alphabetically
            var noData = rows.Where(r => !r.HasData)
                .OrderBy(r => r.EmployeeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var r in noData)
            {
                r.Rank = 0;
                r.IsRanked = false;
            }

            return ranked.Concat(belowThreshold).Concat(noData).ToList();
        }

        /// <summary>The signed-in employee's own yearly performance breakdown, with all 12 monthly scores.</summary>
        public async Task<PerformanceBreakdown> MyYearlyBreakdownAsync(int employeeId, int year)
        {
            var emp = await _db.Employee.AsNoTracking()
                .Where(e => e.Id == employeeId)
                .Select(e => new { e.Id, e.DateOfJoin })
                .FirstOrDefaultAsync();

            var summaries = await YearlySummariesAsync(
                new List<(int Id, DateTime? DateOfJoin)> { (employeeId, emp?.DateOfJoin) }, year);
            var summary = summaries.GetValueOrDefault(employeeId, EmptyYearlySummary(year));

            var factors = new List<PerformanceFactor>
            {
                new()
                {
                    Name = "Yearly Average Score",
                    PointsEarned = summary.Score,
                    MaxPoints = 100,
                    FactorRatio = summary.Score / 100.0,
                    ActualValue = summary.HasData ? $"{summary.Score} pts" : "No data",
                    Description = summary.HasData ? $"Average of {summary.MonthsCounted} eligible month(s) in {year}." : $"No eligible months recorded in {year}."
                },
                new()
                {
                    Name = "Months Evaluated",
                    PointsEarned = summary.MonthsCounted,
                    MaxPoints = 12,
                    FactorRatio = summary.MonthsCounted / 12.0,
                    ActualValue = $"{summary.MonthsCounted} of 12 months",
                    Description = "Months with active attendance and at least 3 working days elapsed."
                }
            };

            if (summary.BestMonth.HasValue && summary.BestScore.HasValue)
            {
                factors.Add(new PerformanceFactor
                {
                    Name = "Highest Scoring Month",
                    PointsEarned = summary.BestScore.Value,
                    MaxPoints = 100,
                    FactorRatio = summary.BestScore.Value / 100.0,
                    ActualValue = $"{summary.BestMonthName} ({summary.BestScore.Value} pts)",
                    Description = $"Peak monthly performance recorded in {summary.BestMonthName} {year}."
                });
            }

            return new PerformanceBreakdown
            {
                Score = summary.Score,
                PerformanceLevel = summary.Level,
                MonthsCounted = summary.MonthsCounted,
                BestMonth = summary.BestMonth,
                BestMonthName = summary.BestMonthName,
                BestScore = summary.BestScore,
                MonthlyScores = summary.MonthlyScores,
                Factors = factors
            };
        }


        /// <summary>
        /// Retrieves the list of employees eligible for feedback review, scoped by caller permissions.
        /// When <paramref name="allowedEmployeeIds"/> is specified (e.g. for Managers), only those direct reports are returned.
        /// When null (for Admin/HR), all company employees are returned.
        /// </summary>
        public async Task<List<LeaderboardRow>> FeedbackCandidatesAsync(
            IEnumerable<int>? allowedEmployeeIds, int year, int month, int? excludeEmployeeId = null)
        {
            var query = _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned);

            if (excludeEmployeeId.HasValue)
            {
                query = query.Where(e => e.Id != excludeEmployeeId.Value);
            }

            if (allowedEmployeeIds != null)
            {
                var idList = allowedEmployeeIds.ToList();
                query = query.Where(e => idList.Contains(e.Id));
            }

            var employees = await query
                .Select(e => new { e.Id, e.EmployeeId, e.EmployeeName, e.Department })
                .ToListAsync();

            if (employees.Count == 0) return new List<LeaderboardRow>();

            var ids = employees.Select(e => e.Id).ToList();
            var statsById = await AttendanceStatsAsync(ids, year, month);
            var feedbackById = await FeedbackAsync(ids, Period(year, month));

            var baseUrl = (_config["ExternalApi:PublicAssetBaseUrl"] ?? "https://credenthr.credentinfotech.com").TrimEnd('/');
            var photoMap = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => ids.Contains(f.EmployeeId))
                .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);

            var rows = employees.Select(e =>
            {
                var stats = statsById.GetValueOrDefault(e.Id, EmptyStats(year, month));
                feedbackById.TryGetValue(e.Id, out var fb);
                var (score, level, _, attPct, avgHours) = Compute(stats, fb?.Rating);

                photoMap.TryGetValue(e.Id, out var photoFile);
                var photoUrl = string.IsNullOrWhiteSpace(photoFile)
                    ? string.Empty
                    : _fileUrl.Signed(baseUrl, "EmployeesZone", photoFile);

                return new LeaderboardRow
                {
                    EmployeeId = e.EmployeeId,
                    EmployeeName = e.EmployeeName,
                    Department = e.Department ?? "General",
                    ProfilePhotoUrl = photoUrl,
                    Score = score,
                    PerformanceLevel = level,
                    AttendancePercentage = attPct,
                    AverageWorkingHours = avgHours,
                    FeedbackRating = fb?.Rating,
                    FeedbackComments = fb?.Comments
                };
            })
            .OrderBy(r => r.EmployeeName)
            .ToList();

            return rows;
        }

        /// <summary>Finds an active employee record by their employee ID code.</summary>
        public async Task<Employee?> FindEmployeeByCodeAsync(string employeeCode)
        {
            return await _db.Employee.AsNoTracking()
                .Where(e => e.EmployeeId == employeeCode)
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync();
        }

        // ---- write ----

        /// <summary>Upserts one manager's rating of an employee for a period.</summary>
        /// <returns>An error message when the input is invalid, otherwise null.</returns>
        public async Task<string?> SubmitFeedbackAsync(string employeeCode, string reviewerEmail, int rating, string? comments, string? period)
        {
            if (rating < 0 || rating > 100)
                return "Rating must be between 0 and 100.";

            var emp = await _db.Employee.AsNoTracking()
                .Where(e => e.EmployeeId == employeeCode)
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync();
            if (emp is null)
                return $"No employee found with code '{employeeCode}'.";

            var normalizedPeriod = NormalizePeriod(period);

            var row = await _db.PerformanceFeedback.FirstOrDefaultAsync(f =>
                f.EmployeeId == emp.Id && f.ReviewerEmail == reviewerEmail && f.Period == normalizedPeriod);

            if (row is null)
            {
                _db.PerformanceFeedback.Add(new PerformanceFeedback
                {
                    EmployeeId = emp.Id,
                    ReviewerEmail = reviewerEmail,
                    Rating = rating,
                    Comments = comments,
                    Period = normalizedPeriod,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
            }
            else
            {
                row.Rating = rating;
                row.Comments = comments;
                row.UpdatedAt = DateTime.UtcNow;
            }

            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateException) { _db.ChangeTracker.Clear(); }
            return null;
        }

        // ---- internals ----

        private sealed record FeedbackSummary(int Rating, string? Comments);

        private async Task<Dictionary<int, Stats>> AttendanceStatsAsync(List<int> employeeIds, int year, int month)
        {
            var from = new DateOnly(year, month, 1);
            var to = from.AddMonths(1).AddDays(-1);
            var today = DateOnly.FromDateTime(GetToday());
            var end = today < to ? today : to;

            // Query attendance records for the target month
            var monthRows = await _db.AttendanceDay.AsNoTracking()
                .Where(d => employeeIds.Contains(d.EmployeeId) && d.Date >= from && d.Date <= to)
                .Select(d => new { d.EmployeeId, d.Date, d.CheckInAt, d.CheckOutAt, d.WorkedMinutes, d.LateMinutes, d.Status, d.AutoClosed })
                .ToListAsync();

            // Query company holidays for the target month
            var holidayRows = await _db.Holiday.AsNoTracking()
                .Where(h => h.Date >= from && h.Date <= to)
                .Select(h => h.Date)
                .ToListAsync();
            var holidaySet = new HashSet<DateOnly>(holidayRows);

            var dict = new Dictionary<int, Stats>();

            foreach (var empId in employeeIds)
            {
                var empRows = monthRows.Where(r => r.EmployeeId == empId).ToList();

                // ONLY count completed days (where CheckOutAt is not null) in scoring
                var completedRows = empRows.Where(r => r.CheckOutAt != null).ToList();
                int completedDays = completedRows.Count;
                double presentDays = completedRows.Sum(x => x.Status == AssetManagement.Dto.Modules.Attendance.AttendanceStatus.HalfDay || x.Status == AssetManagement.Dto.Modules.Attendance.AttendanceStatus.Incomplete || x.AutoClosed ? 0.5 : 1.0);
                int workedMinutes = completedRows.Sum(x => x.WorkedMinutes);
                int lateDays = completedRows.Count(x => x.LateMinutes > 0);

                // If today has completed checkout, include today in elapsed working days;
                // otherwise (in-progress check-in or not yet checked in), exclude today from elapsed working days until checkout.
                bool isTodayCompleted = empRows.Any(r => r.Date == today && r.CheckOutAt != null);
                var effectiveEnd = (today <= to && !isTodayCompleted) ? today.AddDays(-1) : end;

                // Calculate working days elapsed up to effectiveEnd (Mon-Fri excluding holidays, plus any worked weekend days)
                int expectedWorkingDays = 0;
                if (effectiveEnd >= from)
                {
                    for (var d = from; d <= effectiveEnd; d = d.AddDays(1))
                    {
                        bool isWeekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                        bool isHoliday = holidaySet.Contains(d);
                        bool hasWorkedWeekend = isWeekend && completedRows.Any(r => r.Date == d);

                        if ((!isWeekend && !isHoliday) || hasWorkedWeekend)
                        {
                            expectedWorkingDays++;
                        }
                    }
                }

                dict[empId] = new Stats(
                    PresentDays: presentDays,
                    WorkedMinutes: workedMinutes,
                    LateDays: lateDays,
                    ExpectedDays: expectedWorkingDays,
                    CompletedDays: completedDays);
            }

            return dict;
        }

        private sealed record Stats(double PresentDays, int WorkedMinutes, int LateDays, int ExpectedDays, int CompletedDays);

        private async Task<Dictionary<int, FeedbackSummary>> FeedbackAsync(List<int> employeeIds, string period)
        {
            var rows = await _db.PerformanceFeedback.AsNoTracking()
                .Where(f => employeeIds.Contains(f.EmployeeId) && f.Period == period)
                .Select(f => new { f.EmployeeId, f.Rating, f.Comments, f.UpdatedAt })
                .ToListAsync();

            // Average the ratings for the period; take the most recent comment.
            return rows
                .GroupBy(f => f.EmployeeId)
                .ToDictionary(g => g.Key, g => new FeedbackSummary(
                    Rating: (int)System.Math.Round(g.Average(x => x.Rating)),
                    Comments: g.OrderByDescending(x => x.UpdatedAt).First().Comments));
        }

        private static Stats EmptyStats(int year, int month) => new(0.0, 0, 0, 0, 0);

        private static string Period(int year, int month) => $"{year:D4}-{month:D2}";

        private static string NormalizePeriod(string? period)
        {
            if (!string.IsNullOrWhiteSpace(period) &&
                System.Text.RegularExpressions.Regex.IsMatch(period, @"^\d{4}-\d{2}$"))
                return period;
            var now = DateTime.Today;
            return Period(now.Year, now.Month);
        }

        private sealed record YearlyEmployeeSummary(
            int Score,
            string Level,
            int MonthsCounted,
            bool HasData,
            int? BestMonth,
            string? BestMonthName,
            int? BestScore,
            List<MonthlyScoreItem> MonthlyScores
        );

        private YearlyEmployeeSummary EmptyYearlySummary(int year)
        {
            var countingStartDate = YearlyCountingStartDate;
            var today = DateOnly.FromDateTime(GetToday());

            var emptyScores = Enumerable.Range(1, 12).Select(m =>
            {
                var from = new DateOnly(year, m, 1);
                string note;
                if (from < countingStartDate)
                    note = "Before attendance tracking started";
                else if (year > today.Year || (year == today.Year && m > today.Month))
                    note = "Future month";
                else
                    note = "No active attendance recorded";

                return new MonthlyScoreItem
                {
                    Month = m,
                    MonthName = System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m),
                    Score = null,
                    PerformanceLevel = null,
                    AttendancePercentage = 0,
                    AverageWorkingHours = 0,
                    HasData = false,
                    Note = note
                };
            }).ToList();

            return new YearlyEmployeeSummary(0, "No data yet", 0, false, null, null, null, emptyScores);
        }

        /// <summary>
        /// Computes yearly performance summaries for employees using batched queries.
        /// Reuses Compute() for each month to guarantee identical scoring rules.
        /// </summary>
        private async Task<Dictionary<int, YearlyEmployeeSummary>> YearlySummariesAsync(
            List<(int Id, DateTime? DateOfJoin)> employees, int year)
        {
            var dict = new Dictionary<int, YearlyEmployeeSummary>();
            if (employees.Count == 0) return dict;

            var employeeIds = employees.Select(e => e.Id).ToList();
            var joinMap = employees.ToDictionary(e => e.Id, e => e.DateOfJoin);

            var today = DateOnly.FromDateTime(GetToday());
            var countingStartDate = YearlyCountingStartDate;
            var yearFrom = new DateOnly(year, 1, 1);
            var yearTo = new DateOnly(year, 12, 31);

            // 1. Batch query: All attendance records for the entire year
            var allYearAttendance = await _db.AttendanceDay.AsNoTracking()
                .Where(d => employeeIds.Contains(d.EmployeeId) && d.Date >= yearFrom && d.Date <= yearTo)
                .Select(d => new { d.EmployeeId, d.Date, d.CheckInAt, d.CheckOutAt, d.WorkedMinutes, d.LateMinutes, d.Status, d.AutoClosed })
                .ToListAsync();

            // 2. Batch query: All company holidays for the entire year
            var allYearHolidays = await _db.Holiday.AsNoTracking()
                .Where(h => h.Date >= yearFrom && h.Date <= yearTo)
                .Select(h => h.Date)
                .ToListAsync();
            var holidaySet = new HashSet<DateOnly>(allYearHolidays);

            // 3. Batch query: All performance feedback for all 12 periods of the year
            var yearPeriods = Enumerable.Range(1, 12).Select(m => Period(year, m)).ToList();
            var allYearFeedback = await _db.PerformanceFeedback.AsNoTracking()
                .Where(f => employeeIds.Contains(f.EmployeeId) && yearPeriods.Contains(f.Period))
                .Select(f => new { f.EmployeeId, f.Period, f.Rating, f.Comments, f.UpdatedAt })
                .ToListAsync();

            // Group feedback by (EmployeeId, Period) -> average rating
            var feedbackMap = allYearFeedback
                .GroupBy(f => (f.EmployeeId, f.Period))
                .ToDictionary(
                    g => g.Key,
                    g => (int)Math.Round(g.Average(x => x.Rating))
                );

            // Calculate standard working days elapsed in the current month so far (Mon-Fri excluding holidays)
            int currentMonthWorkingDaysElapsed = 0;
            if (year == today.Year)
            {
                var curMonthStart = new DateOnly(today.Year, today.Month, 1);
                for (var d = curMonthStart; d <= today; d = d.AddDays(1))
                {
                    bool isWeekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                    bool isHoliday = holidaySet.Contains(d);
                    if (!isWeekend && !isHoliday)
                    {
                        currentMonthWorkingDaysElapsed++;
                    }
                }
            }
            bool isCurrentMonthEligible = currentMonthWorkingDaysElapsed >= 3;

            // Compute month-by-month for each employee
            foreach (var emp in employees)
            {
                var empId = emp.Id;
                var joinDate = joinMap.GetValueOrDefault(empId);
                DateOnly? joinDateOnly = joinDate.HasValue ? DateOnly.FromDateTime(joinDate.Value) : null;

                var empAttendance = allYearAttendance.Where(a => a.EmployeeId == empId).ToList();
                var monthlyScores = new List<MonthlyScoreItem>(12);

                for (int m = 1; m <= 12; m++)
                {
                    var monthName = System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m);
                    var from = new DateOnly(year, m, 1);
                    var to = from.AddMonths(1).AddDays(-1);

                    // Check if month starts before attendance tracking went live
                    if (from < countingStartDate)
                    {
                        monthlyScores.Add(new MonthlyScoreItem
                        {
                            Month = m,
                            MonthName = monthName,
                            Score = null,
                            PerformanceLevel = null,
                            AttendancePercentage = 0,
                            AverageWorkingHours = 0,
                            HasData = false,
                            Note = "Before attendance tracking started"
                        });
                        continue;
                    }

                    // Determine calendar eligibility of this month
                    bool isEligible;
                    if (year > today.Year)
                    {
                        isEligible = false; // future year
                    }
                    else if (year == today.Year)
                    {
                        if (m > today.Month)
                            isEligible = false; // future month
                        else if (m == today.Month)
                            isEligible = isCurrentMonthEligible; // current month requires >= 3 working days elapsed
                        else
                            isEligible = true; // completed past month in current year
                    }
                    else
                    {
                        isEligible = true; // completed past year
                    }

                    // If month is not eligible, mark as no data
                    if (!isEligible)
                    {
                        bool isFuture = (year > today.Year) || (year == today.Year && m > today.Month);
                        monthlyScores.Add(new MonthlyScoreItem
                        {
                            Month = m,
                            MonthName = monthName,
                            Score = null,
                            PerformanceLevel = null,
                            AttendancePercentage = 0,
                            AverageWorkingHours = 0,
                            HasData = false,
                            Note = isFuture ? "Future month" : "No active attendance recorded"
                        });
                        continue;
                    }

                    // Mid-year joiner check: if employee joined after this month ended, they had 0 expected days
                    if (joinDateOnly.HasValue && joinDateOnly.Value > to)
                    {
                        monthlyScores.Add(new MonthlyScoreItem
                        {
                            Month = m,
                            MonthName = monthName,
                            Score = null,
                            PerformanceLevel = null,
                            AttendancePercentage = 0,
                            AverageWorkingHours = 0,
                            HasData = false,
                            Note = "No active attendance recorded"
                        });
                        continue;
                    }

                    // Compute attendance facts for this month
                    var empFrom = (joinDateOnly.HasValue && joinDateOnly.Value > from) ? joinDateOnly.Value : from;
                    var end = today < to ? today : to;

                    var empMonthRows = empAttendance.Where(r => r.Date >= from && r.Date <= to).ToList();
                    var completedRows = empMonthRows.Where(r => r.CheckOutAt != null).ToList();

                    double presentDays = completedRows.Sum(x =>
                        x.Status == AssetManagement.Dto.Modules.Attendance.AttendanceStatus.HalfDay ||
                        x.Status == AssetManagement.Dto.Modules.Attendance.AttendanceStatus.Incomplete ||
                        x.AutoClosed ? 0.5 : 1.0);
                    int workedMinutes = completedRows.Sum(x => x.WorkedMinutes);
                    int lateDays = completedRows.Count(x => x.LateMinutes > 0);

                    bool isTodayCompleted = empMonthRows.Any(r => r.Date == today && r.CheckOutAt != null);
                    var effectiveEnd = (today <= to && !isTodayCompleted) ? today.AddDays(-1) : end;

                    int expectedWorkingDays = 0;
                    if (effectiveEnd >= empFrom)
                    {
                        for (var d = empFrom; d <= effectiveEnd; d = d.AddDays(1))
                        {
                            bool isWeekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                            bool isHoliday = holidaySet.Contains(d);
                            bool hasWorkedWeekend = isWeekend && completedRows.Any(r => r.Date == d);

                            if ((!isWeekend && !isHoliday) || hasWorkedWeekend)
                            {
                                expectedWorkingDays++;
                            }
                        }
                    }

                    // If expectedWorkingDays == 0, skip month (no data)
                    if (expectedWorkingDays == 0)
                    {
                        monthlyScores.Add(new MonthlyScoreItem
                        {
                            Month = m,
                            MonthName = monthName,
                            Score = null,
                            PerformanceLevel = null,
                            AttendancePercentage = 0,
                            AverageWorkingHours = 0,
                            HasData = false,
                            Note = "No active attendance recorded"
                        });
                        continue;
                    }

                    // Month has expected days: compute monthly score exactly as MonthlyLeaderboard does
                    var period = Period(year, m);
                    int? fbRating = feedbackMap.TryGetValue((empId, period), out var r) ? r : null;

                    var stats = new Stats(
                        PresentDays: presentDays,
                        WorkedMinutes: workedMinutes,
                        LateDays: lateDays,
                        ExpectedDays: expectedWorkingDays,
                        CompletedDays: completedRows.Count
                    );

                    var (mScore, mLevel, _, mAttPct, mAvgHours) = Compute(stats, fbRating);

                    monthlyScores.Add(new MonthlyScoreItem
                    {
                        Month = m,
                        MonthName = monthName,
                        Score = mScore,
                        PerformanceLevel = mLevel,
                        AttendancePercentage = mAttPct,
                        AverageWorkingHours = mAvgHours,
                        HasData = true
                    });
                }

                // Calculate yearly average from counted months
                var countable = monthlyScores.Where(x => x.HasData && x.Score.HasValue).ToList();
                if (countable.Count > 0)
                {
                    int yearlyScore = (int)Math.Round(countable.Average(x => x.Score!.Value));
                    string level = yearlyScore >= 80 ? "Excellent" : yearlyScore >= 60 ? "Good" : yearlyScore >= 40 ? "Average" : "Poor";
                    var best = countable.OrderByDescending(x => x.Score!.Value).ThenBy(x => x.Month).First();

                    dict[empId] = new YearlyEmployeeSummary(
                        Score: yearlyScore,
                        Level: level,
                        MonthsCounted: countable.Count,
                        HasData: true,
                        BestMonth: best.Month,
                        BestMonthName: best.MonthName,
                        BestScore: best.Score,
                        MonthlyScores: monthlyScores
                    );
                }
                else
                {
                    dict[empId] = new YearlyEmployeeSummary(
                        Score: 0,
                        Level: "No data yet",
                        MonthsCounted: 0,
                        HasData: false,
                        BestMonth: null,
                        BestMonthName: null,
                        BestScore: null,
                        MonthlyScores: monthlyScores
                    );
                }
            }

            return dict;
        }

        /// <summary>
        /// The single scoring rule. Returns the score, its band, the factor breakdown, and the two
        /// headline metrics the leaderboard card shows.
        /// </summary>
        private static (int Score, string Level, List<PerformanceFactor> Factors, int AttPct, double AvgHours)
            Compute(Stats s, int? feedbackRating)
        {
            int attPct = s.ExpectedDays > 0
                ? (int)System.Math.Min(100, System.Math.Round(s.PresentDays * 100.0 / s.ExpectedDays))
                : 0;
            double avgHours = s.CompletedDays > 0
                ? System.Math.Round(s.WorkedMinutes / 60.0 / (double)s.CompletedDays, 1)
                : 0;

            int attendancePts = (int)System.Math.Round(attPct / 100.0 * 40);
            int hoursPts = (int)System.Math.Round(System.Math.Min(avgHours / 8.0, 1.0) * 30);

            // Punctuality points based on late check-ins vs completed present days (Option B)
            double lateRatio = s.PresentDays > 0 ? System.Math.Min((double)s.LateDays / s.PresentDays, 1.0) : 0;
            int punctualityPts = s.PresentDays > 0
                ? (int)System.Math.Round(15 * (1 - lateRatio))
                : 0;

            // Manager feedback points default to 0 (no unearned neutral credit) when feedbackRating is null
            int feedbackPts = feedbackRating.HasValue
                ? (int)System.Math.Round(feedbackRating.Value / 100.0 * 15)
                : 0;

            var factors = new List<PerformanceFactor>
            {
                new() { Name = "Attendance Percentage", PointsEarned = attendancePts, MaxPoints = 40,
                        FactorRatio = s.ExpectedDays > 0 ? Math.Min(1.0, s.PresentDays / s.ExpectedDays) : 0.0,
                        ActualValue = $"{attPct}% ({s.PresentDays:0.#}/{s.ExpectedDays} days present)",
                        Description = $"Present and checked out on {s.PresentDays:0.#} of {s.ExpectedDays} working days elapsed this month." },
                new() { Name = "Working Hours", PointsEarned = hoursPts, MaxPoints = 30,
                        FactorRatio = Math.Min(1.0, avgHours / 8.0),
                        ActualValue = $"{avgHours:0.0} hrs/day",
                        Description = "Average hours worked per completed day, measured against an 8-hour day." },
                new() { Name = "Late Arrivals", PointsEarned = punctualityPts, MaxPoints = 15,
                        FactorRatio = lateRatio,
                        ActualValue = s.PresentDays > 0 ? $"{s.LateDays}/{s.PresentDays:0.#} days late" : "No completed attendance",
                        Description = s.PresentDays > 0 ? $"{s.LateDays} late arrivals out of {s.PresentDays:0.#} completed present days." : "Punctuality points apply once completed attendance is recorded." },
                new() { Name = "Manager Feedback", PointsEarned = feedbackPts, MaxPoints = 15,
                        FactorRatio = feedbackRating.HasValue ? Math.Min(1.0, feedbackRating.Value / 100.0) : 0.0,
                        ActualValue = feedbackRating.HasValue ? $"{feedbackRating.Value}/100" : "No feedback",
                        Description = feedbackRating.HasValue ? "Latest manager rating for the month." : "No manager feedback submitted for this period yet." },
            };

            int score = factors.Sum(f => f.PointsEarned);
            string level = score >= 80 ? "Excellent" : score >= 60 ? "Good" : score >= 40 ? "Average" : "Poor";
            return (score, level, factors, attPct, avgHours);
        }
    }
}
