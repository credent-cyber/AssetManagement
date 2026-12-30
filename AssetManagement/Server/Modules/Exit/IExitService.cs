using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.Dto.Modules.Exit;

namespace AssetManagement.Server.Modules.Exit
{
    public interface IExitService
    {
        Task<ExitSummaryKpis> GetSummaryKpisAsync(ClaimsPrincipal user);
        Task<List<ExitCaseSummaryDto>> GetExitCasesAsync(ClaimsPrincipal user, ExitStatus? statusFilter = null, string? search = null);
        Task<ExitCaseDetailDto?> GetExitCaseDetailAsync(ClaimsPrincipal user, int id);
        Task<ExitCaseDetailDto> InitiateExitAsync(ClaimsPrincipal user, InitiateExitRequest request);
        Task<ExitCaseDetailDto> AcceptExitAsync(ClaimsPrincipal user, int id, AcceptExitRequest request);
        Task<ExitCaseDetailDto> UpdateLwdAsync(ClaimsPrincipal user, int id, UpdateLwdRequest request);
        Task<ExitCaseDetailDto> CancelExitAsync(ClaimsPrincipal user, int id, string reason, Guid concurrencyToken);
        Task<ExitCaseDetailDto> CompleteExitAsync(ClaimsPrincipal user, int id, string? note, Guid concurrencyToken);
        Task<ExitCaseDetailDto> ClearItemAsync(ClaimsPrincipal user, int itemId, ClearItemRequest request);
        Task<ExitClearanceItemDto> AddCustomItemAsync(ClaimsPrincipal user, int exitCaseId, AddCustomItemRequest request);
        Task<List<ExitClearanceItemDto>> GetDeskItemsAsync(ClaimsPrincipal user, ClearanceTeam team, ClearanceItemStatus? status = null);
        Task<List<ExitChecklistTemplateItem>> GetTemplateItemsAsync();
        Task<ExitChecklistTemplateItem> UpsertTemplateItemAsync(ExitChecklistTemplateItem item);
        Task DeleteTemplateItemAsync(int id);

        // Phase 2: Employee Self-Service & Manager Approval
        Task<MyExitCaseDto> GetMyExitCaseAsync(ClaimsPrincipal user);
        Task<ExitCaseDetailDto> SubmitResignationAsync(ClaimsPrincipal user, SubmitResignationDto dto);
        Task<ExitCaseDetailDto> WithdrawResignationAsync(ClaimsPrincipal user, int id, WithdrawResignationDto dto);
        Task<TeamExitAccessDto> GetTeamExitAccessAsync(ClaimsPrincipal user);
        Task<List<TeamExitCaseSummaryDto>> GetTeamExitCasesAsync(ClaimsPrincipal user);
        Task<ExitCaseDetailDto> DecideResignationAsync(ClaimsPrincipal user, int id, DecideResignationDto dto);

        // Phase 5: Analytics, Turnaround KPIs & Data Export
        Task<ExitAnalyticsDto> GetExitAnalyticsAsync(ClaimsPrincipal user, DateTime? fromDate = null, DateTime? toDate = null);
        Task<byte[]> GenerateExitReportExcelAsync(ClaimsPrincipal user, DateTime? fromDate = null, DateTime? toDate = null);
    }
}

