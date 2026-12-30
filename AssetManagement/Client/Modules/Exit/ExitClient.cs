using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using AssetManagement.Dto.Modules.Exit;

namespace AssetManagement.Client.Modules.Exit
{
    public class ExitClient
    {
        private readonly HttpClient _http;

        public ExitClient(HttpClient http) => _http = http;

        public async Task<ExitSummaryKpis> GetSummaryAsync() =>
            await _http.GetFromJsonAsync<ExitSummaryKpis>("api/exit/summary") ?? new ExitSummaryKpis();

        public async Task<List<ExitCaseSummaryDto>> GetCasesAsync(ExitStatus? status = null, string? search = null)
        {
            var query = new List<string>();
            if (status.HasValue) query.Add($"status={(int)status.Value}");
            if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
            var qs = query.Count > 0 ? "?" + string.Join("&", query) : "";
            return await _http.GetFromJsonAsync<List<ExitCaseSummaryDto>>($"api/exit/cases{qs}") ?? new();
        }

        public async Task<ExitCaseDetailDto?> GetCaseDetailAsync(int id) =>
            await _http.GetFromJsonAsync<ExitCaseDetailDto>($"api/exit/cases/{id}");

        public async Task<ExitCaseDetailDto?> InitiateExitAsync(InitiateExitRequest request)
        {
            var res = await _http.PostAsJsonAsync("api/exit/cases/initiate", request);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to initiate exit.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> AcceptExitAsync(int id, AcceptExitRequest request)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/cases/{id}/accept", request);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to accept exit.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> UpdateLwdAsync(int id, UpdateLwdRequest request)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/cases/{id}/update-lwd", request);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to update LWD.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> CancelExitAsync(int id, string reason, Guid concurrencyToken)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/cases/{id}/cancel", new { Reason = reason, ConcurrencyToken = concurrencyToken });
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to cancel exit.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> CompleteExitAsync(int id, string? note, Guid concurrencyToken)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/cases/{id}/complete", new { Note = note, ConcurrencyToken = concurrencyToken });
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to complete exit.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> ClearItemAsync(int itemId, ClearItemRequest request)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/items/{itemId}/clear", request);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to update clearance item.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitClearanceItemDto?> AddCustomItemAsync(int caseId, AddCustomItemRequest request)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/cases/{caseId}/items", request);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to add item.");
            }
            return await res.Content.ReadFromJsonAsync<ExitClearanceItemDto>();
        }

        public async Task<List<ExitClearanceItemDto>> GetDeskItemsAsync(ClearanceTeam team, ClearanceItemStatus? status = null)
        {
            var qs = status.HasValue ? $"?status={(int)status.Value}" : "";
            return await _http.GetFromJsonAsync<List<ExitClearanceItemDto>>($"api/exit/desk/{(int)team}{qs}") ?? new();
        }

        public async Task<List<ExitChecklistTemplateItem>> GetTemplatesAsync() =>
            await _http.GetFromJsonAsync<List<ExitChecklistTemplateItem>>("api/exit/templates") ?? new();

        public async Task<ExitChecklistTemplateItem?> UpsertTemplateAsync(ExitChecklistTemplateItem item)
        {
            var res = await _http.PostAsJsonAsync("api/exit/templates", item);
            return await res.Content.ReadFromJsonAsync<ExitChecklistTemplateItem>();
        }

        public async Task<bool> DeleteTemplateAsync(int id)
        {
            var res = await _http.DeleteAsync($"api/exit/templates/{id}");
            return res.IsSuccessStatusCode;
        }

        // --- Phase 2: Employee Self-Service & Manager Approvals ---

        public async Task<MyExitCaseDto?> GetMyExitCaseAsync() =>
            await _http.GetFromJsonAsync<MyExitCaseDto>("api/exit/my");

        public async Task<ExitCaseDetailDto?> SubmitResignationAsync(SubmitResignationDto dto)
        {
            var res = await _http.PostAsJsonAsync("api/exit/my/submit", dto);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to submit resignation.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<ExitCaseDetailDto?> WithdrawResignationAsync(int id, WithdrawResignationDto dto)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/my/{id}/withdraw", dto);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to withdraw resignation.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        public async Task<List<TeamExitCaseSummaryDto>> GetTeamExitCasesAsync() =>
            await _http.GetFromJsonAsync<List<TeamExitCaseSummaryDto>>("api/exit/team") ?? new();

        public async Task<ExitCaseDetailDto?> DecideResignationAsync(int id, DecideResignationDto dto)
        {
            var res = await _http.PostAsJsonAsync($"api/exit/{id}/decide-resignation", dto);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                throw new InvalidOperationException(err?.GetValueOrDefault("error") ?? "Failed to submit manager decision.");
            }
            return await res.Content.ReadFromJsonAsync<ExitCaseDetailDto>();
        }

        // --- Phase 5: Analytics & Reporting ---

        public async Task<ExitAnalyticsDto?> GetAnalyticsAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var queryParams = new List<string>();
            if (fromDate.HasValue) queryParams.Add($"fromDate={fromDate.Value:yyyy-MM-dd}");
            if (toDate.HasValue) queryParams.Add($"toDate={toDate.Value:yyyy-MM-dd}");
            var qs = queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "";
            return await _http.GetFromJsonAsync<ExitAnalyticsDto>($"api/exit/analytics{qs}");
        }

        public string GetExportUrl(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var queryParams = new List<string>();
            if (fromDate.HasValue) queryParams.Add($"fromDate={fromDate.Value:yyyy-MM-dd}");
            if (toDate.HasValue) queryParams.Add($"toDate={toDate.Value:yyyy-MM-dd}");
            var qs = queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "";
            return $"api/exit/export{qs}";
        }

        public async Task<byte[]> ExportReportExcelAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var url = GetExportUrl(fromDate, toDate);
            return await _http.GetByteArrayAsync(url);
        }
    }
}
