namespace AssetManagement.Dto.Modules.Announcements
{
    /// <summary>
    /// The admin-editable content of the automated birthday / work-anniversary wishes. Each field is a
    /// template that may use the placeholders {Name}, {Years} and {YearsLabel} (e.g. "3 years").
    /// The email <em>message</em> is the paragraph inside the branded card — not the whole HTML.
    /// </summary>
    public class GreetingSettingsDto
    {
        public string BirthdayEmailSubject { get; set; } = string.Empty;
        public string BirthdayEmailBody { get; set; } = string.Empty;
        public string BirthdayWhatsApp { get; set; } = string.Empty;

        public string AnniversaryEmailSubject { get; set; } = string.Empty;
        public string AnniversaryEmailBody { get; set; } = string.Empty;
        public string AnniversaryWhatsApp { get; set; } = string.Empty;
    }
}
