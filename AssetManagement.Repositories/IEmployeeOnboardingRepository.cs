using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
 //using static AssetManagement.Repositories.AppRepository;

namespace AssetManagement.Repositories
{
    public interface IEmployeeOnboardingRepository
    {
        Task<EmployeeOnboardingDto> GetEmployeeOnboardingByKey(string key);
        Task<EmployeeOnboardingDto> UpsertConfirmOnboardingAsync(OnBoardingConfirmationDto data);
        Task<ApiResponse<EmployeeOnboardingDto>> UpsertEmployeeOnboarding(EmployeeOnboardingDto data, OnboardingWriter writer);
        Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataByKey(string key);
        Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataById(int id);
        Task<EmployeeOnboardingDto> ShareFormWithOnboardeeViaEmail(int id);
        Task<EmployeeOnboardingDto?> GetOnboardingById(int id);
        Task<bool> UpdateReferenceMailSentAt(int id);
        Task<ApiResponse<bool>> ConfirmReference(ReferenceConfirmRequest request);
        Task<ApiResponse<EmployeeFilesMapping>> UpsertEmployeeFilesAsync(EmployeeFilesMapping data);
        Task<EmployeeFilesMapping> GetEmployeeFilesById(int id);
        Task<IEnumerable<EmployeeFilesMapping>> GetAllEmployeeFileMap();
        Task<Dictionary<int, string>> GetEmployeePhotoMap();
    }
}
