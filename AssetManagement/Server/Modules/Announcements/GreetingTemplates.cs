using System.Net;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// The birthday / work-anniversary message content. The wording is admin-editable (stored in
    /// AppSettings, read through <see cref="GreetingContentService"/>); these are the fallback copies
    /// and the rendering shell.
    ///
    /// Only the <b>message</b> is configurable — HR writes plain text with a couple of placeholders
    /// (<c>{Name}</c>, <c>{Years}</c>, <c>{YearsLabel}</c>). The card shell, header colour and emoji stay
    /// in code so a typo in the form can never produce broken HTML. Email bodies are self-contained
    /// inline-styled HTML (the only thing that renders across Outlook / Gmail / mobile); WhatsApp bodies
    /// are plain text with the gateway's <c>*bold*</c> markup.
    /// </summary>
    public static class GreetingTemplates
    {
        public const string Brand = "Credent Suite";

        // ---- Default content (placeholders: {Name}, {Years}, {YearsLabel}, {Brand}) ----
        public const string DefaultBirthdayEmailSubject = "🎂 Happy Birthday!";
        public const string DefaultBirthdayEmailBody =
            "Wishing you a day filled with happiness and a year filled with joy. Thank you for being a " +
            "valued part of our team — have a fantastic birthday! 🎉";
        public const string DefaultBirthdayWhatsApp =
            "🎂 *Happy Birthday, {Name}!* 🎉\n\nWishing you a fantastic day and a wonderful year ahead. " +
            "Enjoy every moment of your special day!\n\n— Team {Brand}";

        public const string DefaultAnniversaryEmailSubject = "🎊 Happy {YearsLabel} Work Anniversary!";
        public const string DefaultAnniversaryEmailBody =
            "Congratulations on this wonderful milestone. Your dedication, energy and contribution mean " +
            "so much to us. Here's to many more years together! 🙌";
        public const string DefaultAnniversaryWhatsApp =
            "🎊 *Happy Work Anniversary, {Name}!* 🎉\n\nCongratulations on completing *{YearsLabel}* with us " +
            "today. Thank you for your dedication and everything you do. Here's to many more!\n\n— Team {Brand}";

        public static string YearsLabel(int years) => years == 1 ? "1 year" : $"{years} years";

        /// <summary>Fills the placeholders. Applied to plain-text fields (subject, WhatsApp) directly, and
        /// to the email message before it is encoded into the card.</summary>
        public static string Apply(string? template, string name, int years) =>
            (template ?? string.Empty)
                .Replace("{Name}", name)
                .Replace("{YearsLabel}", YearsLabel(years))
                .Replace("{Years}", years.ToString())
                .Replace("{Brand}", Brand);

        // ---- Email cards ----

        public static string BirthdayEmail(string name, string bodyTemplate) => Shell(
            headerFrom: "#f472b6", headerTo: "#a855f7", emoji: "🎂", title: "Happy Birthday!",
            name: name, message: Apply(bodyTemplate, name, 0), badge: null);

        public static string AnniversaryEmail(string name, int years, string bodyTemplate) => Shell(
            headerFrom: "#6366f1", headerTo: "#4338ca", emoji: "🎊", title: "Happy Work Anniversary!",
            name: name, message: Apply(bodyTemplate, name, years),
            badge: years == 1 ? "1 Year" : $"{years} Years");

        /// <summary>The shared card. <paramref name="message"/> is treated as plain text (encoded, with
        /// line breaks preserved) so admin-entered copy can never inject markup; only the name and badge
        /// are otherwise encoded.</summary>
        private static string Shell(string headerFrom, string headerTo, string emoji, string title,
                                    string name, string message, string? badge)
        {
            var safeName = WebUtility.HtmlEncode(name);
            var safeMessage = WebUtility.HtmlEncode(message).Replace("\n", "<br/>");
            var badgeHtml = string.IsNullOrEmpty(badge)
                ? ""
                : $"<div style=\"display:inline-block;margin:0 0 10px;padding:8px 20px;border-radius:999px;" +
                  $"background:#fffbeb;border:1px solid #fde68a;color:#b45309;font-size:15px;font-weight:700;" +
                  $"letter-spacing:.3px;\">🏆 {WebUtility.HtmlEncode(badge)}</div><br/>";

            return
$@"<div style=""margin:0;padding:0;background:#f1f5f9;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f1f5f9;padding:24px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""520"" cellpadding=""0"" cellspacing=""0"" style=""max-width:520px;width:100%;background:#ffffff;border-radius:16px;overflow:hidden;box-shadow:0 6px 24px rgba(15,23,42,.08);font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;"">
        <tr><td style=""background:{headerFrom};background:linear-gradient(135deg,{headerFrom},{headerTo});padding:38px 24px;text-align:center;"">
          <div style=""font-size:58px;line-height:1;"">{emoji}</div>
          <div style=""margin-top:12px;color:#ffffff;font-size:24px;font-weight:800;letter-spacing:-.3px;"">{title}</div>
        </td></tr>
        <tr><td style=""padding:32px 34px 6px;text-align:center;"">
          {badgeHtml}
          <div style=""font-size:20px;font-weight:700;color:#0f172a;margin:2px 0 14px;"">Dear {safeName},</div>
          <div style=""font-size:15px;line-height:1.7;color:#475569;"">{safeMessage}</div>
        </td></tr>
        <tr><td style=""padding:26px 34px 34px;text-align:center;"">
          <div style=""border-top:1px solid #e2e8f0;padding-top:18px;font-size:13px;color:#94a3b8;"">
            With warm wishes,<br/><span style=""color:#475569;font-weight:600;"">Team {Brand}</span>
          </div>
        </td></tr>
      </table>
    </td></tr>
  </table>
</div>";
        }
    }
}
