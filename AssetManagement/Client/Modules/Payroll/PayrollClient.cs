using System.Net.Http.Json;
using AssetManagement.Dto.Modules.Payroll;

namespace AssetManagement.Client.Modules.Payroll
{
    /// <summary>Talks to PayrollController. Every call returns a value the page can render rather
    /// than throwing, so a refused request shows as an empty screen with a message, not a crash.</summary>
    public class PayrollClient
    {
        private readonly HttpClient _http;

        public PayrollClient(HttpClient http) => _http = http;

        // --- rules ---

        public async Task<PayrollConfigDto?> ConfigAsync()
        {
            var res = await _http.GetAsync("api/Payroll/config");
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<PayrollConfigDto>() : null;
        }

        public async Task<string?> SaveConfigAsync(PayrollConfigDto dto)
        {
            var res = await _http.PutAsJsonAsync("api/Payroll/config", dto);
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        // --- salaries ---

        public async Task<PagedEmployeeSalaries> SalariesAsync(int page, int pageSize, string? search)
        {
            var url = $"api/Payroll/salaries?page={page}&pageSize={pageSize}&search={Uri.EscapeDataString(search ?? "")}";
            var res = await _http.GetAsync(url);
            return res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<PagedEmployeeSalaries>() ?? new()
                : new();
        }

        public async Task<EmployeeSalaryView?> SalaryAsync(int employeeId)
        {
            var res = await _http.GetAsync($"api/Payroll/salaries/{employeeId}");
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<EmployeeSalaryView>() : null;
        }

        public async Task<List<SalaryStructure>> SalaryHistoryAsync(int employeeId)
        {
            var res = await _http.GetAsync($"api/Payroll/salaries/{employeeId}/history");
            return res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<List<SalaryStructure>>() ?? new()
                : new();
        }

        public async Task<string?> SaveSalaryAsync(SalaryStructureDto dto)
        {
            var res = await _http.PostAsJsonAsync("api/Payroll/salaries", dto);
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        // --- runs ---

        public async Task<List<PayrollRunView>> RunsAsync()
        {
            var res = await _http.GetAsync("api/Payroll/runs");
            return res.IsSuccessStatusCode
                ? await res.Content.ReadFromJsonAsync<List<PayrollRunView>>() ?? new()
                : new();
        }

        public async Task<PayrollRunDetail?> RunAsync(int id)
        {
            var res = await _http.GetAsync($"api/Payroll/runs/{id}");
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<PayrollRunDetail>() : null;
        }

        public async Task<PayrollGenerateResult> GenerateAsync(int year, int month, string? companyCode = null)
        {
            var res = await _http.PostAsJsonAsync("api/Payroll/runs/generate", new { year, month, companyCode });
            var body = await res.Content.ReadFromJsonAsync<PayrollGenerateResult>();
            return body ?? new PayrollGenerateResult { IsSuccess = false, Message = "Payroll could not be generated." };
        }

        public async Task<string?> FinaliseAsync(int id)
        {
            var res = await _http.PostAsync($"api/Payroll/runs/{id}/finalise", null);
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        public async Task<string?> ReopenAsync(int id)
        {
            var res = await _http.PostAsync($"api/Payroll/runs/{id}/reopen", null);
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        /// <summary>The server's own wording where it gave one — it explains the refusal better than
        /// a status code, and a generic message would hide, say, "that month is finalised".</summary>
        private static async Task<string> MessageAsync(HttpResponseMessage res)
        {
            try
            {
                var body = await res.Content.ReadFromJsonAsync<Problem>();
                if (!string.IsNullOrWhiteSpace(body?.Message)) return body!.Message!;
            }
            catch { /* not our shape */ }

            return res.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "You do not have permission to do that."
                : "That did not save. Please try again.";
        }

        private sealed class Problem
        {
            public bool IsSuccess { get; set; }
            public string? Message { get; set; }
        }
    }
}
