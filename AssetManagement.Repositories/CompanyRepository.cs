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
    public class CompanyRepository : BaseRepository, ICompanyRepository
    {
        private readonly AppDbContext _context;

        public CompanyRepository(ILogger<CompanyRepository> logger, AppDbContext context) : base(logger)
        {
            _context = context;
        }

        public async Task<Company> GetCompanyByIdAsync(int id)
        {
            return await _context.Company.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        }

        public async Task<IEnumerable<Company>> GetAllCompanyAsync()
        {
            return await _context.Company.AsNoTracking().ToListAsync();
        }

        public async Task<ApiResponse<Company>> UpsertCompanyAsync(Company data)
        {
            var result = new ApiResponse<Company>();
            try
            {
                if (data == null)
                {
                    result.IsSuccess = false;
                    result.Message = "Invalid company data.";
                    return result;
                }

                // Every one of these checks used to sit inside the "new company" branch only, so an
                // edit could put a second company on the same code, PAN, GST, TAN or incorporation
                // number without a word. The company code in particular is what employees, assets
                // and allocations are keyed by throughout this application, so two companies
                // sharing one silently mixes their records together.
                var duplicate = await FindDuplicateAsync(data);
                if (duplicate != null)
                {
                    result.IsSuccess = false;
                    result.Message = duplicate;
                    return result;
                }

                if (data.Id > 0)
                {
                    // Anything already read through this scoped context is still tracked, and
                    // Update() rejects a second instance of a tracked key.
                    _context.DetachTrackedGraph(data);
                    _context.Company.Update(data);
                }
                else
                {
                    _context.Company.Add(data);
                }

                await _context.SaveChangesAsync();
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (System.Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        /// <summary>
        /// The first identifier <paramref name="data"/> shares with another company, described, or
        /// null when it is unique. The company being saved is excluded by Id, so re-saving an
        /// unchanged company is never a duplicate of itself.
        /// </summary>
        private async Task<string?> FindDuplicateAsync(Company data)
        {
            var others = await _context.Company.AsNoTracking()
                .Where(c => c.Id != data.Id)
                .Select(c => new CompanyIdentifiers(
                    string.IsNullOrWhiteSpace(c.Name) ? c.CompanyCode : c.Name,
                    c.CompanyCode,
                    c.PanNumber,
                    c.GSTNNumber,
                    c.TANNumber,
                    c.IncorporationNumber))
                .ToListAsync();

            // Which field, and who already has it — a duplicate is nearly always a typo or a
            // company entered twice, and both are easier to resolve when the answer names the
            // other company.
            string? OwnerOf(string? mine, System.Func<CompanyIdentifiers, string?> theirs)
            {
                if (string.IsNullOrWhiteSpace(mine)) return null;

                return others
                    .FirstOrDefault(o => !string.IsNullOrWhiteSpace(theirs(o))
                                         && string.Equals(theirs(o)!.Trim(), mine.Trim(), System.StringComparison.OrdinalIgnoreCase))
                    ?.Owner;
            }

            var owner = OwnerOf(data.CompanyCode, o => o.CompanyCode);
            if (owner != null) return $"Company code '{data.CompanyCode}' is already used by {owner}.";

            owner = OwnerOf(data.PanNumber, o => o.PanNumber);
            if (owner != null) return $"PAN number '{data.PanNumber}' is already used by {owner}.";

            owner = OwnerOf(data.GSTNNumber, o => o.GSTNNumber);
            if (owner != null) return $"GST number '{data.GSTNNumber}' is already used by {owner}.";

            owner = OwnerOf(data.TANNumber, o => o.TANNumber);
            if (owner != null) return $"TAN number '{data.TANNumber}' is already used by {owner}.";

            owner = OwnerOf(data.IncorporationNumber, o => o.IncorporationNumber);
            if (owner != null) return $"Incorporation number '{data.IncorporationNumber}' is already used by {owner}.";

            return null;
        }

        private sealed record CompanyIdentifiers(
            string? Owner,
            string? CompanyCode,
            string? PanNumber,
            string? GSTNNumber,
            string? TANNumber,
            string? IncorporationNumber);

        public async Task<(bool, string)> DeleteCompanyByIdAsync(Company data)
        {
            var existing = await _context.Company.FindAsync(data.Id);
            if (existing == null)
                return (false, "Company not found.");

            // Counted from the rows themselves rather than read off Company's stored counters.
            // Those counters are maintained by hand at every add and delete, they have been wrong
            // in both directions (employee deletion decremented the asset counter for a long
            // while), and being wrong here does not mean a wrong number on a screen — it means a
            // company that cannot be deleted however empty it is, or one that can be deleted with
            // records still pointing at it.
            var employees = await _context.Employee.AsNoTracking()
                .CountAsync(e => e.CompanyCode == existing.CompanyCode);
            var assets = await _context.Asset.AsNoTracking()
                .CountAsync(a => a.CompanyCode == existing.CompanyCode);

            if (employees > 0 && assets > 0)
                return (false, $"{existing.Name} can't be deleted: it still has {employees} employee(s) and {assets} asset(s).");
            if (assets > 0)
                return (false, $"{existing.Name} can't be deleted: it still has {assets} asset(s).");
            if (employees > 0)
                return (false, $"{existing.Name} can't be deleted: it still has {employees} employee(s).");

            _context.Company.Remove(existing);
            try
            {
                await _context.SaveChangesAsync();
                return (true, "Company deleted successfully.");
            }
            catch (System.Exception ex)
            {
                return (false, ex.Explain());
            }
        }

        public async Task<List<SubOffice>> UpsertSubOfficeAsync(List<SubOffice> dtos)
        {
            if (dtos == null || !dtos.Any())
                throw new System.ArgumentNullException(nameof(dtos), "Invalid SubOffice data");

            var existingQuestions = _context.SubOffice.Include(tq => tq.Zoffice)
                .Where(tq => tq.CompanyId == dtos.First().CompanyId).ToList();
            foreach (var existingQuestion in existingQuestions)
            {
                if (!dtos.Any(dto => dto.Id == existingQuestion.Id))
                {
                    _context.SubOffice.Remove(existingQuestion);
                }
            }
            foreach (var dto in dtos)
            {
                if (dto.Id > 0)
                {
                    var existingSubOffice = await _context.SubOffice.Include(tq => tq.Zoffice)
                        .FirstOrDefaultAsync(tq => tq.Id == dto.Id);
                    if (existingSubOffice == null)
                        throw new System.ArgumentException($"No SubOffice found with ID {dto.Id}", nameof(dtos));

                    existingSubOffice.CompanyId = dto.CompanyId;
                    existingSubOffice.Number = dto.Number;
                    existingSubOffice.subName = dto.subName;
                    existingSubOffice.subAddress = dto.subAddress;
                    existingSubOffice.subCont = dto.subCont;
                    existingSubOffice.subContPerson = dto.subContPerson;
                    existingSubOffice.SubOficeZone = dto.SubOficeZone;

                    foreach (var answer in existingSubOffice.Zoffice.ToList())
                    {
                        if (!dto.Zoffice.Any(a => a.Id == answer.Id))
                        {
                            _context.Zoffice.Remove(answer);
                        }
                    }

                    foreach (var ZofficeDto in dto.Zoffice)
                    {
                        var existingZonalOffice = existingSubOffice.Zoffice
                            .FirstOrDefault(a => a.Id == ZofficeDto.Id);
                        if (existingZonalOffice == null)
                        {
                            var newAnswer = new Zoffice
                            {
                                SubOfficeId = existingSubOffice.Id,
                                Number = ZofficeDto.Number,
                                zoName = ZofficeDto.zoName,
                                zoAddress = ZofficeDto.zoAddress,
                                zoCont = ZofficeDto.zoCont,
                                zoContPerson = ZofficeDto.zoContPerson
                            };
                            _context.Zoffice.Add(newAnswer);
                        }
                        else
                        {
                            existingZonalOffice.Number = ZofficeDto.Number;
                            existingZonalOffice.zoName = ZofficeDto.zoName;
                            existingZonalOffice.zoAddress = ZofficeDto.zoAddress;
                            existingZonalOffice.zoCont = ZofficeDto.zoCont;
                            existingZonalOffice.zoContPerson = ZofficeDto.zoContPerson;
                        }
                    }
                }
                else
                {
                    var newSubOffice = new SubOffice
                    {
                        CompanyId = dto.CompanyId,
                        Number = dto.Number,
                        subName = dto.subName,
                        subAddress = dto.subAddress,
                        subCont = dto.subCont,
                        subContPerson = dto.subContPerson,
                        SubOficeZone = dto.SubOficeZone
                    };
                    _context.SubOffice.Add(newSubOffice);
                    await _context.SaveChangesAsync();

                    foreach (var ZofficeDto in dto.Zoffice)
                    {
                        var newZoffice = new Zoffice
                        {
                            SubOfficeId = newSubOffice.Id,
                            Number = ZofficeDto.Number,
                            zoName = ZofficeDto.zoName,
                            zoAddress = ZofficeDto.zoAddress,
                            zoCont = ZofficeDto.zoCont,
                            zoContPerson = ZofficeDto.zoContPerson
                        };
                        _context.Zoffice.Add(newZoffice);
                    }
                }
                await _context.SaveChangesAsync();
            }

            return dtos;
        }

        public async Task<IEnumerable<SubOffice>> GetSubOfficeByIdAsync(int id)
        {
            return _context.SubOffice.Where(o => o.CompanyId == id).Include(o => o.Zoffice).OrderBy(o => o.Number);
        }
    }
}
