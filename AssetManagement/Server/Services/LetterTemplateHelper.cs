using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Dto.Models;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace AssetManagement.Server.Services
{
    /// <summary>
    /// Builds the initial editable HTML for Offer/Appointment letters from employee
    /// data, and converts finalized HTML back to a downloadable .docx. Templates are
    /// seeded from the company's Word letter formats; HR edits them in the browser.
    /// </summary>
    public static class LetterTemplateHelper
    {
        public static Dictionary<string, string> BuildReplacements(Employee employee, Company? company, GenerateLetterDraftRequest request)
        {
            var letterDate = request.LetterDate == default ? DateTime.Today : request.LetterDate;
            var doj = employee.DateOfJoin == default
                ? "________________"
                : employee.DateOfJoin.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

            var address = string.IsNullOrWhiteSpace(employee.PermanentAddress)
                ? employee.CurrentAddress
                : employee.PermanentAddress;

            var signerName = string.IsNullOrWhiteSpace(request.SignerName) ? "Anil Dara" : request.SignerName;
            var signerDesignation = string.IsNullOrWhiteSpace(request.SignerDesignation) ? "Authorized Signatory" : request.SignerDesignation;

            return new Dictionary<string, string>
            {
                ["{LetterDate}"] = letterDate.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
                ["{RefYear}"] = letterDate.Year.ToString(CultureInfo.InvariantCulture),
                ["{Title}"] = string.IsNullOrWhiteSpace(request.Title) ? (employee.Title ?? "Mr./Ms.") : request.Title,
                ["{EmployeeName}"] = employee.EmployeeName ?? string.Empty,
                ["{Address}"] = string.IsNullOrWhiteSpace(address) ? "________________" : address,
                ["{Phone}"] = string.IsNullOrWhiteSpace(employee.MobileNumber) ? "________________" : employee.MobileNumber,
                ["{Designation}"] = string.IsNullOrWhiteSpace(employee.Designation) ? "________________" : employee.Designation,
                ["{DateOfJoining}"] = doj,
                ["{ReportingManager}"] = string.IsNullOrWhiteSpace(employee.ReportingTo) ? "________________" : employee.ReportingTo,
                ["{Department}"] = string.IsNullOrWhiteSpace(employee.Department) ? "________________" : employee.Department,
                ["{CompanyName}"] = company?.Name ?? "Credent Infotech Solutions LLP",
                ["{PlaceOfPosting}"] = company != null && !string.IsNullOrWhiteSpace(company.Address) ? company.Address : "Delhi",
                ["{SignerName}"] = signerName,
                ["{SignerDesignation}"] = signerDesignation,
            };
        }

        public static string BuildDraftHtml(LetterType letterType, IReadOnlyDictionary<string, string> replacements)
        {
            var template = letterType == LetterType.Offer ? OfferTemplate : AppointmentTemplate;
            foreach (var kv in replacements)
                template = template.Replace(kv.Key, System.Net.WebUtility.HtmlEncode(kv.Value ?? string.Empty));
            return template;
        }

        public static string BuildSubject(LetterType letterType, string employeeName)
            => (letterType == LetterType.Offer ? "Offer of Employment" : "Appointment Letter") + " - " + employeeName;

        /// <summary>Converts the finalized letter HTML into a Word document byte array.</summary>
        public static async Task<byte[]> ConvertHtmlToDocxAsync(string html)
        {
            using var ms = new MemoryStream();
            using (var document = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
            {
                var mainPart = document.AddMainDocumentPart();
                mainPart.Document = new Document(new Body());

                var converter = new HtmlToOpenXml.HtmlConverter(mainPart);
                await converter.ParseHtml(html ?? string.Empty);

                mainPart.Document.Save();
            }
            return ms.ToArray();
        }

        /// <summary>
        /// Fills the company .docx template in place — replacing any {tokens} while
        /// preserving ALL original formatting, letterhead, images and styles — and
        /// returns the resulting Word document bytes. If the template has no tokens,
        /// the exact template is returned unchanged.
        /// </summary>
        public static async Task<byte[]> FillTemplateDocxAsync(Stream docxStream, IReadOnlyDictionary<string, string> replacements)
        {
            using var ms = new MemoryStream();
            await docxStream.CopyToAsync(ms);
            ms.Position = 0;
            using (var document = WordprocessingDocument.Open(ms, true))
            {
                ReplacePlaceholders(document, replacements);
            }
            return ms.ToArray();
        }

        public static async Task<string> BuildDraftHtmlFromDocxStreamAsync(Stream docxStream, Dictionary<string, string> replacements)
        {
            using var memoryStream = new MemoryStream();
            await docxStream.CopyToAsync(memoryStream);
            memoryStream.Position = 0;

            using (var document = WordprocessingDocument.Open(memoryStream, true))
            {
                ReplacePlaceholders(document, replacements);
                
                var body = document.MainDocumentPart?.Document.Body;
                if (body == null) return string.Empty;

                var htmlBuilder = new System.Text.StringBuilder();
                foreach (var child in body.ChildElements)
                {
                    if (child is Paragraph p)
                    {
                        htmlBuilder.Append(ParseParagraphToHtml(p));
                    }
                    else if (child is Table t)
                    {
                        htmlBuilder.Append(ParseTableToHtml(t));
                    }
                }
                return htmlBuilder.ToString();
            }
        }

        private static void ReplacePlaceholders(WordprocessingDocument document, IReadOnlyDictionary<string, string> replacements)
        {
            var body = document.MainDocumentPart?.Document.Body;
            if (body == null) return;

            foreach (var replacement in replacements)
            {
                ReplacePlaceholder(body, replacement.Key, replacement.Value);
            }

            document.MainDocumentPart?.Document.Save();
        }

        private static void ReplacePlaceholder(Body body, string placeholder, string replacement)
        {
            var textElements = body.Descendants<Text>().ToList();
            if (textElements.Count == 0) return;

            var fullText = string.Concat(textElements.Select(t => t.Text));
            var matchIndex = fullText.IndexOf(placeholder, StringComparison.Ordinal);
            while (matchIndex >= 0)
            {
                var remaining = placeholder.Length;
                var currentIndex = 0;
                var started = false;

                foreach (var textElement in textElements)
                {
                    var text = textElement.Text;
                    var length = text.Length;

                    if (currentIndex + length <= matchIndex)
                    {
                        currentIndex += length;
                        continue;
                    }

                    var startIndex = Math.Max(0, matchIndex - currentIndex);
                    var charactersToConsume = Math.Min(length - startIndex, remaining);

                    if (!started)
                    {
                        textElement.Text = text.Substring(0, startIndex) + replacement + text.Substring(startIndex + charactersToConsume);
                        started = true;
                    }
                    else
                    {
                        textElement.Text = text.Remove(startIndex, charactersToConsume);
                    }

                    remaining -= charactersToConsume;
                    currentIndex += length;

                    if (remaining <= 0) break;
                }

                fullText = string.Concat(textElements.Select(t => t.Text));
                matchIndex = fullText.IndexOf(placeholder, StringComparison.Ordinal);
            }
        }

        private static string ParseParagraphToHtml(Paragraph p)
        {
            var alignment = p.ParagraphProperties?.Justification?.Val?.Value;
            var textAlign = "left";
            if (alignment == JustificationValues.Right) textAlign = "right";
            else if (alignment == JustificationValues.Center) textAlign = "center";
            else if (alignment == JustificationValues.Both) textAlign = "justify";

            var style = $"text-align:{textAlign};";
            
            var numPr = p.ParagraphProperties?.NumberingProperties;
            var isListItem = numPr != null;

            var tag = isListItem ? "li" : "p";
            var builder = new System.Text.StringBuilder();
            builder.Append($"<{tag} style=\"{style}\">");

            foreach (var run in p.Descendants<Run>())
            {
                var text = run.Descendants<Text>().FirstOrDefault()?.Text;
                if (string.IsNullOrEmpty(text)) continue;

                var isBold = run.RunProperties?.Bold != null;
                var isItalic = run.RunProperties?.Italic != null;
                var isUnderline = run.RunProperties?.Underline != null;

                var textHtml = System.Net.WebUtility.HtmlEncode(text);
                if (isBold) textHtml = $"<strong>{textHtml}</strong>";
                if (isItalic) textHtml = $"<em>{textHtml}</em>";
                if (isUnderline) textHtml = $"<u>{textHtml}</u>";

                builder.Append(textHtml);
            }

            builder.Append($"</{tag}>");
            
            if (isListItem)
            {
                return $"<p style=\"margin-left: 24px; {style}\">" + builder.ToString().Replace($"<{tag} style=\"{style}\">", "").Replace($"</{tag}>", "") + "</p>";
            }

            return builder.ToString();
        }

        private static string ParseTableToHtml(Table t)
        {
            var builder = new System.Text.StringBuilder();
            builder.Append("<table class=\"table table-bordered\" style=\"width:100%; border-collapse: collapse;\">");
            foreach (var row in t.Descendants<TableRow>())
            {
                builder.Append("<tr>");
                foreach (var cell in row.Descendants<TableCell>())
                {
                    builder.Append("<td style=\"border: 1px solid #dee2e6; padding: 8px; vertical-align: top;\">");
                    foreach (var cellChild in cell.ChildElements)
                    {
                        if (cellChild is Paragraph p)
                        {
                            builder.Append(ParseParagraphToHtml(p));
                        }
                    }
                    builder.Append("</td>");
                }
                builder.Append("</tr>");
            }
            builder.Append("</table>");
            return builder.ToString();
        }

        // ---- Seed templates (transcribed from the company Word formats) --------

        private const string SignatureBlock = @"
<p>Yours faithfully,<br/>For {CompanyName}</p>
<p>&nbsp;</p>
<p><strong>{SignerName}</strong><br/>{SignerDesignation}</p>";

        private const string OfferTemplate = @"
<p style=""text-align:right;""><strong>Date:</strong> {LetterDate}</p>
<p>Ref. No.: CIS/{RefYear}/______</p>
<p>To,<br/>{Title} {EmployeeName}<br/>{Address}<br/>{Phone}</p>
<p><strong>Subject: Offer of Employment for the Position of {Designation}</strong></p>
<p>Dear {Title} {EmployeeName},</p>
<p>We are pleased to offer you employment with {CompanyName} for the position of <strong>{Designation}</strong>.</p>
<p>Based on your qualifications, experience, and successful completion of our selection process, we are delighted to welcome you to our organization. We believe your knowledge, skills, and commitment will contribute significantly to our continued growth and success.</p>
<p>You are requested to join the Company on <strong>{DateOfJoining}</strong>.</p>
<p><strong>Employment Details:</strong></p>
<p>Your designation will be <strong>{Designation}</strong> and you will be based at our {PlaceOfPosting} office. You will report directly to {ReportingManager} or any other person authorized by the Company.</p>
<p>Your employment will be on a full-time basis, and you will initially be on probation for a period of three (3) months from your date of joining. Based on your performance and conduct during the probation period, the Company may confirm your employment or extend the probation period if required.</p>
<p>Your annual Cost to Company (CTC) shall be &#8377;______________ (Rupees ______________ Only). A detailed salary structure is enclosed as Annexure I.</p>
<h3>Terms &amp; Conditions</h3>
<p><strong>1. Appointment:</strong> Your appointment is subject to your acceptance of the terms and conditions contained in this Offer Letter and successful completion of all pre-employment formalities.</p>
<p><strong>2. Background Verification:</strong> This offer is subject to satisfactory Background Verification, including verification of your educational qualifications, previous employment, identity, address and references. If any information or document submitted by you is found to be false or suppressed, the Company reserves the right to withdraw this offer or terminate your employment without notice.</p>
<p><strong>3. Probation:</strong> You shall remain on probation for three (3) months from the date of joining. Confirmation of employment shall be communicated separately in writing.</p>
<p><strong>4. Duties and Responsibilities:</strong> You shall faithfully perform all duties assigned to you and devote your full working time, skill, and attention to the business of the Company.</p>
<p><strong>5. Working Hours:</strong> Your working hours shall be as prescribed by the Company from time to time.</p>
<p><strong>6. Compensation:</strong> Your compensation shall be governed by the Company's salary structure and payroll policies. Statutory deductions such as Income Tax, Provident Fund and Professional Tax shall be made from your salary.</p>
<p><strong>7. Confidentiality:</strong> During and after your employment, you shall maintain complete confidentiality regarding all Company and client information, business strategies, source code, trade secrets, and other confidential information.</p>
<p><strong>8. Intellectual Property:</strong> Any invention, software, documentation, source code or intellectual property developed by you during your employment shall remain the exclusive property of {CompanyName}.</p>
<p><strong>9. Conflict of Interest:</strong> You shall not engage in any other employment, consultancy or business activity during your employment without prior written approval from the Company.</p>
<p><strong>10. Code of Conduct:</strong> You shall abide by all Company policies, including the Code of Conduct, Information Security Policy, Confidentiality Policy, Leave Policy and IT Usage Policy.</p>
<p><strong>11. Transfer:</strong> The Company reserves the right to transfer you to any office, branch, client location or project site anywhere in India.</p>
<p><strong>12. Notice Period:</strong> Upon confirmation, either party may terminate the employment by giving 60 days' written notice or salary in lieu thereof.</p>
<p><strong>13. Termination:</strong> The Company reserves the right to terminate your employment without notice in cases of fraud, misrepresentation, gross misconduct, breach of confidentiality or violation of Company policies.</p>
<p><strong>14. Company Property:</strong> Upon cessation of employment, you shall return all Company property including laptops, access cards, documents and any other assets belonging to the Company.</p>
<p><strong>15. Statutory Compliance:</strong> Your employment shall be governed by all applicable laws of India.</p>
<p><strong>16. Acceptance of Offer:</strong> This offer shall remain valid for seven (7) calendar days from the date of issue. Kindly sign and return a copy of this Offer Letter as confirmation of your acceptance.</p>
<p>We welcome you to {CompanyName} and look forward to a long, successful and mutually rewarding professional association.</p>
" + SignatureBlock + @"
<p>&nbsp;</p>
<p>Candidate Name: _______________________<br/>Signature: _____________________________</p>";

        private const string AppointmentTemplate = @"
<p style=""text-align:right;""><strong>Date:</strong> {LetterDate}</p>
<p>Ref. No.: CIS/{RefYear}/______</p>
<p>To,<br/>{Title} {EmployeeName}<br/>{Address}<br/>{Phone}</p>
<p><strong>Subject: Appointment as {Designation}</strong></p>
<p>Dear {Title} {EmployeeName},</p>
<p>Following your acceptance of our Offer of Employment, we are pleased to appoint you as <strong>{Designation}</strong> with {CompanyName} effective from <strong>{DateOfJoining}</strong>.</p>
<p>We welcome you to our organization and look forward to your valuable contribution. Your employment shall be governed by the following terms and conditions.</p>
<p><strong>1. Designation:</strong> You are appointed as {Designation}. You shall report to {ReportingManager} or any other person authorized by the Company from time to time.</p>
<p><strong>2. Department:</strong> You shall be a part of the {Department} Department.</p>
<p><strong>3. Place of Posting:</strong> Your initial place of posting shall be {PlaceOfPosting}. Based on business requirements, the Company reserves the right to transfer you to any office, branch, project site or client location anywhere in India.</p>
<p><strong>4. Employment Type:</strong> Your employment shall be on a Full-Time basis.</p>
<p><strong>5. Probation:</strong> You shall be on probation for a period of three (3) months from your date of joining. Upon satisfactory completion of probation, your services may be confirmed in writing.</p>
<p><strong>6. Compensation:</strong> Your annual Cost to Company (CTC) shall be &#8377;______________ (Rupees ______________ Only). A detailed salary structure is enclosed as Annexure I. Salary shall be credited monthly to your designated bank account after deduction of applicable statutory dues.</p>
<p><strong>7. Working Days &amp; Hours:</strong> Your working days and office hours shall be as prescribed by the Company or by the client to whom you are assigned.</p>
<p><strong>8. Leave:</strong> You shall be entitled to leave and holidays in accordance with the Company's Leave Policy as amended from time to time.</p>
<p><strong>9. Performance Review:</strong> Your performance shall be reviewed periodically. Salary revisions, promotions or bonuses shall be based on performance, Company policy and management approval, and shall not be deemed automatic.</p>
<p><strong>10. Background Verification:</strong> Your appointment is subject to satisfactory verification of your qualifications, employment history, identity, address and references.</p>
<p><strong>11. Confidentiality:</strong> During your employment and thereafter, you shall maintain strict confidentiality regarding all Company and client information, source code, pricing, customer information and any proprietary information.</p>
<p><strong>12. Intellectual Property:</strong> Any software, source code, inventions, designs or other intellectual property developed by you during your employment shall remain the exclusive property of {CompanyName}.</p>
<p><strong>13. Information Security:</strong> You shall comply with all Information Security and IT policies of the Company and shall not install unauthorized software, share passwords or misuse Company systems.</p>
<p><strong>14. Conflict of Interest:</strong> You shall not engage in any employment, consultancy or business activity that may create a conflict of interest without prior written approval.</p>
<p><strong>15. Code of Conduct:</strong> You shall comply with all Company policies including the Code of Conduct, Attendance Policy, Leave Policy, Information Security Policy and Anti-Harassment Policy.</p>
<p><strong>16. Notice Period:</strong> After confirmation, either party may terminate the employment by giving 30 days' written notice or salary in lieu thereof.</p>
<p><strong>17. Termination:</strong> The Company reserves the right to terminate your employment without notice in cases of fraud, forged documents, gross misconduct, breach of confidentiality or violation of Company policies.</p>
<p><strong>18. Company Property:</strong> Upon cessation of employment, you shall immediately return all Company property including laptops, ID cards, documents and confidential information.</p>
<p><strong>19. Statutory Compliance:</strong> Your employment shall be governed by all applicable laws of India, including provisions relating to Provident Fund, Gratuity and Income Tax.</p>
<p><strong>20. Governing Law:</strong> This Appointment Letter shall be governed by the laws of India, subject to the exclusive jurisdiction of the competent courts at New Delhi.</p>
<p><strong>21. Entire Agreement:</strong> This Appointment Letter, together with the accepted Offer Letter and Company policies, constitutes the complete understanding between you and the Company.</p>
<p><strong>22. Amendment:</strong> Any amendment to this Appointment Letter shall be valid only if made in writing and signed by an authorized representative of the Company.</p>
<p>We welcome you to {CompanyName} and wish you a successful, rewarding and long-term association with the Company.</p>
" + SignatureBlock + @"
<h3>Employee Acceptance</h3>
<p>I, {Title} {EmployeeName}, acknowledge that I have read, understood and accepted the terms and conditions contained in this Appointment Letter.</p>
<p>Employee Name: _______________________<br/>Signature: ____________________________<br/>Date: ________________________________</p>";
    }
}
