using System.Globalization;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;

namespace HospitalitySaaS.Application.Payroll;

public static class PayrollPayslipPdfGenerator
{
    public static byte[] Generate(
        PayrollRun run,
        PayrollLineItem line,
        string staffName,
        IReadOnlyList<PayrollDeductionSnapshot> deductions)
    {
        var currency = line.CurrencyCode ?? string.Empty;
        var header = new[]
        {
            "PAYROLL PAYSLIP",
            $"Employee: {staffName}",
            $"Pay period: {run.PeriodStart:yyyy-MM-dd} to {run.PeriodEnd:yyyy-MM-dd}",
            $"Currency: {currency}",
            string.Empty,
            "EARNINGS",
            $"Basic pay: {Money(line.BasicPay, currency)}",
            $"Overtime pay: {Money(line.OvertimePay, currency)}",
            $"Gross pay: {Money(line.GrossPay, currency)}",
            $"Taxable gross: {Money(line.TaxableGross ?? 0m, currency)}",
            string.Empty,
            "WITHHOLDINGS AND CONTRIBUTIONS"
        };
        var details = deductions
            .Select(deduction =>
                $"{(deduction.IsEmployerContribution ? "Employer" : "Employee")} - {deduction.Name}: {Money(deduction.Amount, currency)}")
            .ToList();
        details.Add($"Employee income tax: {Money(line.EmployeeTaxes, currency)}");
        details.Add($"Employer contributions: {Money(line.EmployerContributions, currency)}");
        details.Add(string.Empty);
        details.Add($"NET PAY: {Money(line.NetPay ?? 0m, currency)}");

        header = header.SelectMany(WrapText).ToArray();
        details = details.SelectMany(WrapText).ToList();
        const int bodyLinesPerPage = 35;
        var bodyPages = details.Chunk(bodyLinesPerPage).ToArray();
        var pages = bodyPages
            .Select((body, index) => index == 0
                ? header.Concat(body).ToArray()
                : new[] { "PAYROLL PAYSLIP - CONTINUED" }
                    .Concat(header.Skip(1).Take(3))
                    .Concat(new[] { string.Empty })
                    .Concat(body)
                    .ToArray())
            .ToArray();

        return BuildPdf(pages);
    }

    private static string Money(decimal amount, string currency) =>
        $"{currency} {amount.ToString("N2", CultureInfo.InvariantCulture)}";

    private static IEnumerable<string> WrapText(string text)
    {
        const int maxLength = 88;
        if (text.Length <= maxLength)
            return [text];
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > maxLength)
            {
                lines.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0)
                current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0)
            lines.Add(current.ToString());
        return lines;
    }

    private static byte[] BuildPdf(IReadOnlyList<string[]> pages)
    {
        using var output = new MemoryStream();
        var offsets = new List<long> { 0 };
        void WriteAscii(string value) => output.Write(Encoding.ASCII.GetBytes(value));
        void BeginObject(int number)
        {
            offsets.Add(output.Position);
            WriteAscii($"{number} 0 obj\n");
        }

        WriteAscii("%PDF-1.4\n");
        BeginObject(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        BeginObject(2);
        var pageReferences = string.Join(" ", Enumerable.Range(0, pages.Count)
            .Select(index => $"{4 + index * 2} 0 R"));
        WriteAscii($"<< /Type /Pages /Kids [{pageReferences}] /Count {pages.Count} >>\nendobj\n");

        BeginObject(3);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        for (var index = 0; index < pages.Count; index++)
        {
            var pageNumber = 4 + index * 2;
            var contentNumber = pageNumber + 1;
            BeginObject(pageNumber);
            WriteAscii(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentNumber} 0 R >>\nendobj\n");

            var content = BuildPageContent(pages[index]);
            BeginObject(contentNumber);
            WriteAscii($"<< /Length {content.Length} >>\nstream\n");
            output.Write(content);
            WriteAscii("endstream\nendobj\n");
        }

        var crossReferenceOffset = output.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            WriteAscii($"{offset:D10} 00000 n \n");
        WriteAscii(
            $"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{crossReferenceOffset}\n%%EOF\n");
        return output.ToArray();
    }

    private static byte[] BuildPageContent(IEnumerable<string> lines)
    {
        using var content = new MemoryStream();
        var y = 800;
        foreach (var line in lines)
        {
            var safeText = ToPdfText(line);
            var operation = $"BT /F1 10 Tf 45 {y} Td ({safeText}) Tj ET\n";
            content.Write(Encoding.ASCII.GetBytes(operation));
            y -= 15;
        }
        return content.ToArray();
    }

    private static string ToPdfText(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            var safeCharacter = character is >= ' ' and <= '~' ? character : '?';
            if (safeCharacter is '\\' or '(' or ')')
                result.Append('\\');
            result.Append(safeCharacter);
        }
        return result.ToString();
    }
}
