using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;

namespace AssetManagement.Repositories
{
    public interface ILetterRepository
    {
        Task<GeneratedLetter?> GetLetterAsync(int id);
        Task<ApiResponse<GeneratedLetter>> AddLetterAsync(GeneratedLetter letter);
        Task<ApiResponse<GeneratedLetter>> UpdateLetterAsync(GeneratedLetter letter);
        Task AddVersionAsync(GeneratedLetterVersion version);
        Task<List<GeneratedLetterVersion>> GetVersionsAsync(int letterId);
    }
}
