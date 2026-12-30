using System.Net.Http.Json;
using AssetManagement.Dto.Modules.Attendance;

namespace AssetManagement.Client.Modules.Attendance
{
    /// <summary>The attendance module's own HTTP client (not AppClient — see docs/Module-Convention.md).</summary>
    public class AttendanceClient
    {
        private readonly HttpClient _http;
        public AttendanceClient(HttpClient http) => _http = http;

        // --- consent (privacy) ---
        public sealed record ConsentStatus(bool Given, string? Version, DateTime? ConsentedAt);

        public async Task<bool> ConsentGivenAsync()
        {
            try
            {
                var s = await _http.GetFromJsonAsync<ConsentStatus>("api/Attendance/consent");
                return s?.Given ?? false;
            }
            catch { return false; }
        }

        public async Task<bool> GrantConsentAsync()
        {
            var r = await _http.PostAsJsonAsync("api/Attendance/consent", new { Version = "v1" });
            return r.IsSuccessStatusCode;
        }

        /// <summary>Builds the authorized photo URL (cookie-auth on the web) from a stored file name.</summary>
        public static string PhotoUrl(string? name) => string.IsNullOrWhiteSpace(name) ? "" : $"api/Attendance/photo/{name}";

        // --- self ---
        public async Task<AttendanceTodayDto?> TodayAsync()
        {
            var r = await _http.GetAsync("api/Attendance/today");
            return r.IsSuccessStatusCode ? await r.Content.ReadFromJsonAsync<AttendanceTodayDto>() : null;
        }

        public Task<AttendanceTodayDto?> CheckInAsync(PunchDto dto) => PunchAsync("check-in", dto);
        public Task<AttendanceTodayDto?> CheckOutAsync(PunchDto dto) => PunchAsync("check-out", dto);
        public Task<AttendanceTodayDto?> StartBreakAsync(PunchDto dto) => PunchAsync("break/start", dto);
        public Task<AttendanceTodayDto?> EndBreakAsync(PunchDto dto) => PunchAsync("break/end", dto);

        /// <summary>Returns the refreshed today view, or an error message.</summary>
        public async Task<(AttendanceTodayDto? Today, string? Error)> PunchWithErrorAsync(string action, PunchDto dto)
        {
            var response = await _http.PostAsJsonAsync($"api/Attendance/{action}", dto);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<AttendanceTodayDto>(), null);
            return (null, await Describe(response));
        }

        private async Task<AttendanceTodayDto?> PunchAsync(string action, PunchDto dto)
        {
            var (today, _) = await PunchWithErrorAsync(action, dto);
            return today;
        }

        public async Task<AttendanceSummaryDto?> SummaryAsync(int? year = null, int? month = null)
        {
            var q = year is int y && month is int m ? $"?year={y}&month={m}" : "";
            return await _http.GetFromJsonAsync<AttendanceSummaryDto>($"api/Attendance/summary{q}");
        }

        public async Task<List<RegularizationView>> MyRegularizationsAsync() =>
            await _http.GetFromJsonAsync<List<RegularizationView>>("api/Attendance/my-regularizations") ?? new();

        public async Task<string?> RegularizeAsync(RegularizeRequestDto dto)
        {
            var r = await _http.PostAsJsonAsync("api/Attendance/regularize", dto);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        public async Task<string?> WithdrawRegularizationAsync(int id)
        {
            var r = await _http.PostAsync($"api/Attendance/regularize/{id}/withdraw", null);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        public async Task<List<AttendanceRow>> MyHistoryAsync(DateOnly from, DateOnly to) =>
            await _http.GetFromJsonAsync<List<AttendanceRow>>($"api/Attendance/my-history?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}") ?? new();

        /// <summary>The structured reason categories for a correction.</summary>
        public static readonly (string Code, string Label)[] ReasonCodes =
        {
            ("MissedPunch", "Missed punch"),
            ("WrongTime", "Wrong time recorded"),
            ("OnDuty", "On official duty / field"),
            ("WFH", "Working from home"),
            ("Other", "Other"),
        };

        // --- team / admin ---
        public async Task<PagedAttendance> ListAsync(DateOnly date, int page, int pageSize, string? search) =>
            await _http.GetFromJsonAsync<PagedAttendance>(
                $"api/Attendance/list?date={date:yyyy-MM-dd}&page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}")
            ?? new PagedAttendance { Page = page, PageSize = pageSize };

        /// <summary>The punches behind one row of the team list — photo, coordinates, trust flags.
        /// Null when the server says this employee is outside the caller's scope.</summary>
        public async Task<AttendanceDayDetailDto?> DayDetailAsync(int employeeId, DateOnly date)
        {
            var res = await _http.GetAsync($"api/Attendance/day/{employeeId}?date={date:yyyy-MM-dd}");
            return res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<AttendanceDayDetailDto>()
                : null;
        }

        public async Task<string?> AdminEditDayAsync(int employeeId, AdminAttendanceEditDto dto)
        {
            var res = await _http.PostAsJsonAsync($"api/Attendance/day/{employeeId}/edit", dto);
            return res.IsSuccessStatusCode ? null : await Describe(res);
        }

        public async Task<List<AttendanceEditAuditView>> GetDayAuditsAsync(int employeeId, DateOnly? date)
        {
            var q = date.HasValue ? $"?date={date:yyyy-MM-dd}" : "";
            return await _http.GetFromJsonAsync<List<AttendanceEditAuditView>>($"api/Attendance/day/{employeeId}/audits{q}") ?? new();
        }

        /// <summary>The caller's own punches for a day. Separate from DayDetailAsync because the
        /// team route needs the attendance.view grant and an employee does not have it.</summary>
        public async Task<AttendanceDayDetailDto?> MyDayDetailAsync(DateOnly date)
        {
            var res = await _http.GetAsync($"api/Attendance/my-day?date={date:yyyy-MM-dd}");
            return res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<AttendanceDayDetailDto>()
                : null;
        }

        /// <summary>A map link for a punch. Coordinates of 0,0 mean the device gave us nothing,
        /// which is not a place in the Atlantic and should not be linked as one.</summary>
        public static string? MapUrl(double lat, double lon) =>
            lat == 0 && lon == 0 ? null
                : $"https://www.google.com/maps/search/?api=1&query={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)},{lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        public async Task<RegularizationQuotaDto?> GetRegularizationQuotaAsync()
        {
            try
            {
                return await _http.GetFromJsonAsync<RegularizationQuotaDto>("api/Attendance/regularization-quota");
            }
            catch
            {
                return null;
            }
        }

        public async Task<List<RegularizationView>> RegularizationsAsync(RegularizationStatus? status = null, string? search = null)
        {
            var query = new List<string>();
            if (status is RegularizationStatus s) query.Add($"status={s}");
            if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search.Trim())}");
            var url = "api/Attendance/regularizations" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
            var r = await _http.GetAsync(url);
            return r.IsSuccessStatusCode ? (await r.Content.ReadFromJsonAsync<List<RegularizationView>>() ?? new()) : new();
        }

        public async Task<string?> DecideAsync(int id, bool approve, string? note)
        {
            var r = await _http.PostAsJsonAsync($"api/Attendance/regularizations/{id}/decide",
                new RegularizationDecisionDto { Approve = approve, Note = note });
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        public async Task<(BulkRegularizationResultDto? Result, string? Error)> BulkDecideRegularizationsAsync(List<int> ids, bool approve, string? reason)
        {
            var r = await _http.PostAsJsonAsync("api/Attendance/regularizations/bulk-decide",
                new BulkRegularizationDecisionDto { RequestIds = ids, Approve = approve, Reason = reason });
            if (!r.IsSuccessStatusCode)
                return (null, await Describe(r));
            var result = await r.Content.ReadFromJsonAsync<BulkRegularizationResultDto>();
            return (result, null);
        }

        // --- late forgiveness (Feature B) ---
        public async Task<List<LateForgivenessView>> MyLateForgivenessAsync() =>
            await _http.GetFromJsonAsync<List<LateForgivenessView>>("api/Attendance/my-late-forgiveness") ?? new();

        public async Task<string?> RaiseLateForgivenessAsync(LateForgivenessRequestDto dto)
        {
            var r = await _http.PostAsJsonAsync("api/Attendance/late-forgiveness", dto);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        public async Task<EmployeeMonthlyLateSummaryDto?> MyLateSummaryAsync(int? year = null, int? month = null)
        {
            var q = year is int y && month is int m ? $"?year={y}&month={m}" : "";
            return await _http.GetFromJsonAsync<EmployeeMonthlyLateSummaryDto>($"api/Attendance/my-late-summary{q}");
        }

        public async Task<EmployeeMonthlyLateSummaryDto?> EmployeeLateSummaryAsync(int employeeId, int? year = null, int? month = null)
        {
            var q = year is int y && month is int m ? $"?year={y}&month={m}" : "";
            return await _http.GetFromJsonAsync<EmployeeMonthlyLateSummaryDto>($"api/Attendance/employee-late-summary/{employeeId}{q}");
        }

        public async Task<List<LateForgivenessView>> LateForgivenessRequestsAsync(LateForgivenessStatus? status = null)
        {
            var url = "api/Attendance/late-forgiveness-requests" + (status is LateForgivenessStatus s ? $"?status={s}" : "");
            var r = await _http.GetAsync(url);
            return r.IsSuccessStatusCode ? (await r.Content.ReadFromJsonAsync<List<LateForgivenessView>>() ?? new()) : new();
        }

        public async Task<string?> DecideLateForgivenessAsync(int id, bool approve, string? note)
        {
            var r = await _http.PostAsJsonAsync($"api/Attendance/late-forgiveness-requests/{id}/decide",
                new LateForgivenessDecisionDto { Approve = approve, Note = note });
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        // --- employee detailed history ---
        public async Task<List<EmployeeLookupDto>> EmployeesLookupAsync(string? search = null)
        {
            var q = string.IsNullOrWhiteSpace(search) ? "" : $"?search={Uri.EscapeDataString(search)}";
            return await _http.GetFromJsonAsync<List<EmployeeLookupDto>>($"api/Attendance/employees-lookup{q}") ?? new();
        }

        public async Task<EmployeeAttendanceHistoryResultDto?> EmployeeHistoryAsync(int employeeId, DateOnly from, DateOnly to)
        {
            var r = await _http.GetAsync($"api/Attendance/employee-history/{employeeId}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
            return r.IsSuccessStatusCode ? await r.Content.ReadFromJsonAsync<EmployeeAttendanceHistoryResultDto>() : null;
        }

        public static string EmployeeHistoryExportUrl(int employeeId, DateOnly from, DateOnly to) =>
            $"api/Attendance/employee-history/{employeeId}/export?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";

        // --- muster / register ---
        public async Task<MusterReport> MusterAsync(DateOnly from, DateOnly to, int page, int pageSize, string? search) =>
            await _http.GetFromJsonAsync<MusterReport>(
                $"api/Attendance/muster?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}")
            ?? new MusterReport { From = from, To = to, Page = page, PageSize = pageSize };

        public static string MusterExportUrl(DateOnly from, DateOnly to, string? search) =>
            $"api/Attendance/muster/export?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&search={Uri.EscapeDataString(search ?? "")}";

        // --- payroll period locks ---
        public async Task<List<AttendancePeriodLockDto>> PeriodLocksAsync() =>
            await _http.GetFromJsonAsync<List<AttendancePeriodLockDto>>("api/AttendanceConfig/periods") ?? new();
        public async Task<string?> LockPeriodAsync(int year, int month)
        {
            var r = await _http.PostAsync($"api/AttendanceConfig/periods/lock?year={year}&month={month}", null);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }
        public async Task<string?> UnlockPeriodAsync(int year, int month)
        {
            var r = await _http.PostAsync($"api/AttendanceConfig/periods/unlock?year={year}&month={month}", null);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        // --- config ---
        public async Task<List<WorkLocation>> LocationsAsync() =>
            await _http.GetFromJsonAsync<List<WorkLocation>>("api/AttendanceConfig/locations") ?? new();
        public async Task<string?> SaveLocationAsync(WorkLocation loc)
        {
            var r = await _http.PostAsJsonAsync("api/AttendanceConfig/locations", loc);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }
        public async Task<List<Shift>> ShiftsAsync() =>
            await _http.GetFromJsonAsync<List<Shift>>("api/AttendanceConfig/shifts") ?? new();
        public async Task<string?> SaveShiftAsync(Shift shift)
        {
            var r = await _http.PostAsJsonAsync("api/AttendanceConfig/shifts", shift);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }
        public async Task<PagedAssignments> AssignmentsAsync(int page, int pageSize, string? search) =>
            await _http.GetFromJsonAsync<PagedAssignments>(
                $"api/AttendanceConfig/assignments?page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}")
            ?? new PagedAssignments { Page = page, PageSize = pageSize };
        public async Task<string?> SaveAssignmentAsync(AttendanceProfileDto dto)
        {
            var r = await _http.PostAsJsonAsync("api/AttendanceConfig/assignments", dto);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        // --- client visit requests (Feature B) ---
        public async Task<(ClientVisitRequest? Req, string? Error)> RequestClientVisitAsync(ClientVisitRequestDto dto)
        {
            var r = await _http.PostAsJsonAsync("api/Attendance/client-visit/request", dto);
            if (r.IsSuccessStatusCode)
                return (await r.Content.ReadFromJsonAsync<ClientVisitRequest>(), null);
            return (null, await Describe(r));
        }

        public async Task<List<ClientVisitViewDto>> MyClientVisitsAsync() =>
            await _http.GetFromJsonAsync<List<ClientVisitViewDto>>("api/Attendance/client-visit/my") ?? new();

        public async Task<List<ClientVisitViewDto>> ClientVisitRequestsAsync(ClientVisitStatus? status = null)
        {
            var q = status is ClientVisitStatus s ? $"?status={s}" : "";
            return await _http.GetFromJsonAsync<List<ClientVisitViewDto>>($"api/Attendance/client-visit/requests{q}") ?? new();
        }

        public async Task<string?> DecideClientVisitAsync(int id, ClientVisitDecisionDto decision)
        {
            var r = await _http.PostAsJsonAsync($"api/Attendance/client-visit/{id}/decide", decision);
            return r.IsSuccessStatusCode ? null : await Describe(r);
        }

        public async Task<string?> DecideClientVisitAsync(int id, bool approve, string? note = null) =>
            await DecideClientVisitAsync(id, new ClientVisitDecisionDto { Approve = approve, Note = note });

        // --- geofence-blocked audit logging ---
        public async Task<bool> LogGeofenceBlockedAttemptAsync(GeofenceBlockedAttemptDto dto)
        {
            try
            {
                var r = await _http.PostAsJsonAsync("api/Attendance/geofence-blocked/log", dto);
                return r.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        public async Task<List<GeofenceBlockedAttemptViewDto>> GetGeofenceBlockedAttemptsAsync(
            DateOnly? from = null, DateOnly? to = null, int? employeeId = null, string? search = null)
        {
            var queryParams = new List<string>();
            if (from.HasValue) queryParams.Add($"from={from.Value:yyyy-MM-dd}");
            if (to.HasValue) queryParams.Add($"to={to.Value:yyyy-MM-dd}");
            if (employeeId.HasValue) queryParams.Add($"employeeId={employeeId.Value}");
            if (!string.IsNullOrWhiteSpace(search)) queryParams.Add($"search={Uri.EscapeDataString(search)}");

            var queryString = queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "";
            try
            {
                return await _http.GetFromJsonAsync<List<GeofenceBlockedAttemptViewDto>>(
                    $"api/Attendance/geofence-blocked/attempts{queryString}") ?? new();
            }
            catch { return new(); }
        }

        // --- sync failure telemetry logging ---
        public async Task<List<AttendanceSyncFailureLogViewDto>> GetSyncFailureLogsAsync(
            DateOnly? from = null, DateOnly? to = null, int? employeeId = null, string? search = null)
        {
            var queryParams = new List<string>();
            if (from.HasValue) queryParams.Add($"from={from.Value:yyyy-MM-dd}");
            if (to.HasValue) queryParams.Add($"to={to.Value:yyyy-MM-dd}");
            if (employeeId.HasValue) queryParams.Add($"employeeId={employeeId.Value}");
            if (!string.IsNullOrWhiteSpace(search)) queryParams.Add($"search={Uri.EscapeDataString(search)}");

            var queryString = queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "";
            try
            {
                return await _http.GetFromJsonAsync<List<AttendanceSyncFailureLogViewDto>>(
                    $"api/Attendance/sync-failures{queryString}") ?? new();
            }
            catch { return new(); }
        }

        public async Task<SyncMonitoringSummaryDto?> GetSyncMonitoringSummaryAsync()
        {
            try
            {
                return await _http.GetFromJsonAsync<SyncMonitoringSummaryDto>("api/Attendance/sync-monitoring");
            }
            catch { return null; }
        }

        // --- Leadership Insights (Admin / HR) ---
        /// <summary>Throws with the server's reason when it refuses or fails, so the page can say why.</summary>
        public async Task<LeadershipInsightsSummaryDto?> GetLeadershipInsightsAsync(DateOnly startDate, DateOnly endDate, string? department = null,
            CancellationToken cancellationToken = default)
        {
            var q = $"?startDate={startDate:yyyy-MM-dd}&endDate={endDate:yyyy-MM-dd}";
            if (!string.IsNullOrWhiteSpace(department))
                q += $"&department={Uri.EscapeDataString(department)}";

            var r = await _http.GetAsync($"api/Attendance/insights/summary{q}", cancellationToken);
            if (r.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
                throw new HttpRequestException("Your access doesn't include leadership insights.", null, r.StatusCode);
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException(await Describe(r), null, r.StatusCode);
            return await r.Content.ReadFromJsonAsync<LeadershipInsightsSummaryDto>(cancellationToken);
        }

        public async Task<List<string>> GetDepartmentsAsync()
        {
            try
            {
                return await _http.GetFromJsonAsync<List<string>>("api/Attendance/departments") ?? new();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static string LeadershipInsightsExportUrl(DateOnly startDate, DateOnly endDate, string? department = null)
        {
            var q = $"startDate={startDate:yyyy-MM-dd}&endDate={endDate:yyyy-MM-dd}";
            if (!string.IsNullOrWhiteSpace(department))
                q += $"&department={Uri.EscapeDataString(department)}";
            return $"api/Attendance/insights/export?{q}";
        }

        private static async Task<string> Describe(HttpResponseMessage r)
        {
            var body = await r.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(body)) return $"The server returned {(int)r.StatusCode}.";
            // Error responses are { error, message } — surface the message when present.
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String)
                    return m.GetString() ?? body;
            }
            catch { /* not JSON — fall through */ }
            if (body.TrimStart().StartsWith("<", StringComparison.Ordinal))
                return $"The server encountered an error (HTTP {(int)r.StatusCode}).";
            return body;
        }
    }
}

