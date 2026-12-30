using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using AssetManagement.Dto.Modules.SupportTickets;

namespace AssetManagement.Client.Modules.SupportTickets
{
    public class SupportTicketClient
    {
        private readonly HttpClient _http;

        public SupportTicketClient(HttpClient http) => _http = http;

        public async Task<List<SupportTicketSummaryDto>> GetTicketsAsync(
            SupportTicketCategory? category = null,
            SupportTicketStatus? status = null)
        {
            var url = "api/SupportTicket";
            var query = new List<string>();
            if (category.HasValue) query.Add($"category={(int)category.Value}");
            if (status.HasValue) query.Add($"status={(int)status.Value}");
            if (query.Count > 0) url += "?" + string.Join("&", query);

            try
            {
                return await _http.GetFromJsonAsync<List<SupportTicketSummaryDto>>(url) ?? new List<SupportTicketSummaryDto>();
            }
            catch
            {
                return new List<SupportTicketSummaryDto>();
            }
        }

        public async Task<SupportTicketSummaryDto?> GetTicketByIdAsync(Guid id)
        {
            try
            {
                return await _http.GetFromJsonAsync<SupportTicketSummaryDto>($"api/SupportTicket/{id}");
            }
            catch
            {
                return null;
            }
        }

        public async Task<(string? FileName, string? Path, string? Error)> UploadAttachmentAsync(
            byte[] fileBytes, string fileName, string contentType)
        {
            try
            {
                using var content = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(fileBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
                content.Add(fileContent, "file", fileName);

                var res = await _http.PostAsync("api/SupportTicket/attachment", content);
                if (res.IsSuccessStatusCode)
                {
                    var result = await res.Content.ReadFromJsonAsync<AttachmentUploadResponse>();
                    return (result?.FileName, result?.Path, null);
                }
                var err = await res.Content.ReadAsStringAsync();
                return (null, null, err);
            }
            catch (Exception ex)
            {
                return (null, null, ex.Message);
            }
        }

        public async Task<(SupportTicketSummaryDto? Ticket, string? Error)> CreateTicketAsync(CreateSupportTicketDto dto)
        {
            try
            {
                var res = await _http.PostAsJsonAsync("api/SupportTicket", dto);
                if (res.IsSuccessStatusCode)
                {
                    var ticket = await res.Content.ReadFromJsonAsync<SupportTicketSummaryDto>();
                    return (ticket, null);
                }
                var err = await res.Content.ReadAsStringAsync();
                return (null, err);
            }
            catch (Exception ex)
            {
                return (null, ex.Message);
            }
        }

        public async Task<(SupportTicketSummaryDto? Ticket, string? Error)> ResolveTicketAsync(Guid id, ResolveSupportTicketDto dto)
        {
            try
            {
                var res = await _http.PostAsJsonAsync($"api/SupportTicket/{id}/resolve", dto);
                if (res.IsSuccessStatusCode)
                {
                    var ticket = await res.Content.ReadFromJsonAsync<SupportTicketSummaryDto>();
                    return (ticket, null);
                }
                var err = await res.Content.ReadAsStringAsync();
                return (null, err);
            }
            catch (Exception ex)
            {
                return (null, ex.Message);
            }
        }

        private class AttachmentUploadResponse
        {
            public string? FileName { get; set; }
            public string? Path { get; set; }
        }
    }
}
