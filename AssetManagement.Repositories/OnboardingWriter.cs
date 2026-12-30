namespace AssetManagement.Repositories
{
    /// <summary>
    /// Who is writing an onboarding form. Staff (onboarding.manage) may start one and edit any;
    /// anyone else is the candidate, who may only update the form their link's key opens.
    /// </summary>
    /// <param name="IsStaff">The caller holds onboarding.manage.</param>
    /// <param name="Name">Recorded as who initiated the onboarding when staff start one.</param>
    public sealed record OnboardingWriter(bool IsStaff, string? Name)
    {
        public static readonly OnboardingWriter Candidate = new(false, null);
    }
}
