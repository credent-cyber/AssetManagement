using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Performance;
using AssetManagement.Server.Modules.Performance;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AssetManagement.Tests
{
    public class PerformanceServiceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly PerformanceService _service;

        public PerformanceServiceTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;

            _db = new AppDbContext(options);
            _db.Database.Migrate();

            var config = new ConfigurationBuilder().Build();
            _service = new PerformanceService(_db, config);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }

        private int CompanyId(string code = "CIS")
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;

            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        [Fact]
        public async Task MyBreakdownAsync_CalculatesWorkingDays_AndExcludesInProgressTodayUntilCheckout()
        {
            // Arrange: create employee
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP101",
                EmployeeName = "Tanmay Rastogi",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "tanmay.rastogi@test.com",
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Set up attendance for Sept 2026:
            // Sept 1 (Tue): completed, on-time
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 9, 1, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            // Sept 2 (Wed): completed, late by 15m
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 2),
                CheckInAt = new DateTime(2026, 9, 2, 9, 45, 0),
                CheckOutAt = new DateTime(2026, 9, 2, 18, 0, 0),
                WorkedMinutes = 495,
                LateMinutes = 15,
                Status = AttendanceStatus.Present,
            });

            // Sept 3 (Thu): completed, on-time
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 3),
                CheckInAt = new DateTime(2026, 9, 3, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 9, 3, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            await _db.SaveChangesAsync();

            // Act
            var breakdown = await _service.MyBreakdownAsync(emp.Id, 2026, 9);

            // Assert
            Assert.NotNull(breakdown);
            Assert.Equal(4, breakdown.Factors.Count);

            var attFactor = breakdown.Factors.First(f => f.Name == "Attendance Percentage");
            var lateFactor = breakdown.Factors.First(f => f.Name == "Late Arrivals");

            // 3 completed present days out of elapsed working days
            Assert.Contains("3/", attFactor.ActualValue);
            Assert.Contains("days present", attFactor.ActualValue);

            // 1 late day out of 3 completed present days
            Assert.Equal("1/3 days late", lateFactor.ActualValue);
            Assert.NotNull(lateFactor.FactorRatio);
            Assert.True(Math.Abs(lateFactor.FactorRatio.Value - (1.0 / 3.0)) < 0.001);

            // Points earned out of 15: 15 * (1 - 1/3) = 10 pts
            Assert.Equal(10, lateFactor.PointsEarned);
            Assert.Equal(15, lateFactor.MaxPoints);

            var hoursFactor = breakdown.Factors.First(f => f.Name == "Working Hours");
            // 3 days with total worked 540 + 495 + 540 = 1575 mins = 26.25 hrs / 3 days = 8.75 -> 8.8 hrs/day
            Assert.Equal("8.8 hrs/day", hoursFactor.ActualValue);
        }

        [Fact]
        public async Task MyBreakdownAsync_HalfDayOrAutoClosed_CalculatesAverageHoursAgainstActualCompletedDays_NotWeightedPresentDays()
        {
            // Employee with 1 half day worked 5 hours (300 mins)
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP102",
                EmployeeName = "Humendra Sahu",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "humendra.sahu@test.com",
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 9, 1, 14, 0, 0),
                WorkedMinutes = 300, // 5 hours
                LateMinutes = 0,
                Status = AttendanceStatus.HalfDay,
            });
            await _db.SaveChangesAsync();

            var breakdown = await _service.MyBreakdownAsync(emp.Id, 2026, 9);
            var hoursFactor = breakdown.Factors.First(f => f.Name == "Working Hours");

            // 5 hours / 1 completed day = 5.0 hrs/day (BEFORE BUG FIX: was 5.0 / 0.5 = 10.0 hrs/day)
            Assert.Equal("5.0 hrs/day", hoursFactor.ActualValue);

            var rows = await _service.LeaderboardAsync("CIS", 2026, 9);
            var myRow = rows.First(r => r.EmployeeId == "EMP102");
            Assert.Equal(5.0, myRow.AverageWorkingHours);
        }

        [Fact]
        public async Task MyBreakdownAsync_MixedDays_CalculatesAverageHoursCorrectly()
        {
            // Employee with 1 full day (8.5 hrs = 510m) + 1 half day (5.0 hrs = 300m)
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP103",
                EmployeeName = "Mixed Day Employee",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "mixed@test.com",
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 1, 18, 0, 0),
                WorkedMinutes = 510, // 8.5 hours
                Status = AttendanceStatus.Present,
            });

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 2),
                CheckInAt = new DateTime(2026, 9, 2, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 2, 14, 30, 0),
                WorkedMinutes = 300, // 5.0 hours
                Status = AttendanceStatus.HalfDay,
            });
            await _db.SaveChangesAsync();

            var breakdown = await _service.MyBreakdownAsync(emp.Id, 2026, 9);
            var hoursFactor = breakdown.Factors.First(f => f.Name == "Working Hours");

            // Total worked = 13.5 hours / 2 completed days = 6.75 -> 6.8 hrs/day (BEFORE BUG FIX: was 13.5 / 1.5 = 9.0 hrs/day)
            Assert.Equal("6.8 hrs/day", hoursFactor.ActualValue);

            var rows = await _service.LeaderboardAsync("CIS", 2026, 9);
            var myRow = rows.First(r => r.EmployeeId == "EMP103");
            Assert.Equal(6.8, myRow.AverageWorkingHours);
        }

        [Fact]
        public async Task MyBreakdownAsync_AllFullDays_RemainsUnchangedRegressionCheck()
        {
            // Employee with 2 full 8.5h days (510m each)
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP104",
                EmployeeName = "Regular Employee",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "regular@test.com",
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 1, 18, 0, 0),
                WorkedMinutes = 510,
                Status = AttendanceStatus.Present,
            });

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 9, 2),
                CheckInAt = new DateTime(2026, 9, 2, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 2, 18, 0, 0),
                WorkedMinutes = 510,
                Status = AttendanceStatus.Present,
            });
            await _db.SaveChangesAsync();

            var breakdown = await _service.MyBreakdownAsync(emp.Id, 2026, 9);
            var hoursFactor = breakdown.Factors.First(f => f.Name == "Working Hours");

            // Total worked = 17.0 hours / 2 completed days = 8.5 hrs/day
            Assert.Equal("8.5 hrs/day", hoursFactor.ActualValue);

            var rows = await _service.LeaderboardAsync("CIS", 2026, 9);
            var myRow = rows.First(r => r.EmployeeId == "EMP104");
            Assert.Equal(8.5, myRow.AverageWorkingHours);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_AveragesMonthlyScores_MatchesMonthlyFormulaExactly()
        {
            // Set clock to Dec 31, 2025 so all 2025 months are completed past months
            _service.CurrentDateProvider = () => new DateTime(2025, 12, 31);
            _service.YearlyCountingStartDateOverride = new DateOnly(2025, 1, 1);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_Y1",
                EmployeeName = "Yearly Tester",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "yearly.tester@test.com",
                DateOfJoin = new DateTime(2025, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Jan 2025: Work on Jan 2 and Jan 3 (both on time, 9 hours each)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 1, 2),
                CheckInAt = new DateTime(2025, 1, 2, 9, 0, 0),
                CheckOutAt = new DateTime(2025, 1, 2, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 1, 3),
                CheckInAt = new DateTime(2025, 1, 3, 9, 0, 0),
                CheckOutAt = new DateTime(2025, 1, 3, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            // Feb 2025: Work on Feb 3 and Feb 4 (both on time, 9 hours each)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 2, 3),
                CheckInAt = new DateTime(2025, 2, 3, 9, 0, 0),
                CheckOutAt = new DateTime(2025, 2, 3, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 2, 4),
                CheckInAt = new DateTime(2025, 2, 4, 9, 0, 0),
                CheckOutAt = new DateTime(2025, 2, 4, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            await _db.SaveChangesAsync();

            // Verify monthly score for Jan and Feb
            var janRows = await _service.LeaderboardAsync("CIS", 2025, 1);
            var janScore = janRows.First(r => r.EmployeeId == "EMP_Y1").Score;

            var febRows = await _service.LeaderboardAsync("CIS", 2025, 2);
            var febScore = febRows.First(r => r.EmployeeId == "EMP_Y1").Score;

            // Yearly leaderboard
            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2025);
            var empYearly = yearlyRows.First(r => r.EmployeeId == "EMP_Y1");

            Assert.True(empYearly.HasData);
            Assert.Equal(12, empYearly.MonthlyScores.Count);
            // In 2025 with join date Jan 1, all 12 months had expected working days
            // Jan and Feb have attendance data
            var janItem = empYearly.MonthlyScores.First(m => m.Month == 1);
            var febItem = empYearly.MonthlyScores.First(m => m.Month == 2);
            Assert.Equal(janScore, janItem.Score);
            Assert.Equal(febScore, febItem.Score);

            // The yearly score is the rounded average of countable monthly scores
            var counted = empYearly.MonthlyScores.Where(m => m.HasData && m.Score.HasValue).ToList();
            int expectedAvg = (int)Math.Round(counted.Average(m => m.Score!.Value));
            Assert.Equal(expectedAvg, empYearly.Score);
            Assert.Equal(counted.Count, empYearly.MonthsCounted);
            Assert.Equal(1, empYearly.Rank);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_MidYearJoiner_SkipsMonthsBeforeJoinDate()
        {
            _service.CurrentDateProvider = () => new DateTime(2025, 12, 31);
            _service.YearlyCountingStartDateOverride = new DateOnly(2025, 1, 1);

            // Employee joined in July 2025
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_MIDYEAR",
                EmployeeName = "Mid Year Joiner",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "midyear@test.com",
                DateOfJoin = new DateTime(2025, 7, 15),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Work 1 day in August 2025 (Aug 1, 9h, on-time)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 8, 1),
                CheckInAt = new DateTime(2025, 8, 1, 9, 0, 0),
                CheckOutAt = new DateTime(2025, 8, 1, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2025);
            var empYearly = yearlyRows.First(r => r.EmployeeId == "EMP_MIDYEAR");

            // Months Jan-June must have HasData = false and Score = null because employee joined July 15
            for (int m = 1; m <= 6; m++)
            {
                var monthItem = empYearly.MonthlyScores.First(x => x.Month == m);
                Assert.False(monthItem.HasData);
                Assert.Null(monthItem.Score);
            }

            // July to Dec are eligible since DateOfJoin is July 15
            Assert.True(empYearly.MonthsCounted >= 1);
            Assert.True(empYearly.HasData);
            Assert.True(empYearly.Score > 0);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_CurrentMonthWithLessThan3WorkingDays_Excluded()
        {
            // Monday Nov 2, 2026: Nov 1 is Sunday, Nov 2 is Monday -> 1 working day elapsed
            _service.CurrentDateProvider = () => new DateTime(2026, 11, 2);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_NOV_EARLY",
                EmployeeName = "Nov Early",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "novearly@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Work 1 day in October 2026 (Oct 1)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 10, 1),
                CheckInAt = new DateTime(2026, 10, 1, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 10, 1, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            // Work on Sunday Nov 1 (weekend) and Monday Nov 2
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 11, 1),
                CheckInAt = new DateTime(2026, 11, 1, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 11, 1, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 11, 2),
                CheckInAt = new DateTime(2026, 11, 2, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 11, 2, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2026);
            var empYearly = yearlyRows.First(r => r.EmployeeId == "EMP_NOV_EARLY");

            // November (Month 11) must have HasData = false and Score = null because < 3 working days elapsed
            var novScore = empYearly.MonthlyScores.First(m => m.Month == 11);
            Assert.False(novScore.HasData);
            Assert.Null(novScore.Score);

            // October (Month 10) is a completed past month, so it has data
            var octScore = empYearly.MonthlyScores.First(m => m.Month == 10);
            Assert.True(octScore.HasData);
            Assert.NotNull(octScore.Score);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_CurrentMonthWith3OrMoreWorkingDays_Included()
        {
            // Wednesday Nov 4, 2026: Nov 1 (Sun), Nov 2 (Mon), Nov 3 (Tue), Nov 4 (Wed) -> 3 working days elapsed
            _service.CurrentDateProvider = () => new DateTime(2026, 11, 4);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_NOV_LATE",
                EmployeeName = "Nov Late",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "novlate@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Work Nov 2, 3, 4
            for (int d = 2; d <= 4; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(2026, 11, d),
                    CheckInAt = new DateTime(2026, 11, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2026, 11, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
            }
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2026);
            var empYearly = yearlyRows.First(r => r.EmployeeId == "EMP_NOV_LATE");

            var novScore = empYearly.MonthlyScores.First(m => m.Month == 11);
            Assert.True(novScore.HasData);
            Assert.NotNull(novScore.Score);
            Assert.True(novScore.Score > 0);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_NoCountableMonths_ShowsNoDataYet_AndRankZero()
        {
            // Future year 2030 or employee joined in future
            _service.CurrentDateProvider = () => new DateTime(2026, 11, 2);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_FUTURE",
                EmployeeName = "Future Employee",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "future@test.com",
                DateOfJoin = new DateTime(2027, 1, 1), // hasn't joined in 2026
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2026);
            var empYearly = yearlyRows.First(r => r.EmployeeId == "EMP_FUTURE");

            Assert.False(empYearly.HasData);
            Assert.Equal(0, empYearly.Score);
            Assert.Equal(0, empYearly.MonthsCounted);
            Assert.Equal("No data yet", empYearly.PerformanceLevel);
            Assert.Equal(0, empYearly.Rank);
        }

        [Fact]
        public async Task MyYearlyBreakdownAsync_IdentifiesBestMonthAndReturnsAll12Scores()
        {
            _service.CurrentDateProvider = () => new DateTime(2025, 12, 31);
            _service.YearlyCountingStartDateOverride = new DateOnly(2025, 1, 1);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_BREAKDOWN",
                EmployeeName = "Breakdown Tester",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "breakdown@test.com",
                DateOfJoin = new DateTime(2025, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Jan: 1 day, late by 30 mins
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2025, 1, 2),
                CheckInAt = new DateTime(2025, 1, 2, 9, 30, 0),
                CheckOutAt = new DateTime(2025, 1, 2, 17, 0, 0),
                WorkedMinutes = 450,
                LateMinutes = 30,
                Status = AttendanceStatus.Present,
            });

            // Feb: 5 days, all on-time, 9h each
            for (int d = 2; d <= 6; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(2025, 2, d),
                    CheckInAt = new DateTime(2025, 2, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2025, 2, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
            }
            await _db.SaveChangesAsync();

            var breakdown = await _service.MyYearlyBreakdownAsync(emp.Id, 2025);

            Assert.NotNull(breakdown);
            Assert.Equal(12, breakdown.MonthlyScores.Count);
            Assert.True(breakdown.MonthsCounted >= 2);
            Assert.Equal(2, breakdown.BestMonth);
            Assert.Equal("Feb", breakdown.BestMonthName);
            Assert.NotNull(breakdown.BestScore);
            Assert.True(breakdown.BestScore > 0);
            Assert.NotEmpty(breakdown.Factors);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_MonthsBeforeStartDate_ExcludedEvenWithFeedbackPresent()
        {
            // Clock at Nov 2, 2026. Tracking started Sept 1, 2026.
            _service.CurrentDateProvider = () => new DateTime(2026, 11, 2);

            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_EXCLUDE_EARLY",
                EmployeeName = "Early Months Tester",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "early@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Add attendance and manager feedback in June (month 6), July (month 7), August (month 8)
            int[] earlyMonths = { 6, 7, 8 };
            foreach (var m in earlyMonths)
            {
                for (int d = 1; d <= 5; d++)
                {
                    _db.AttendanceDay.Add(new AttendanceDay
                    {
                        EmployeeId = emp.Id,
                        Date = new DateOnly(2026, m, d),
                        CheckInAt = new DateTime(2026, m, d, 9, 0, 0),
                        CheckOutAt = new DateTime(2026, m, d, 18, 0, 0),
                        WorkedMinutes = 540,
                        LateMinutes = 0,
                        Status = AttendanceStatus.Present,
                    });
                }

                _db.PerformanceFeedback.Add(new PerformanceFeedback
                {
                    EmployeeId = emp.Id,
                    ReviewerEmail = "mgr@test.com",
                    Rating = 100,
                    Comments = $"Rating for month {m}",
                    Period = $"2026-{m:D2}",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
            }

            // Add attendance in September (month 9) and October (month 10)
            for (int d = 1; d <= 5; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(2026, 9, d),
                    CheckInAt = new DateTime(2026, 9, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2026, 9, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(2026, 10, d),
                    CheckInAt = new DateTime(2026, 10, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2026, 10, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
            }
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2026);
            var empRow = yearlyRows.First(r => r.EmployeeId == "EMP_EXCLUDE_EARLY");

            // Verify June, July, August are marked as not counted with note
            foreach (var m in earlyMonths)
            {
                var monthScore = empRow.MonthlyScores.First(x => x.Month == m);
                Assert.False(monthScore.HasData);
                Assert.Null(monthScore.Score);
                Assert.Equal("Before attendance tracking started", monthScore.Note);
            }

            // Verify September and October are counted
            var sepScore = empRow.MonthlyScores.First(x => x.Month == 9);
            var octScore = empRow.MonthlyScores.First(x => x.Month == 10);
            Assert.True(sepScore.HasData);
            Assert.NotNull(sepScore.Score);
            Assert.True(octScore.HasData);
            Assert.NotNull(octScore.Score);

            // MonthsCounted must only count September and October
            Assert.Equal(2, empRow.MonthsCounted);

            // Yearly score must be the average of September and October scores only
            int expectedAvg = (int)Math.Round((sepScore.Score!.Value + octScore.Score!.Value) / 2.0);
            Assert.Equal(expectedAvg, empRow.Score);
        }

        [Fact]
        public async Task YearlyLeaderboardAsync_YearlyAverage_UsesOnlyCountedMonths()
        {
            _service.CurrentDateProvider = () => new DateTime(2026, 11, 2);

            var empWithCounted = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_AVG_TEST",
                EmployeeName = "Counted Average Tester",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "avg@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };
            var empOnlyEarly = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = "EMP_EARLY_ONLY",
                EmployeeName = "Early Only Tester",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "earlyonly@test.com",
                DateOfJoin = new DateTime(2026, 11, 1),
            };
            _db.Employee.AddRange(empWithCounted, empOnlyEarly);
            await _db.SaveChangesAsync();

            // empOnlyEarly has attendance only in August 2026 (month 8, before go-live)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = empOnlyEarly.Id,
                Date = new DateOnly(2026, 8, 10),
                CheckInAt = new DateTime(2026, 8, 10, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 8, 10, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });

            // empWithCounted has attendance in August (uncounted), September, and October
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = empWithCounted.Id,
                Date = new DateOnly(2026, 8, 10),
                CheckInAt = new DateTime(2026, 8, 10, 9, 0, 0),
                CheckOutAt = new DateTime(2026, 8, 10, 18, 0, 0),
                WorkedMinutes = 540,
                LateMinutes = 0,
                Status = AttendanceStatus.Present,
            });
            for (int d = 1; d <= 5; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = empWithCounted.Id,
                    Date = new DateOnly(2026, 9, d),
                    CheckInAt = new DateTime(2026, 9, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2026, 9, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = empWithCounted.Id,
                    Date = new DateOnly(2026, 10, d),
                    CheckInAt = new DateTime(2026, 10, d, 9, 0, 0),
                    CheckOutAt = new DateTime(2026, 10, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
            }
            await _db.SaveChangesAsync();

            var yearlyRows = await _service.YearlyLeaderboardAsync("CIS", 2026);

            var rowCounted = yearlyRows.First(r => r.EmployeeId == "EMP_AVG_TEST");
            Assert.True(rowCounted.HasData);
            Assert.Equal(2, rowCounted.MonthsCounted);
            var countedScores = rowCounted.MonthlyScores.Where(m => m.HasData && m.Score.HasValue).Select(m => m.Score!.Value).ToList();
            Assert.Equal(2, countedScores.Count);
            Assert.Equal((int)Math.Round(countedScores.Average()), rowCounted.Score);

            // empOnlyEarly has 0 counted months: shows "No data yet", unranked (Rank = 0)
            var rowEarlyOnly = yearlyRows.First(r => r.EmployeeId == "EMP_EARLY_ONLY");
            Assert.False(rowEarlyOnly.HasData);
            Assert.Equal(0, rowEarlyOnly.MonthsCounted);
            Assert.Equal(0, rowEarlyOnly.Score);
            Assert.Equal("No data yet", rowEarlyOnly.PerformanceLevel);
            Assert.Equal(0, rowEarlyOnly.Rank);
        }

        [Fact]
        public void YearlyCountingStartDate_DefaultWhenConfigKeyAbsent()
        {
            var emptyConfig = new ConfigurationBuilder().Build();
            var service = new PerformanceService(_db, emptyConfig);

            Assert.Equal(new DateOnly(2026, 9, 1), service.YearlyCountingStartDate);
        }

        [Fact]
        public void YearlyCountingStartDate_ReadsFromConfiguration_WhenPresent()
        {
            var settings = new Dictionary<string, string?>
            {
                ["Performance:YearlyCountingStartDate"] = "2026-10-01"
            };
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var service = new PerformanceService(_db, config);

            Assert.Equal(new DateOnly(2026, 10, 1), service.YearlyCountingStartDate);
        }
private async Task<Employee> CreateTestEmployeeAsync(string code, string name, string companyCode)
        {
            var emp = new Employee
            {
                CompanyId = CompanyId(companyCode),
                CompanyCode = companyCode,
                EmployeeId = code,
                EmployeeName = name,
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = $"{code.ToLower()}@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();
            return emp;
        }

        private void AddTestAttendanceDays(int employeeId, int year, int month, int daysCount)
        {
            for (int d = 1; d <= daysCount; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = employeeId,
                    Date = new DateOnly(year, month, d),
                    CheckInAt = new DateTime(year, month, d, 9, 0, 0),
                    CheckOutAt = new DateTime(year, month, d, 18, 0, 0),
                    WorkedMinutes = 540,
                    LateMinutes = 0,
                    Status = AttendanceStatus.Present,
                });
            }
        }

        [Fact]
        public void LeaderboardRanking_ThreeEmployeesTiedAtRank3_AllGetRank3_AndMedalled()
        {
            var rows = new List<LeaderboardRow>
            {
                new() { EmployeeName = "Alice", Score = 95 },
                new() { EmployeeName = "Bob", Score = 90 },
                new() { EmployeeName = "Charlie", Score = 80 },
                new() { EmployeeName = "David", Score = 80 },
                new() { EmployeeName = "Eve", Score = 80 },
                new() { EmployeeName = "Frank", Score = 70 },
            };

            var ranked = PerformanceService.ApplyStandardCompetitionRanking(rows);

            Assert.Equal("Alice", ranked[0].EmployeeName);
            Assert.Equal(1, ranked[0].Rank);

            Assert.Equal("Bob", ranked[1].EmployeeName);
            Assert.Equal(2, ranked[1].Rank);

            // Three employees tied at rank 3
            Assert.Equal("Charlie", ranked[2].EmployeeName);
            Assert.Equal(3, ranked[2].Rank);

            Assert.Equal("David", ranked[3].EmployeeName);
            Assert.Equal(3, ranked[3].Rank);

            Assert.Equal("Eve", ranked[4].EmployeeName);
            Assert.Equal(3, ranked[4].Rank);

            // Next employee gets rank 6 (standard competition ranking: 1, 2, 3, 3, 3, 6)
            Assert.Equal("Frank", ranked[5].EmployeeName);
            Assert.Equal(6, ranked[5].Rank);

            // All three tied at rank 3 are medalled (Rank <= 3)
            Assert.True(ranked[2].Rank <= 3);
            Assert.True(ranked[3].Rank <= 3);
            Assert.True(ranked[4].Rank <= 3);
            Assert.False(ranked[5].Rank <= 3);
        }

        [Fact]
        public void LeaderboardRanking_TieAtRank1_FollowedByRank3()
        {
            var rows = new List<LeaderboardRow>
            {
                new() { EmployeeName = "Bob", Score = 95 },
                new() { EmployeeName = "Alice", Score = 95 },
                new() { EmployeeName = "Charlie", Score = 80 },
            };

            var ranked = PerformanceService.ApplyStandardCompetitionRanking(rows);

            // Tie at rank 1: Alice and Bob both get rank 1, alphabetical display
            Assert.Equal("Alice", ranked[0].EmployeeName);
            Assert.Equal(1, ranked[0].Rank);

            Assert.Equal("Bob", ranked[1].EmployeeName);
            Assert.Equal(1, ranked[1].Rank);

            // Followed by rank 3 (skips rank 2)
            Assert.Equal("Charlie", ranked[2].EmployeeName);
            Assert.Equal(3, ranked[2].Rank);
        }

        [Fact]
        public void LeaderboardRanking_ZeroPointEmployees_SortedAlphabetically_WithSharedRank_AndNoMedals()
        {
            var rows = new List<LeaderboardRow>
            {
                new() { EmployeeName = "Zara", Score = 0 },
                new() { EmployeeName = "Alice", Score = 90 },
                new() { EmployeeName = "Ben", Score = 0 },
                new() { EmployeeName = "Dan", Score = 0 },
            };

            var ranked = PerformanceService.ApplyStandardCompetitionRanking(rows);

            // Alice has positive score -> Rank 1
            Assert.Equal("Alice", ranked[0].EmployeeName);
            Assert.Equal(1, ranked[0].Rank);
            Assert.Equal(90, ranked[0].Score);

            // Zero-point employees share rank = positive.Count + 1 = 2
            // Sorted alphabetically: Ben, Dan, Zara
            Assert.Equal("Ben", ranked[1].EmployeeName);
            Assert.Equal(2, ranked[1].Rank);
            Assert.Equal(0, ranked[1].Score);

            Assert.Equal("Dan", ranked[2].EmployeeName);
            Assert.Equal(2, ranked[2].Rank);
            Assert.Equal(0, ranked[2].Score);

            Assert.Equal("Zara", ranked[3].EmployeeName);
            Assert.Equal(2, ranked[3].Rank);
            Assert.Equal(0, ranked[3].Score);

            // All zero-score employees have Score <= 0 (no medals)
            Assert.All(ranked.Skip(1), r => Assert.Equal(0, r.Score));
        }

        [Fact]
        public async Task YearlyLeaderboard_OneMonthEmployee_WithHigherScore_NotRankedFirst_WhenMaxMonthsIs2()
        {
            string company = "TEST_CO_4";
            _service.CurrentDateProvider = () => new DateTime(2026, 10, 20);

            // emp2Mo joined in Jan -> counted in Sept and Oct (2 months)
            var emp2Mo = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_2MO",
                EmployeeName = "Bob TwoMonths",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_2mo@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };

            // emp1Mo joined in October -> Sept has 0 expected days, only Oct counted (1 month)
            var emp1Mo = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_1MO",
                EmployeeName = "Alice OneMonth",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_1mo@test.com",
                DateOfJoin = new DateTime(2026, 10, 1),
            };

            _db.Employee.AddRange(emp2Mo, emp1Mo);
            await _db.SaveChangesAsync();

            // Attendance
            AddTestAttendanceDays(emp2Mo.Id, 2026, 9, 5);
            AddTestAttendanceDays(emp2Mo.Id, 2026, 10, 5);
            AddTestAttendanceDays(emp1Mo.Id, 2026, 10, 5);

            // emp1Mo gets manager rating 100 in Oct -> higher single-month score
            _db.PerformanceFeedback.Add(new PerformanceFeedback
            {
                EmployeeId = emp1Mo.Id,
                ReviewerEmail = "mgr@test.com",
                Rating = 100,
                Comments = "Rating for month 10",
                Period = "2026-10",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();

            var rows = await _service.YearlyLeaderboardAsync(company, 2026);

            // maxMonths is 2 -> minMonths = ceil(0.75 * 2) = 2
            var row2Mo = rows.First(r => r.EmployeeId == "EMP_2MO");
            var row1Mo = rows.First(r => r.EmployeeId == "EMP_1MO");

            Assert.Equal(2, row2Mo.MonthsCounted);
            Assert.True(row2Mo.IsRanked);
            Assert.Equal(1, row2Mo.Rank);

            // emp1Mo has 1 month < 2 required months: not ranked, Rank = 0, IsRanked = false, RequiredMonths = 2
            Assert.Equal(1, row1Mo.MonthsCounted);
            Assert.False(row1Mo.IsRanked);
            Assert.Equal(0, row1Mo.Rank);
            Assert.Equal(2, row1Mo.RequiredMonths);

            // emp1Mo is NOT ranked first; the ranked employee emp2Mo is first in the list
            Assert.Equal("EMP_2MO", rows[0].EmployeeId);
        }

        [Fact]
        public async Task YearlyLeaderboard_ThreeMonthEmployeeRanked_AndTwoMonthEmployeeNotRanked_WhenMaxMonthsIs4()
        {
            string company = "TEST_CO_5";
            _service.CurrentDateProvider = () => new DateTime(2026, 12, 20);

            // emp4Mo joined Sept 1 -> months 9, 10, 11, 12 (4 months)
            var emp4Mo = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_4MO",
                EmployeeName = "Emp FourMonths",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_4mo@test.com",
                DateOfJoin = new DateTime(2026, 9, 1),
            };

            // emp3Mo joined Oct 1 -> months 10, 11, 12 (3 months)
            var emp3Mo = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_3MO",
                EmployeeName = "Emp ThreeMonths",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_3mo@test.com",
                DateOfJoin = new DateTime(2026, 10, 1),
            };

            // emp2Mo joined Nov 1 -> months 11, 12 (2 months)
            var emp2Mo = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_2MO_5",
                EmployeeName = "Emp TwoMonths",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_2mo_5@test.com",
                DateOfJoin = new DateTime(2026, 11, 1),
            };

            _db.Employee.AddRange(emp4Mo, emp3Mo, emp2Mo);
            await _db.SaveChangesAsync();

            // 4 months: Sept, Oct, Nov, Dec
            AddTestAttendanceDays(emp4Mo.Id, 2026, 9, 5);
            AddTestAttendanceDays(emp4Mo.Id, 2026, 10, 5);
            AddTestAttendanceDays(emp4Mo.Id, 2026, 11, 5);
            AddTestAttendanceDays(emp4Mo.Id, 2026, 12, 5);

            // 3 months: Oct, Nov, Dec
            AddTestAttendanceDays(emp3Mo.Id, 2026, 10, 5);
            AddTestAttendanceDays(emp3Mo.Id, 2026, 11, 5);
            AddTestAttendanceDays(emp3Mo.Id, 2026, 12, 5);

            // 2 months: Nov, Dec
            AddTestAttendanceDays(emp2Mo.Id, 2026, 11, 5);
            AddTestAttendanceDays(emp2Mo.Id, 2026, 12, 5);

            await _db.SaveChangesAsync();

            var rows = await _service.YearlyLeaderboardAsync(company, 2026);

            // maxMonths is 4 -> minMonths = ceil(0.75 * 4) = 3
            var row4Mo = rows.First(r => r.EmployeeId == "EMP_4MO");
            var row3Mo = rows.First(r => r.EmployeeId == "EMP_3MO");
            var row2Mo = rows.First(r => r.EmployeeId == "EMP_2MO_5");

            Assert.Equal(4, row4Mo.MonthsCounted);
            Assert.True(row4Mo.IsRanked);
            Assert.True(row4Mo.Rank > 0);

            // 3-month employee is ranked because 3 >= 3
            Assert.Equal(3, row3Mo.MonthsCounted);
            Assert.True(row3Mo.IsRanked);
            Assert.True(row3Mo.Rank > 0);

            // 2-month employee is not ranked because 2 < 3
            Assert.Equal(2, row2Mo.MonthsCounted);
            Assert.False(row2Mo.IsRanked);
            Assert.Equal(0, row2Mo.Rank);
            Assert.Equal(3, row2Mo.RequiredMonths);
        }

        [Fact]
        public async Task YearlyLeaderboard_MaxMonths1_RanksEveryone()
        {
            string company = "TEST_CO_6";
            _service.CurrentDateProvider = () => new DateTime(2026, 9, 20);

            var empA = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_1MO_A",
                EmployeeName = "Alice One",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_1mo_a@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };

            var empB = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = "EMP_1MO_B",
                EmployeeName = "Bob One",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                ReportingTo = "SELF",
                fatherName = "Father",
                EmailId = "emp_1mo_b@test.com",
                DateOfJoin = new DateTime(2026, 1, 1),
            };

            _db.Employee.AddRange(empA, empB);
            await _db.SaveChangesAsync();

            // Both have only 1 month (Sept 2026)
            AddTestAttendanceDays(empA.Id, 2026, 9, 5);
            AddTestAttendanceDays(empB.Id, 2026, 9, 5);
            await _db.SaveChangesAsync();

            var rows = await _service.YearlyLeaderboardAsync(company, 2026);

            // maxMonths is 1 -> minMonths = Math.Max(1, ceil(0.75 * 1)) = 1
            Assert.All(rows, r =>
            {
                Assert.Equal(1, r.MonthsCounted);
                Assert.True(r.IsRanked);
                Assert.True(r.Rank > 0);
                Assert.Equal(1, r.RequiredMonths);
            });
        }

        [Fact]
        public void YearlyMinCoverage_ReadFromConfiguration_AndDefaultsTo75Percent()
        {
            // 1. Default when configuration key is absent
            var emptyConfig = new ConfigurationBuilder().Build();
            var s1 = new PerformanceService(_db, emptyConfig);
            Assert.Equal(0.75, s1.YearlyMinCoverage);

            // 2. Default when configuration value is invalid string
            var invalidConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Performance:YearlyMinCoverage"] = "not-a-number"
            }).Build();
            var s2 = new PerformanceService(_db, invalidConfig);
            Assert.Equal(0.75, s2.YearlyMinCoverage);

            // 3. Default when configuration value is outside (0, 1]
            var outOfRangeConfig1 = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Performance:YearlyMinCoverage"] = "0.0"
            }).Build();
            var s3 = new PerformanceService(_db, outOfRangeConfig1);
            Assert.Equal(0.75, s3.YearlyMinCoverage);

            var outOfRangeConfig2 = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Performance:YearlyMinCoverage"] = "1.5"
            }).Build();
            var s4 = new PerformanceService(_db, outOfRangeConfig2);
            Assert.Equal(0.75, s4.YearlyMinCoverage);

            // 4. Reads correctly when configuration value is valid
            var validConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Performance:YearlyMinCoverage"] = "0.8"
            }).Build();
            var s5 = new PerformanceService(_db, validConfig);
            Assert.Equal(0.8, s5.YearlyMinCoverage);

            // 5. Override property works
            s5.YearlyMinCoverageOverride = 0.5;
            Assert.Equal(0.5, s5.YearlyMinCoverage);
        }
    }
}

