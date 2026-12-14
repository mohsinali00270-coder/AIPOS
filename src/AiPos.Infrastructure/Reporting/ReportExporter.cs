using System.Globalization;
using System.Text;
using AiPos.Application.DTOs;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AiPos.Infrastructure.Reporting;

/// <summary>Excel, CSV and PDF exports of any report result (7.1).</summary>
public static class ReportExporter
{
    static ReportExporter()
    {
        // QuestPDF Community licence: free for businesses under USD 1M annual revenue. See README.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static (byte[] Content, string ContentType, string Extension) Export(ReportResultDto r, string format) => format switch
    {
        "xlsx" => (Xlsx(r), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx"),
        "csv" => (Csv(r), "text/csv", "csv"),
        "pdf" => (Pdf(r), "application/pdf", "pdf"),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    public static byte[] Xlsx(ReportResultDto r)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Report");
        ws.Cell(1, 1).Value = r.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        for (var c = 0; c < r.Columns.Count; c++)
        {
            var cell = ws.Cell(3, c + 1);
            cell.Value = r.Columns[c].Label;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        }
        var row = 4;
        foreach (var values in r.Rows)
        {
            for (var c = 0; c < r.Columns.Count && c < values.Length; c++) SetCell(ws.Cell(row, c + 1), values[c], r.Columns[c].Format);
            row++;
        }
        if (r.Totals.Count > 0 && r.Columns.Any(c => c.Kind == "dimension"))
        {
            ws.Cell(row, 1).Value = "Total";
            ws.Cell(row, 1).Style.Font.Bold = true;
            for (var c = 0; c < r.Columns.Count; c++)
                if (r.Totals.TryGetValue(r.Columns[c].Key, out var v) && v is not null)
                {
                    SetCell(ws.Cell(row, c + 1), v, r.Columns[c].Format);
                    ws.Cell(row, c + 1).Style.Font.Bold = true;
                }
        }
        ws.SheetView.FreezeRows(3);
        ws.Columns().AdjustToContents(3, Math.Min(row, 300));

        var notes = wb.AddWorksheet("How it was made");
        for (var i = 0; i < r.Explain.Count; i++) notes.Cell(i + 1, 1).Value = r.Explain[i];

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] Csv(ReportResultDto r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', r.Columns.Select(c => Quote(c.Label))));
        foreach (var values in r.Rows) sb.AppendLine(string.Join(',', values.Select(v => Quote(Text(v)))));
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    public static byte[] Pdf(ReportResultDto r)
    {
        var landscape = r.Columns.Count > 5;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(24);
            page.DefaultTextStyle(t => t.FontSize(9));

            page.Header().Column(col =>
            {
                col.Item().Text(r.Title).FontSize(14).Bold();
                col.Item().Text($"Generated {DateTime.UtcNow:dd MMM yyyy HH:mm} UTC").FontColor(Colors.Grey.Darken1);
            });

            page.Content().PaddingTop(10).Column(col =>
            {
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd => { foreach (var _ in r.Columns) cd.RelativeColumn(); });
                    table.Header(h =>
                    {
                        foreach (var c in r.Columns)
                        {
                            var cell = h.Cell().Background(Colors.Grey.Lighten3).Padding(4);
                            (IsNumeric(c.Format) ? cell.AlignRight() : cell).Text(c.Label).Bold();
                        }
                    });
                    foreach (var values in r.Rows)
                        for (var i = 0; i < r.Columns.Count; i++)
                        {
                            var cell = table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3);
                            (IsNumeric(r.Columns[i].Format) ? cell.AlignRight() : cell).Text(Display(i < values.Length ? values[i] : null, r.Columns[i].Format));
                        }
                    if (r.Totals.Count > 0 && r.Columns.Any(c => c.Kind == "dimension"))
                        for (var i = 0; i < r.Columns.Count; i++)
                        {
                            var label = i == 0 ? "Total" : r.Totals.TryGetValue(r.Columns[i].Key, out var v) ? Display(v, r.Columns[i].Format) : "";
                            var cell = table.Cell().Background(Colors.Grey.Lighten4).Padding(3);
                            (IsNumeric(r.Columns[i].Format) ? cell.AlignRight() : cell).Text(label).Bold();
                        }
                });
                col.Item().PaddingTop(12).Text(string.Join("  ", r.Explain)).FontSize(7).FontColor(Colors.Grey.Darken1);
            });

            page.Footer().AlignCenter().Text(x =>
            {
                x.Span("Page ");
                x.CurrentPageNumber();
                x.Span(" of ");
                x.TotalPages();
            });
        })).GeneratePdf();
    }

    /// <summary>Short text version for notifications and AI summaries.</summary>
    public static string ToText(ReportResultDto r, int maxRows = 10)
    {
        var sb = new StringBuilder();
        sb.AppendLine(r.Title);
        foreach (var values in r.Rows.Take(maxRows))
            sb.AppendLine("• " + string.Join(" | ", r.Columns.Select((c, i) => $"{c.Label}: {Display(i < values.Length ? values[i] : null, c.Format)}")));
        if (r.Rows.Count > maxRows) sb.AppendLine($"…and {r.Rows.Count - maxRows} more rows.");
        var totals = r.Columns.Where(c => r.Totals.ContainsKey(c.Key) && r.Totals[c.Key] is not null).Select(c => $"{c.Label}: {Display(r.Totals[c.Key], c.Format)}").ToList();
        if (totals.Count > 0) sb.AppendLine("Total — " + string.Join(", ", totals));
        return sb.ToString();
    }

    public static string Display(object? v, string format) => v switch
    {
        null => "",
        decimal d when format == "money" => d.ToString("N2", CultureInfo.InvariantCulture),
        decimal d when format == "percent" => d.ToString("0.##", CultureInfo.InvariantCulture) + "%",
        decimal d => d.ToString("0.###", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    private static bool IsNumeric(string format) => format is "number" or "money" or "percent";

    private static void SetCell(IXLCell cell, object? v, string format)
    {
        switch (v)
        {
            case null: break;
            case decimal d: cell.Value = (double)d; cell.Style.NumberFormat.Format = format == "money" ? "#,##0.00" : format == "percent" ? "0.00\"%\"" : "#,##0.###"; break;
            case int i: cell.Value = i; break;
            case long l: cell.Value = l; break;
            case double db: cell.Value = db; break;
            default: cell.Value = v.ToString() ?? ""; break;
        }
    }

    private static string Text(object? v) => v switch { null => "", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };

    private static string Quote(string s)
    {
        if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
