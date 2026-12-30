using System;
using AssetManagement.Dto.Models;
using Xunit;

namespace AssetManagement.Tests
{
    public class OnboardingDraftHardeningTests
    {
        [Fact]
        public void DraftKeyScoping_IsIsolated_BetweenDifferentUsers_ForSameRecord()
        {
            const int recordId = 186;
            var aanchalUser = "aanchal@credent.com";
            var tanmayUser = "tanmay@credent.com";

            var aanchalKey = OnboardingDraftHelper.BuildScopedDraftKey(aanchalUser, recordId, null);
            var tanmayKey = OnboardingDraftHelper.BuildScopedDraftKey(tanmayUser, recordId, null);

            Assert.Equal("onboarding_draft_aanchal_credent_com_id_186", aanchalKey);
            Assert.Equal("onboarding_draft_tanmay_credent_com_id_186", tanmayKey);
            Assert.NotEqual(aanchalKey, tanmayKey);
        }

        [Fact]
        public void DraftKeyScoping_IsIsolated_BetweenDifferentRecords_ForSameUser()
        {
            var user = "hr.user@credent.com";

            var key186 = OnboardingDraftHelper.BuildScopedDraftKey(user, 186, null);
            var key187 = OnboardingDraftHelper.BuildScopedDraftKey(user, 187, null);

            Assert.Equal("onboarding_draft_hr_user_credent_com_id_186", key186);
            Assert.Equal("onboarding_draft_hr_user_credent_com_id_187", key187);
            Assert.NotEqual(key186, key187);
        }

        [Fact]
        public void DraftKeyScoping_SupportsCandidateKey_AndNewForms()
        {
            var candidateKey = OnboardingDraftHelper.BuildScopedDraftKey(null, 0, "token_xyz_123");
            var newFormKey = OnboardingDraftHelper.BuildScopedDraftKey("hr@credent.com", 0, null);

            Assert.Equal("onboarding_draft_anon_key_token_xyz_123", candidateKey);
            Assert.Equal("onboarding_draft_hr_credent_com_new", newFormKey);
        }

        [Fact]
        public void DraftKeyScoping_NormalizesSpecialCharacters_InUserNames()
        {
            var messyUser = "  DOMAIN\\John.Doe+Special#1@Credent.COM  ";
            var normalized = OnboardingDraftHelper.NormalizeUserScope(messyUser);

            Assert.DoesNotContain(" ", normalized);
            Assert.DoesNotContain("\\", normalized);
            Assert.DoesNotContain("+", normalized);
            Assert.DoesNotContain("#", normalized);
            Assert.DoesNotContain(".", normalized);
            Assert.Equal("domain_john_doe_special_1_credent_com", normalized);
        }

        [Fact]
        public void DraftValidation_RejectsNull_OrEmptyDrafts()
        {
            Assert.False(OnboardingDraftHelper.IsValidNonEmptyDraft(null));

            var emptyDraft = new EmployeeOnboardingDto
            {
                Name = "   ",
                ExternalEmailId = "",
                MobileNumber = "",
                AadhaarNumber = "",
                PANNumber = "",
                PermanentAddress = "",
                EmpBankAccNumber = ""
            };
            Assert.False(OnboardingDraftHelper.IsValidNonEmptyDraft(emptyDraft));

            var validDraft = new EmployeeOnboardingDto
            {
                Name = "Candidate Name",
                ExternalEmailId = "candidate@example.com"
            };
            Assert.True(OnboardingDraftHelper.IsValidNonEmptyDraft(validDraft));
        }

        [Fact]
        public void OverlayDraft_NeverOverwrites_NonEmptyServerFields_WithBlankDraftFields()
        {
            var serverModel = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Server Employee Name",
                ExternalEmailId = "server.employee@example.com",
                CompanyCode = "CREDENT",
                MobileNumber = "9876543210",
                PermanentAddress = "123 Server Street"
            };

            var emptyDraft = new EmployeeOnboardingDto
            {
                Name = "   ",
                ExternalEmailId = "",
                MobileNumber = null!,
                PermanentAddress = "   "
            };

            OnboardingDraftHelper.OverlayDraftOntoServerModel(serverModel, emptyDraft);

            // Server fields must remain completely intact
            Assert.Equal("Server Employee Name", serverModel.Name);
            Assert.Equal("server.employee@example.com", serverModel.ExternalEmailId);
            Assert.Equal("CREDENT", serverModel.CompanyCode);
            Assert.Equal("9876543210", serverModel.MobileNumber);
            Assert.Equal("123 Server Street", serverModel.PermanentAddress);
        }

        [Fact]
        public void OverlayDraft_AppliesCandidateFilledFields_Correctly()
        {
            var serverModel = new EmployeeOnboardingDto
            {
                Id = 0,
                Name = "Candidate Name",
                ExternalEmailId = "candidate@example.com",
                AadhaarNumber = ""
            };

            var populatedDraft = new EmployeeOnboardingDto
            {
                fatherName = "Father Name",
                AadhaarNumber = "123456789012",
                PANNumber = "ABCDE1234F",
                EmpBankName = "HDFC Bank",
                EmpBankAccNumber = "9988776655",
                EmpBankIfsc = "HDFC0001234"
            };

            OnboardingDraftHelper.OverlayDraftOntoServerModel(serverModel, populatedDraft);

            Assert.Equal("Candidate Name", serverModel.Name);
            Assert.Equal("candidate@example.com", serverModel.ExternalEmailId);
            Assert.Equal("Father Name", serverModel.fatherName);
            Assert.Equal("123456789012", serverModel.AadhaarNumber);
            Assert.Equal("ABCDE1234F", serverModel.PANNumber);
            Assert.Equal("HDFC Bank", serverModel.EmpBankName);
            Assert.Equal("9988776655", serverModel.EmpBankAccNumber);
            Assert.Equal("HDFC0001234", serverModel.EmpBankIfsc);
        }

        [Fact]
        public void CanSaveOrSubmitRecord_BlocksBlankValues_ForExistingRecord()
        {
            // Case 1: Load failed
            Assert.False(OnboardingDraftHelper.CanSaveOrSubmitRecord(new EmployeeOnboardingDto(), 186, loadFailed: true, out var err1));
            Assert.Contains("failed to load", err1);

            // Case 2: Model is null
            Assert.False(OnboardingDraftHelper.CanSaveOrSubmitRecord(null, 186, loadFailed: false, out var err2));
            Assert.Contains("failed to load", err2);

            // Case 3: Existing record with empty Name
            var blankNameModel = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "  ",
                ExternalEmailId = "valid@example.com"
            };
            Assert.False(OnboardingDraftHelper.CanSaveOrSubmitRecord(blankNameModel, 186, loadFailed: false, out var err3));
            Assert.Contains("blank values", err3);

            // Case 4: Existing record with empty ExternalEmailId
            var blankEmailModel = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Valid Name",
                ExternalEmailId = ""
            };
            Assert.False(OnboardingDraftHelper.CanSaveOrSubmitRecord(blankEmailModel, 186, loadFailed: false, out var err4));
            Assert.Contains("blank values", err4);

            // Case 5: Valid existing record
            var validModel = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Aanchal Yadav",
                ExternalEmailId = "aanchal@credent.com"
            };
            Assert.True(OnboardingDraftHelper.CanSaveOrSubmitRecord(validModel, 186, loadFailed: false, out var err5));
            Assert.Empty(err5);
        }
    }
}

