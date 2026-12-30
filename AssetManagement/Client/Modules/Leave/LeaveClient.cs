using System.Net.Http.Json;
using System.Net.Http.Headers;
using AssetManagement.Dto.Modules.Leave;
using Microsoft.AspNetCore.Components.Forms;

namespace AssetManagement.Client.Modules.Leave
{
    /// <summary>The leave module's own HTTP client (not AppClient — see docs/Module-Convention.md).</summary>
    public class LeaveClient
    {
        private readonly HttpClient _http;
        private readonly ILogger<LeaveClient> _logger;

        public LeaveClient(HttpClient http, ILogger<LeaveClient> logger)
        {
            _http = http;
            _logger = logger;
        }

        public record MyLeave(List<LeaveRequestView> Requests, List<LeaveBalanceView> Balances);

        /// <summary>Null when the account is not linked to an employee (HTTP 409).</summary>
        public async Task<MyLeave?> MyAsync(int? year = null)
        {
            var response = await _http.GetAsync($"api/Leave/my{(year is int y ? $"?year={y}" : "")}");
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<MyLeave>();
        }

        public async Task<LeaveOverviewDto?> OverviewAsync()
        {
            var response = await _http.GetAsync("api/Leave/overview");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<LeaveOverviewDto>();
        }

        public async Task<List<LeaveRequestView>> OnLeaveTodayAsync() =>
            await _http.GetFromJsonAsync<List<LeaveRequestView>>("api/Leave/on-leave-today") ?? new();

        public async Task<List<CalendarDay>> CalendarAsync(DateOnly from, DateOnly to)
        {
            var response = await _http.GetAsync($"api/Leave/calendar?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
            if (!response.IsSuccessStatusCode) return new();
            return await response.Content.ReadFromJsonAsync<List<CalendarDay>>() ?? new();
        }

        public async Task<List<LeaveType>> TypesAsync() =>
            await _http.GetFromJsonAsync<List<LeaveType>>("api/Leave/types") ?? new();

        public async Task<(bool Ok, string? Error)> ApplyAsync(ApplyLeaveDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/Leave/apply", dto);
            return response.IsSuccessStatusCode ? (true, null) : (false, await Describe(response));
        }

        public async Task<string?> CancelAsync(int id)
        {
            var response = await _http.PostAsync($"api/Leave/{id}/cancel", null);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        // --- approvals ---------------------------------------------------------------------

        public async Task<List<LeaveRequestView>> RequestsAsync(LeaveStatus? status = null, string? search = null)
        {
            var query = new List<string>();
            if (status is LeaveStatus s) query.Add($"status={s}");
            if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search.Trim())}");
            var url = "api/Leave/requests" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
            var response = await _http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return new();
            return await response.Content.ReadFromJsonAsync<List<LeaveRequestView>>() ?? new();
        }

        public async Task<CombinedApprovalsPageDto?> GetCombinedPendingApprovalsAsync(string? search = null, int page = 1, int pageSize = 20)
        {
            var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
            if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search.Trim())}");
            var url = "api/Leave/combined-pending?" + string.Join("&", query);
            var response = await _http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CombinedApprovalsPageDto>();
        }

        public async Task<string?> DecideAsync(int id, bool approve, string? note)
        {
            var response = await _http.PostAsJsonAsync($"api/Leave/{id}/decide",
                new DecisionDto { Approve = approve, Note = note });
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<(BulkLeaveResultDto? Result, string? Error)> BulkDecideAsync(List<int> ids, bool approve, string? reason)
        {
            var response = await _http.PostAsJsonAsync("api/Leave/bulk-decide",
                new BulkLeaveDecisionDto { RequestIds = ids, Approve = approve, Reason = reason });
            if (!response.IsSuccessStatusCode)
                return (null, await Describe(response));
            var result = await response.Content.ReadFromJsonAsync<BulkLeaveResultDto>();
            return (result, null);
        }

        // --- holidays & weekly offs --------------------------------------------------------

        public async Task<CompOffSummaryDto?> CompOffSummaryAsync(int? employeeId = null) =>
            await _http.GetFromJsonAsync<CompOffSummaryDto?>($"api/Leave/compoff-summary{(employeeId is int id ? $"?employeeId={id}" : "")}");

        public async Task<List<Holiday>> HolidaysAsync(int? year = null) =>
            await _http.GetFromJsonAsync<List<Holiday>>($"api/Holidays{(year is int y ? $"?year={y}" : "")}") ?? new();

        public async Task<List<WeeklyOff>> WeeklyOffsAsync() =>
            await _http.GetFromJsonAsync<List<WeeklyOff>>("api/Holidays/weekly-offs") ?? new();

        public async Task<string?> SaveHolidayAsync(HolidayDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/Holidays", dto);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<string?> DeleteHolidayAsync(int id)
        {
            var response = await _http.DeleteAsync($"api/Holidays/{id}");
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<string?> SetWeeklyOffsAsync(string? companyCode, List<DayOfWeek> days)
        {
            var response = await _http.PutAsJsonAsync("api/Holidays/weekly-offs",
                new { CompanyCode = companyCode, Days = days });
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        // --- working day overrides (config) ------------------------------------------------

        public async Task<List<WorkingDayOverride>> WorkingDaysAsync(int? year = null) =>
            await _http.GetFromJsonAsync<List<WorkingDayOverride>>($"api/Holidays/working-days{(year is int y ? $"?year={y}" : "")}") ?? new();

        public async Task<string?> SaveWorkingDayAsync(WorkingDayOverrideDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/Holidays/working-days", dto);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<string?> DeleteWorkingDayAsync(int id)
        {
            var response = await _http.DeleteAsync($"api/Holidays/working-days/{id}");
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        // --- leave types (config) ----------------------------------------------------------

        public async Task<List<LeaveType>> AllTypesAsync() =>
            await _http.GetFromJsonAsync<List<LeaveType>>("api/LeaveTypes") ?? new();

        public async Task<string?> SaveTypeAsync(LeaveType type)
        {
            var response = await _http.PostAsJsonAsync("api/LeaveTypes", type);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        // --- balances (config) -------------------------------------------------------------

        public async Task<PagedBalances> BalancesPageAsync(int year, int page, int pageSize, string? search, string? status) =>
            await _http.GetFromJsonAsync<PagedBalances>(
                $"api/LeaveBalances?year={year}&page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}&status={Uri.EscapeDataString(status ?? "")}")
            ?? new PagedBalances { Page = page, PageSize = pageSize };

        public async Task<(bool Ok, string? Error, int Affected)> AllocateAsync(AllocateBalanceDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/LeaveBalances/allocate", dto);
            if (!response.IsSuccessStatusCode) return (false, await Describe(response), 0);
            var r = await response.Content.ReadFromJsonAsync<AllocateResult>();
            return (true, null, r?.Affected ?? 0);
        }

        public async Task<(bool Ok, string? Error, int Carried)> RolloverAsync(int fromYear)
        {
            var response = await _http.PostAsync($"api/LeaveBalances/rollover?fromYear={fromYear}", null);
            if (!response.IsSuccessStatusCode) return (false, await Describe(response), 0);
            var r = await response.Content.ReadFromJsonAsync<RolloverResult>();
            return (true, null, r?.Carried ?? 0);
        }

        public async Task<string?> SetEmployeeBalancesAsync(SetEmployeeBalancesDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/LeaveBalances/employee", dto);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        private record AllocateResult(int Affected);
        private record RolloverResult(int Carried, int ToYear);

        // --- attachment --------------------------------------------------------------------

        /// <summary>Uploads a supporting file and returns its display name + server path, or an error.</summary>
        public async Task<(string? FileName, string? Path, string? Error)> UploadAttachmentAsync(IBrowserFile file)
        {
            using var content = new MultipartFormDataContent();
            var streamContent = new StreamContent(file.OpenReadStream(2 * 1024 * 1024));
            streamContent.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
            content.Add(streamContent, "file", file.Name);

            var response = await _http.PostAsync("api/Leave/attachment", content);
            if (!response.IsSuccessStatusCode) return (null, null, await Describe(response));
            var r = await response.Content.ReadFromJsonAsync<UploadResp>();
            return (r?.FileName, r?.Path, null);
        }

        private record UploadResp(string FileName, string Path);

        private static async Task<string> Describe(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(body) ? $"The server returned {(int)response.StatusCode}." : body;
        }
    }
}
