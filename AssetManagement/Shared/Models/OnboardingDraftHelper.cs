using System;
using System.Text.RegularExpressions;

namespace AssetManagement.Dto.Models
{
    public static class OnboardingDraftHelper
    {
        public static string NormalizeUserScope(string? userName)
        {
            if (string.IsNullOrWhiteSpace(userName)) return "anon";
            var clean = Regex.Replace(userName.Trim().ToLowerInvariant(), @"[^a-z0-9_]", "_");
            return string.IsNullOrWhiteSpace(clean) ? "anon" : clean;
        }

        public static string BuildScopedDraftKey(string? userScope, int id, string? candidateKey)
        {
            var scope = NormalizeUserScope(userScope);
            if (id > 0)
            {
                return $"onboarding_draft_{scope}_id_{id}";
            }
            if (!string.IsNullOrWhiteSpace(candidateKey))
            {
                return $"onboarding_draft_{scope}_key_{candidateKey.Trim()}";
            }
            return $"onboarding_draft_{scope}_new";
        }

        public static bool IsValidNonEmptyDraft(EmployeeOnboardingDto? draft)
        {
            if (draft == null) return false;
            return !string.IsNullOrWhiteSpace(draft.Name) ||
                   !string.IsNullOrWhiteSpace(draft.ExternalEmailId) ||
                   !string.IsNullOrWhiteSpace(draft.MobileNumber) ||
                   !string.IsNullOrWhiteSpace(draft.AadhaarNumber) ||
                   !string.IsNullOrWhiteSpace(draft.PANNumber) ||
                   !string.IsNullOrWhiteSpace(draft.PermanentAddress) ||
                   !string.IsNullOrWhiteSpace(draft.EmpBankAccNumber);
        }

        public static void OverlayDraftOntoServerModel(EmployeeOnboardingDto serverModel, EmployeeOnboardingDto draft)
        {
            if (serverModel == null || draft == null) return;

            // Preserve authoritative server fields if draft is empty or attempting to blank them out
            if (!string.IsNullOrWhiteSpace(draft.Title)) serverModel.Title = draft.Title;
            if (!string.IsNullOrWhiteSpace(draft.Name)) serverModel.Name = draft.Name;
            if (!string.IsNullOrWhiteSpace(draft.fatherName)) serverModel.fatherName = draft.fatherName;
            if (draft.DateOfBirth != default && draft.DateOfBirth != DateTime.MinValue) serverModel.DateOfBirth = draft.DateOfBirth;
            if (!string.IsNullOrWhiteSpace(draft.ExternalEmailId)) serverModel.ExternalEmailId = draft.ExternalEmailId;
            if (!string.IsNullOrWhiteSpace(draft.MobileNumber)) serverModel.MobileNumber = draft.MobileNumber;
            if (!string.IsNullOrWhiteSpace(draft.EmergencyContactNumber)) serverModel.EmergencyContactNumber = draft.EmergencyContactNumber;
            if (!string.IsNullOrWhiteSpace(draft.AadhaarNumber)) serverModel.AadhaarNumber = draft.AadhaarNumber;
            if (!string.IsNullOrWhiteSpace(draft.PANNumber)) serverModel.PANNumber = draft.PANNumber;
            if (!string.IsNullOrWhiteSpace(draft.PermanentAddress)) serverModel.PermanentAddress = draft.PermanentAddress;
            if (!string.IsNullOrWhiteSpace(draft.PState)) serverModel.PState = draft.PState;
            if (!string.IsNullOrWhiteSpace(draft.PCountry)) serverModel.PCountry = draft.PCountry;
            if (!string.IsNullOrWhiteSpace(draft.PPin)) serverModel.PPin = draft.PPin;
            if (!string.IsNullOrWhiteSpace(draft.CurrentAddress)) serverModel.CurrentAddress = draft.CurrentAddress;
            if (!string.IsNullOrWhiteSpace(draft.CState)) serverModel.CState = draft.CState;
            if (!string.IsNullOrWhiteSpace(draft.CCountry)) serverModel.CCountry = draft.CCountry;
            if (!string.IsNullOrWhiteSpace(draft.CPin)) serverModel.CPin = draft.CPin;
            if (!string.IsNullOrWhiteSpace(draft.EmpBankName)) serverModel.EmpBankName = draft.EmpBankName;
            if (!string.IsNullOrWhiteSpace(draft.EmpAccountName)) serverModel.EmpAccountName = draft.EmpAccountName;
            if (!string.IsNullOrWhiteSpace(draft.EmpBankAccNumber)) serverModel.EmpBankAccNumber = draft.EmpBankAccNumber;
            if (!string.IsNullOrWhiteSpace(draft.EmpBankIfsc)) serverModel.EmpBankIfsc = draft.EmpBankIfsc;
            if (!string.IsNullOrWhiteSpace(draft.SkillIDs)) serverModel.SkillIDs = draft.SkillIDs;
            if (!string.IsNullOrWhiteSpace(draft.TotalYearsOfExperience)) serverModel.TotalYearsOfExperience = draft.TotalYearsOfExperience;
            if (!string.IsNullOrWhiteSpace(draft.PreviousCompanyName)) serverModel.PreviousCompanyName = draft.PreviousCompanyName;
            if (!string.IsNullOrWhiteSpace(draft.PreviousDesignation)) serverModel.PreviousDesignation = draft.PreviousDesignation;
            if (draft.PreviousDateOfJoining != null) serverModel.PreviousDateOfJoining = draft.PreviousDateOfJoining;
            if (draft.LastWorkingDay != null) serverModel.LastWorkingDay = draft.LastWorkingDay;
            if (!string.IsNullOrWhiteSpace(draft.EmployeeEducationDetails)) serverModel.EmployeeEducationDetails = draft.EmployeeEducationDetails;
        }

        public static bool CanSaveOrSubmitRecord(EmployeeOnboardingDto? model, int id, bool loadFailed, out string errorMessage)
        {
            if (loadFailed || model == null)
            {
                errorMessage = "Cannot proceed: onboarding record failed to load or is invalid.";
                return false;
            }

            if (id > 0 && (string.IsNullOrWhiteSpace(model.Name) || string.IsNullOrWhiteSpace(model.ExternalEmailId)))
            {
                errorMessage = "Cannot save or submit blank values over an existing onboarding record.";
                return false;
            }

            errorMessage = string.Empty;
            return true;
        }
    }
}

