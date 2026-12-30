using System;
using System.Collections.Generic;

namespace AssetManagement.Dto.External
{
    /// <summary>
    /// A single leave request, mapped from a SharePoint list item. Field values
    /// are resolved through the configurable column mapping so this DTO stays
    /// stable regardless of the actual SharePoint internal column names.
    /// </summary>
    public class LeaveRequestDto
    {
        /// <summary>SharePoint list item id (used for approve/reject).</summary>
        public string Id { get; set; } = string.Empty;
        public string EmployeeEmail { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public string LeaveType { get; set; } = string.Empty;
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public double? Days { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string ApproverEmail { get; set; } = string.Empty;
        public string ApproverComment { get; set; } = string.Empty;
        public DateTime? AppliedOn { get; set; }
    }

    /// <summary>A leave-balance line for a given leave type.</summary>
    public class LeaveBalanceDto
    {
        public string LeaveType { get; set; } = string.Empty;
        public double Entitled { get; set; }
        public double Used { get; set; }
        public double Available { get; set; }
    }

    /// <summary>Response for the "my leaves" endpoint: requests + balance.</summary>
    public class MyLeaveResponse
    {
        public List<LeaveRequestDto> Requests { get; set; } = new();
        public List<LeaveBalanceDto> Balances { get; set; } = new();
    }

    /// <summary>Payload to apply for a new leave.</summary>
    public class ApplyLeaveRequest
    {
        public string LeaveType { get; set; } = string.Empty;
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public double? Days { get; set; }
        public string Reason { get; set; } = string.Empty;
        /// <summary>Optional explicit approver email; if omitted the applicant's manager is used.</summary>
        public string? ApproverEmail { get; set; }
    }

    /// <summary>Approve/reject payload.</summary>
    public class LeaveActionRequest
    {
        public string Comment { get; set; } = string.Empty;
    }

    /// <summary>Generic result for a leave action.</summary>
    public class LeaveActionResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public LeaveRequestDto? Request { get; set; }
    }

    // ===================== Integration (Graph + Leave list) settings =====================

    /// <summary>
    /// Admin-editable Microsoft Graph + Leave-list configuration. The client
    /// secret is never returned in full — only whether one is set — and is only
    /// written when a new value is supplied.
    /// </summary>
    public class IntegrationSettingsDto
    {
        // Microsoft Graph (app-only) credentials
        public string TenantId { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
        /// <summary>True if a client secret is currently stored (the value itself is never sent to the client).</summary>
        public bool HasClientSecret { get; set; }
        /// <summary>Only populated on SAVE to set/replace the secret; blank = leave unchanged.</summary>
        public string? NewClientSecret { get; set; }

        // SharePoint site + leave list
        public string SitePath { get; set; } = string.Empty;      // e.g. /sites/Intranet-Portal
        public string LeaveListId { get; set; } = string.Empty;   // list id OR display name

        // Leave list column internal names (configurable mapping)
        public string FieldEmployeeEmail { get; set; } = string.Empty;
        public string FieldEmployeeName { get; set; } = string.Empty;
        public string FieldLeaveType { get; set; } = string.Empty;
        public string FieldFromDate { get; set; } = string.Empty;
        public string FieldToDate { get; set; } = string.Empty;
        public string FieldDays { get; set; } = string.Empty;
        public string FieldReason { get; set; } = string.Empty;
        public string FieldStatus { get; set; } = string.Empty;
        public string FieldApproverEmail { get; set; } = string.Empty;
        public string FieldApproverComment { get; set; } = string.Empty;
        public string FieldAppliedOn { get; set; } = string.Empty;

        // Status values as stored in the list
        public string StatusPending { get; set; } = string.Empty;
        public string StatusApproved { get; set; } = string.Empty;
        public string StatusRejected { get; set; } = string.Empty;

        // Microsoft Teams delivery (celebration wishes)
        public bool TeamsEnabled { get; set; } = true;
        /// <summary>Catalog id of the Teams app used to reach a person's activity feed.</summary>
        public string TeamsAppId { get; set; } = string.Empty;
        public bool TeamsAutoInstallApp { get; set; } = true;
        /// <summary>Where tapping a Teams notification takes the recipient.</summary>
        public string TeamsWebUrl { get; set; } = string.Empty;

        // Whether values came from the DB (editable) or only the appsettings fallback
        public bool IsConfigured { get; set; }
    }

    /// <summary>Result of a Graph "test connection" probe.</summary>
    public class IntegrationTestResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        /// <summary>Optional detail, e.g. the resolved site display name or leave-list item count.</summary>
        public string Detail { get; set; } = string.Empty;
    }

    /// <summary>A SharePoint list column, as discovered via Graph.</summary>
    public class SharePointColumnDto
    {
        /// <summary>Display name shown in SharePoint (e.g. "Leave Type").</summary>
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>Internal name used by Graph/OData (e.g. "LeaveType" or "field_5").</summary>
        public string InternalName { get; set; } = string.Empty;
        /// <summary>Rough type hint: text, dateTime, choice, person, number, boolean…</summary>
        public string Type { get; set; } = string.Empty;
    }
}
