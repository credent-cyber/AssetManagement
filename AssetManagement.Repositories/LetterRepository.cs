using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Repositories
{
    public class LetterRepository : BaseRepository, ILetterRepository
    {
        private readonly AppDbContext _context;

        public LetterRepository(ILogger<LetterRepository> logger, AppDbContext context) : base(logger)
        {
            _context = context;
        }

        public async Task<GeneratedLetter?> GetLetterAsync(int id)
        {
            return await _context.GeneratedLetter.FirstOrDefaultAsync(l => l.Id == id);
        }

        public async Task<ApiResponse<GeneratedLetter>> AddLetterAsync(GeneratedLetter letter)
        {
            var result = new ApiResponse<GeneratedLetter>();
            try
            {
                _context.GeneratedLetter.Add(letter);
                await _context.SaveChangesAsync();
                result.IsSuccess = true;
                result.Result = letter;
                result.Message = "Letter draft created.";
            }
            catch (System.Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }
            return result;
        }

        public async Task<ApiResponse<GeneratedLetter>> UpdateLetterAsync(GeneratedLetter letter)
        {
            var result = new ApiResponse<GeneratedLetter>();
            try
            {
                _context.GeneratedLetter.Update(letter);
                await _context.SaveChangesAsync();
                result.IsSuccess = true;
                result.Result = letter;
                result.Message = "Letter updated.";
            }
            catch (System.Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }
            return result;
        }

        public async Task AddVersionAsync(GeneratedLetterVersion version)
        {
            _context.GeneratedLetterVersion.Add(version);
            await _context.SaveChangesAsync();
        }

        public async Task<List<GeneratedLetterVersion>> GetVersionsAsync(int letterId)
        {
            return await _context.GeneratedLetterVersion
                .Where(v => v.GeneratedLetterId == letterId)
                .OrderByDescending(v => v.VersionNo)
                .ToListAsync();
        }
    }
}
