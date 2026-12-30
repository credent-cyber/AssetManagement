using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
//using static AssetManagement.Repositories.AppRepository;


namespace AssetManagement.Repositories
{
    public class EmployeeOnboardingRepository : BaseRepository, IEmployeeOnboardingRepository
    {
        public AppDbContext AppDbCxt { get; set; }
        public EmployeeOnboardingRepository(ILogger<EmployeeOnboardingRepository> logger, AppDbContext appContext)
            : base(logger)
        {
            AppDbCxt = appContext;
        }

        public async Task<EmployeeOnboardingDto> GetEmployeeOnboardingByKey(string key)
        {
            try
            {
                return await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.SecurityStamp == key);
            }
            catch (Exception)
            {
                return null;
            }
        }
        public async Task<EmployeeOnboardingDto?> GetOnboardingById(int id)
        {
            return await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(x => x.Id == id);
        }

        public async Task<bool> UpdateReferenceMailSentAt(int id)
        {
            var row = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(x => x.Id == id);
            if (row == null) return false;

            row.ReferenceMailSentAt = IndianStandardTime.Now;
            AppDbCxt.EmployeeOnboarding.Update(row);
            await AppDbCxt.SaveChangesAsync();
            return true;
        }
        public async Task<EmployeeOnboardingDto> UpsertConfirmOnboardingAsync(OnBoardingConfirmationDto data)
        {
            try
            {
                // By the link's key, never by Id: the caller is anonymous.
                if (data == null || string.IsNullOrWhiteSpace(data.Key))
                    return null;

                var result = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.SecurityStamp == data.Key);
                if (result != null && !SecureToken.Matches(data.Key, result.SecurityStamp))
                    result = null;
                if (result != null)
                {
                    result.Joinstatus = string.IsNullOrWhiteSpace(data.JoinStatus) ? result.Joinstatus : data.JoinStatus;
                    result.TempDateOfJoin = data.TempDateOfJoin == DateTime.MinValue ? result.TempDateOfJoin : data.TempDateOfJoin;
                    result.Reason = string.IsNullOrWhiteSpace(data.Reason) ? result.Reason : data.Reason;
                    AppDbCxt.EmployeeOnboarding.Update(result);
                    await AppDbCxt.SaveChangesAsync();
                }
                return result;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public async Task<ApiResponse<bool>> ConfirmReference(AssetManagement.Dto.Models.ReferenceConfirmRequest request)
        {
            var result = new ApiResponse<bool>();

            var row = await AppDbCxt.EmployeeOnboarding
                .FirstOrDefaultAsync(x => x.SecurityStamp == request.SecurityStamp);

            if (row == null)
            {
                result.IsSuccess = false;
                result.Message = "No record found.";
                result.Result = false;
                return result;
            }

            row.ReferenceConfirmed = request.IsJoined;
            row.ReferenceMailSentAt = row.ReferenceMailSentAt ?? IndianStandardTime.Now;

            if (request.IsJoined)
            {
                // ? Joined
                row.JoinedOrNot = true;
                row.TentativeDate = null;
            }
            else
            {
                // ? Not Joined
                row.JoinedOrNot = false;

            
                row.TentativeDate = request.NewTentativeDate; // can be null
            }

            AppDbCxt.EmployeeOnboarding.Update(row);
            await AppDbCxt.SaveChangesAsync();

            result.IsSuccess = true;
            result.Message = "Updated successfully.";
            result.Result = true;
            return result;
        }
        public async Task<ApiResponse<EmployeeOnboardingDto>> UpsertEmployeeOnboarding(EmployeeOnboardingDto data, OnboardingWriter writer)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            try
            {
                // Who may write, checked before anything else so a refused caller learns nothing
                // (not even whether an email is already on file). The endpoint is anonymous for the
                // candidate's sake, and it used to trust whatever it was sent: anyone could start an
                // onboarding — which mails the "candidate" from the company — or overwrite any form
                // by its sequential id.
                if (data.Id <= 0 && !writer.IsStaff)
                {
                    result.IsSuccess = false;
                    result.Message = "Only HR can start an onboarding.";
                    return result;
                }

                OnboardingServerFields? existing = null;
                if (data.Id > 0)
                {
                    existing = await AppDbCxt.EmployeeOnboarding.AsNoTracking()
                        .Where(o => o.Id == data.Id)
                        .Select(o => new OnboardingServerFields(o.SecurityStamp, o.ReturnUrl, o.Date, o.CreatedBy))
                        .FirstOrDefaultAsync();
                    if (existing is null)
                    {
                        result.IsSuccess = false;
                        result.Message = "Onboarding record not found!";
                        return result;
                    }
                    // The candidate proves which form is theirs with the key from their link.
                    if (!writer.IsStaff && !SecureToken.Matches(data.SecurityStamp, existing.SecurityStamp))
                    {
                        result.IsSuccess = false;
                        result.Message = "This onboarding link is no longer valid. Please ask HR for a new one.";
                        return result;
                    }
                }

                // The email check used to run only when adding an onboardee, so an edit could put
                // two candidates on one address — and the address is what the onboarding link, the
                // reminder mails and the move-to-employee step all key on.
                if (!string.IsNullOrWhiteSpace(data.ExternalEmailId))
                {
                    var externalEmail = data.ExternalEmailId.ToLower();
                    var taken = await AppDbCxt.EmployeeOnboarding.AsNoTracking()
                        .AnyAsync(o => o.Id != data.Id && o.ExternalEmailId.ToLower() == externalEmail);
                    if (taken)
                    {
                        result.IsSuccess = false;
                        result.Message = "Email already exist!";
                        return result;
                    }
                }

                if (existing is not null)
                {
                    // Fields only the server sets. The form posts the whole record back, so without
                    // this a submission could rewrite its own key, its link, when it was started or
                    // who started it.
                    data.SecurityStamp = existing.SecurityStamp;
                    data.ReturnUrl = existing.ReturnUrl;
                    data.Date = existing.Date;
                    data.CreatedBy = existing.CreatedBy;

                    data.IsReplied = true;
                    data.ResponceDate = IndianStandardTime.Now;
                    AppDbCxt.DetachTrackedGraph(data);
                    AppDbCxt.EmployeeOnboarding.Update(data);
                    await AppDbCxt.SaveChangesAsync();
                }
                else
                {

                    var key = SecureToken.Generate();
                    var returnUrl = $"{data.BaseUrl}/EmployeeOnBoarding/{key}";
                    data.ReturnUrl = returnUrl;
                    data.SecurityStamp = key;
                    data.Date = IndianStandardTime.Now;
                    data.CreatedBy = writer.Name;
                    AppDbCxt.EmployeeOnboarding.Add(data);
                    await AppDbCxt.SaveChangesAsync();
                    data.ManagerMobile = AppDbCxt.Employee.Where(o => o.EmailId == data.ReportingTo).Select(o => o.MobileNumber).FirstOrDefault();
                    data.CompanyName = AppDbCxt.Company.Where(o => o.CompanyCode == data.CompanyCode).Select(o => o.Name).FirstOrDefault();
                    result.Result = data;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
            result.Result = data;
            result.IsSuccess = true;
            result.Message = "Successfully Added!";
            return result;
        }

        private sealed record OnboardingServerFields(string SecurityStamp, string ReturnUrl, DateTime Date, string? CreatedBy);

        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataByKey(string key)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            try
            {
                var data = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.SecurityStamp == key);
                if (data == null)
                {
                    result.Message = "You have already Updated your details";
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }

        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataById(int id)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            try
            {
                var data = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.Id == id);
                if (data == null)
                {
                    result.Message = "No Data Found in Database!";
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }

        public async Task<ApiResponse<EmployeeFilesMapping>> UpsertEmployeeFilesAsync(EmployeeFilesMapping data)
        {
            var result = new ApiResponse<EmployeeFilesMapping>();
            var existingData = await AppDbCxt.EmployeeFilesMapping.FirstOrDefaultAsync(e => e.EmployeeId == data.EmployeeId);

            if (existingData != null)
            {
                if (!string.IsNullOrEmpty(data.AadhaarFile)) existingData.AadhaarFile = data.AadhaarFile;
                if (!string.IsNullOrEmpty(data.PanFile)) existingData.PanFile = data.PanFile;
                if (!string.IsNullOrEmpty(data.BankPassbookFile)) existingData.BankPassbookFile = data.BankPassbookFile;
                if (!string.IsNullOrEmpty(data.CertificateFile)) existingData.CertificateFile = data.CertificateFile;
                if (!string.IsNullOrEmpty(data.ProfilePhotoFile)) existingData.ProfilePhotoFile = data.ProfilePhotoFile;
                if (!string.IsNullOrEmpty(data.ResumeFile)) existingData.ResumeFile = data.ResumeFile;
                if (!string.IsNullOrEmpty(data.Payslip1File)) existingData.Payslip1File = data.Payslip1File;
                if (!string.IsNullOrEmpty(data.Payslip2File)) existingData.Payslip2File = data.Payslip2File;
                if (!string.IsNullOrEmpty(data.Payslip3File)) existingData.Payslip3File = data.Payslip3File;
                AppDbCxt.EmployeeFilesMapping.Update(existingData);
            }
            else
            {
                AppDbCxt.EmployeeFilesMapping.Add(data);
            }

            await AppDbCxt.SaveChangesAsync();
            return result;
        }

        public async Task<EmployeeFilesMapping> GetEmployeeFilesById(int id)
        {
            return AppDbCxt.EmployeeFilesMapping.FirstOrDefault(o => o.EmployeeId == id);
        }

        public async Task<IEnumerable<EmployeeFilesMapping>> GetAllEmployeeFileMap()
        {
            try
            {
                return AppDbCxt.EmployeeFilesMapping.ToList();
            }
            catch
            {
                return null;
            }
        }

        public async Task<Dictionary<int, string>> GetEmployeePhotoMap()
        {
            try
            {
                return await AppDbCxt.EmployeeFilesMapping
                    .AsNoTracking()
                    .Where(f => !string.IsNullOrEmpty(f.ProfilePhotoFile))
                    .Select(f => new { f.EmployeeId, f.ProfilePhotoFile })
                    .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);
            }
            catch
            {
                return new Dictionary<int, string>();
            }
        }

        public async Task<EmployeeOnboardingDto> ShareFormWithOnboardeeViaEmail(int id)
        {
            EmployeeOnboardingDto result = null;
            result = await AppDbCxt.EmployeeOnboarding.FindAsync(id);
            if (result != null)
            {
                result.IsReplied = false;
                AppDbCxt.EmployeeOnboarding.Update(result);
                AppDbCxt.SaveChanges();
                result.CompanyName = await AppDbCxt.Company.Where(o => o.CompanyCode == result.CompanyCode).Select(o => o.Name).FirstOrDefaultAsync();
            }
            return result;
        }
    }
}
