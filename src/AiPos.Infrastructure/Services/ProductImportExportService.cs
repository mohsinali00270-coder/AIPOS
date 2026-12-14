using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Persistence;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Services;

/// <summary>
/// Excel template, export and validated import of products (PRD-08). One row per variant; rows with the same
/// Product Name form one product. Custom fields appear as "Label [key]" (product) and "Label [v.key]" (variant).
/// Import validates every row first and saves only when there are no errors.
/// </summary>
public sealed partial class ProductImportExportService(
    AppDbContext db,
    ProductService products,
    ICustomFieldService fields)
{
    private const int MaxRows = 20_000;

    private const string ColProduct = "Product Name";
    private const string ColVariant = "Variant Name";
    private const string ColSku = "SKU";
    private const string ColBarcode = "Barcode";
    private const string ColCategory = "Category";
    private const string ColBrand = "Brand";
    private const string ColUnit = "Unit";
    private const string ColTax = "Tax Group";
    private const string ColCost = "Cost Price";
    private const string ColSale = "Sale Price";
    private const string ColMrp = "MRP";
    private const string ColActive = "Active";

    private static readonly string[] CoreColumns =
        [ColProduct, ColVariant, ColSku, ColBarcode, ColCategory, ColBrand, ColUnit, ColTax, ColCost, ColSale, ColMrp, ColActive];
    private static readonly string[] RequiredColumns = [ColProduct, ColSku, ColSale];

    [GeneratedRegex(@"\[(v\.)?([a-z][a-z0-9_]*)\]\s*$")]
    private static partial Regex CustomHeaderRegex();

    // ------------------------------------------------------------------ template
    public async Task<byte[]> BuildTemplateAsync(CancellationToken ct)
    {
        var (productDefs, variantDefs) = await ImportDefinitionsAsync(ct);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Products");
        var lists = wb.AddWorksheet("Lists");

        var headers = Headers(productDefs, variantDefs, includeCost: true);
        WriteHeader(ws, headers);

        // Sample row
        var sample = new Dictionary<string, string>
        {
            [ColProduct] = "Nestle Milkpak 1L", [ColVariant] = "", [ColSku] = "MILK-1L", [ColBarcode] = "8964000123456",
            [ColCategory] = "Dairy", [ColBrand] = "Nestle", [ColUnit] = "pcs", [ColTax] = "No Tax",
            [ColCost] = "290", [ColSale] = "320", [ColMrp] = "330", [ColActive] = "Yes"
        };
        for (var c = 0; c < headers.Count; c++)
            if (sample.TryGetValue(headers[c], out var v)) ws.Cell(2, c + 1).Value = v;

        // Dropdown lists on a helper sheet
        var listCol = 1;
        async Task AddList(string header, IEnumerable<string> values)
        {
            var items = values.Distinct().ToList();
            var col = headers.IndexOf(header) + 1;
            if (items.Count == 0 || col == 0) return;
            lists.Cell(1, listCol).Value = header;
            for (var i = 0; i < items.Count; i++) lists.Cell(i + 2, listCol).Value = items[i];
            var source = lists.Range(2, listCol, items.Count + 1, listCol);
            ws.Range(2, col, MaxRows + 1, col).CreateDataValidation().List(source, true);
            listCol++;
            await Task.CompletedTask;
        }

        await AddList(ColUnit, await db.Units.Where(u => u.IsActive).Select(u => u.Symbol).ToListAsync(ct));
        await AddList(ColTax, await db.TaxGroups.Where(t => t.IsActive).Select(t => t.Name).ToListAsync(ct));
        await AddList(ColCategory, await db.Categories.Where(c => c.IsActive).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct));
        await AddList(ColBrand, await db.Brands.Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => b.Name).ToListAsync(ct));
        await AddList(ColActive, ["Yes", "No"]);
        foreach (var d in productDefs.Where(d => d.Type is FieldType.Dropdown or FieldType.Boolean))
            await AddList(CustomHeader(d, false), d.Type == FieldType.Boolean ? ["Yes", "No"] : CustomFieldService.Options(d));
        foreach (var d in variantDefs.Where(d => d.Type is FieldType.Dropdown or FieldType.Boolean))
            await AddList(CustomHeader(d, true), d.Type == FieldType.Boolean ? ["Yes", "No"] : CustomFieldService.Options(d));

        lists.Visibility = XLWorksheetVisibility.Hidden;
        ws.Columns().AdjustToContents(1, 2);
        return Save(wb);
    }

    // ------------------------------------------------------------------ export
    public async Task<byte[]> ExportAsync(CancellationToken ct)
    {
        var (productDefs, variantDefs) = await ImportDefinitionsAsync(ct);
        var canCost = await products.CanViewCostAsync(ct);

        var rows = await db.ProductVariants.AsNoTracking()
            .Include(v => v.Product).ThenInclude(p => p.Category)
            .Include(v => v.Product).ThenInclude(p => p.Brand)
            .Include(v => v.Product).ThenInclude(p => p.BaseUnit)
            .Include(v => v.Product).ThenInclude(p => p.TaxGroup)
            .Include(v => v.Barcodes)
            .OrderBy(v => v.Product.Name).ThenByDescending(v => v.IsDefault).ThenBy(v => v.Sku)
            .Take(100_000)
            .AsSplitQuery()
            .ToListAsync(ct);

        var productReader = await fields.GetReaderAsync(CustomFieldEntity.Product, ct);
        var variantReader = await fields.GetReaderAsync(CustomFieldEntity.ProductVariant, ct);

        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Products");
        var headers = Headers(productDefs, variantDefs, canCost);
        WriteHeader(ws, headers);

        var r = 2;
        foreach (var v in rows)
        {
            var p = v.Product;
            var values = new Dictionary<string, object?>
            {
                [ColProduct] = p.Name, [ColVariant] = v.Name, [ColSku] = v.Sku,
                [ColBarcode] = string.Join(", ", v.Barcodes.Select(b => b.Barcode)),
                [ColCategory] = p.Category?.Name, [ColBrand] = p.Brand?.Name, [ColUnit] = p.BaseUnit.Symbol,
                [ColTax] = p.TaxGroup?.Name, [ColCost] = canCost ? v.CostPrice : null, [ColSale] = v.SalePrice,
                [ColMrp] = v.Mrp, [ColActive] = v.IsActive && p.IsActive ? "Yes" : "No"
            };
            foreach (var (k, el) in productReader.Read(p.CustomFields)) values[HeaderFor(productDefs, k, false)] = Display(el);
            foreach (var (k, el) in variantReader.Read(v.CustomFields)) values[HeaderFor(variantDefs, k, true)] = Display(el);

            for (var c = 0; c < headers.Count; c++)
            {
                if (!values.TryGetValue(headers[c], out var val) || val is null) continue;
                var cell = ws.Cell(r, c + 1);
                switch (val)
                {
                    case decimal d: cell.Value = (double)d; break;
                    case bool b: cell.Value = b ? "Yes" : "No"; break;
                    default: cell.Value = val.ToString() ?? ""; break;
                }
            }
            r++;
        }

        ws.Columns().AdjustToContents(1, Math.Min(r, 200));
        return Save(wb);
    }

    // ------------------------------------------------------------------ import
    public async Task<ImportResultDto> ImportAsync(Stream file, bool commit, bool createMissing, CancellationToken ct)
    {
        var errors = new List<ImportErrorDto>();
        XLWorkbook wb;
        try { wb = new XLWorkbook(file); }
        catch (Exception) { throw new BadRequestException("The file is not a valid .xlsx workbook."); }

        using (wb)
        {
            var ws = wb.Worksheets.First();
            var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            if (lastRow - 1 > MaxRows) throw new BadRequestException($"Maximum {MaxRows} rows per file.");

            // ---- headers
            var (productDefs, variantDefs) = await ImportDefinitionsAsync(ct);
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var customColumns = new List<(int Col, string Header, FieldDefinition Def, bool IsVariant)>();
            var lastCol = ws.Row(1).LastCellUsed()?.Address.ColumnNumber ?? 0;
            for (var c = 1; c <= lastCol; c++)
            {
                var header = ws.Cell(1, c).GetString().Trim().TrimEnd('*').Trim();
                if (header.Length == 0) continue;

                var m = CustomHeaderRegex().Match(header);
                if (m.Success)
                {
                    var isVariant = m.Groups[1].Success;
                    var def = (isVariant ? variantDefs : productDefs).FirstOrDefault(d => d.Key == m.Groups[2].Value);
                    if (def is null) errors.Add(new ImportErrorDto(1, header, "Unknown custom field."));
                    else customColumns.Add((c, header, def, isVariant));
                }
                else if (CoreColumns.Contains(header, StringComparer.OrdinalIgnoreCase)) columns[header] = c;
                else errors.Add(new ImportErrorDto(1, header, "Unknown column (ignored)."));
            }
            foreach (var req in RequiredColumns.Where(rc => !columns.ContainsKey(rc)))
                errors.Add(new ImportErrorDto(1, req, "Required column is missing."));
            if (errors.Any(e => e.Message.StartsWith("Required"))) return Result(lastRow - 1, 0, 0, 0, 0, false, errors);

            string? Get(IXLRow row, string col) => columns.TryGetValue(col, out var c) ? Text(row.Cell(c)) : null;

            // ---- lookups
            var units = await db.Units.ToListAsync(ct);
            var taxes = await db.TaxGroups.ToListAsync(ct);
            var categories = (await db.Categories.ToListAsync(ct)).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var brands = (await db.Brands.ToListAsync(ct)).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var defaultUnit = units.FirstOrDefault(u => u.Symbol == "pcs") ?? units.FirstOrDefault();

            // ---- group rows by product name
            var groups = new List<(string Name, List<IXLRow> Rows)>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var rn = 2; rn <= lastRow; rn++)
            {
                var row = ws.Row(rn);
                if (row.IsEmpty()) continue;
                var name = Get(row, ColProduct);
                if (string.IsNullOrWhiteSpace(name)) { errors.Add(new ImportErrorDto(rn, ColProduct, "Product name is required.")); continue; }
                if (!index.TryGetValue(name, out var gi)) { index[name] = gi = groups.Count; groups.Add((name, [])); }
                groups[gi].Rows.Add(row);
            }

            var batch = new BatchReservations();
            int pCreated = 0, pUpdated = 0, vCreated = 0, vUpdated = 0, total = groups.Sum(g => g.Rows.Count);

            foreach (var (name, rows) in groups)
            {
                var first = rows[0];
                var firstRow = first.RowNumber();
                var rowErrors = new List<ImportErrorDto>();

                // Existing product: by any SKU in the group
                var groupSkus = rows.Select(r => Get(r, ColSku)?.ToUpperInvariant()).Where(s => s is not null).ToList();
                var existingId = await db.ProductVariants.Where(v => groupSkus.Contains(v.Sku)).Select(v => (Guid?)v.ProductId).FirstOrDefaultAsync(ct);
                var existing = existingId is Guid pid ? await products.LoadForEditAsync(pid, ct) : null;

                // ---- product-level values from the first row
                Guid? ResolveRef<T>(string column, Dictionary<string, T> map, Func<string, T>? create) where T : Domain.Common.BaseEntity
                {
                    var text = Get(first, column);
                    if (text is null) return null;
                    if (map.TryGetValue(text, out var found)) return found.Id;
                    if (create is null) { rowErrors.Add(new ImportErrorDto(firstRow, column, $"'{text}' not found.")); return null; }
                    var created = create(text);
                    map[text] = created;
                    return created.Id;
                }

                var categoryId = ResolveRef(ColCategory, categories, createMissing ? (string n) => { var c = new Category { Name = n }; db.Categories.Add(c); return c; } : null)
                                 ?? existing?.CategoryId;
                var brandId = ResolveRef(ColBrand, brands, createMissing ? (string n) => { var b = new Brand { Name = n }; db.Brands.Add(b); return b; } : null)
                              ?? existing?.BrandId;

                Guid? unitId = existing?.BaseUnitId ?? defaultUnit?.Id;
                var unitText = Get(first, ColUnit);
                if (unitText is not null)
                {
                    var u = units.FirstOrDefault(x => x.Symbol.Equals(unitText, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(unitText, StringComparison.OrdinalIgnoreCase));
                    if (u is null) rowErrors.Add(new ImportErrorDto(firstRow, ColUnit, $"Unit '{unitText}' not found."));
                    else unitId = u.Id;
                }

                Guid? taxId = existing?.TaxGroupId;
                var taxText = Get(first, ColTax);
                if (taxText is not null)
                {
                    var t = taxes.FirstOrDefault(x => x.Name.Equals(taxText, StringComparison.OrdinalIgnoreCase));
                    if (t is null) rowErrors.Add(new ImportErrorDto(firstRow, ColTax, $"Tax group '{taxText}' not found."));
                    else taxId = t.Id;
                }

                var productCustom = ReadCustom(first, customColumns.Where(c => !c.IsVariant));

                // ---- variants from rows
                var variantRequests = new List<SaveVariantRequest>();
                var rowOfVariant = new List<int>();
                foreach (var row in rows)
                {
                    var rn = row.RowNumber();
                    var sku = Get(row, ColSku);
                    if (sku is null) { rowErrors.Add(new ImportErrorDto(rn, ColSku, "SKU is required.")); continue; }

                    var current = existing?.Variants.FirstOrDefault(v => v.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase));
                    var sale = ParseDecimal(Get(row, ColSale), rn, ColSale, rowErrors) ?? current?.SalePrice;
                    if (sale is null) { rowErrors.Add(new ImportErrorDto(rn, ColSale, "Sale price is required.")); continue; }

                    var barcodeText = Get(row, ColBarcode);
                    var barcodes = barcodeText is null
                        ? current?.Barcodes.Select(b => new BarcodeDto(b.Barcode, b.Quantity)).ToList()
                        : barcodeText.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Select(b => new BarcodeDto(b, 1)).ToList();

                    variantRequests.Add(new SaveVariantRequest(
                        current?.Id, sku, Get(row, ColVariant) ?? current?.Name, null,
                        ParseDecimal(Get(row, ColCost), rn, ColCost, rowErrors),
                        sale.Value,
                        ParseDecimal(Get(row, ColMrp), rn, ColMrp, rowErrors) ?? current?.Mrp,
                        IsDefault: variantRequests.Count == 0 && (current?.IsDefault ?? true),
                        IsActive: ParseBool(Get(row, ColActive)) ?? current?.IsActive ?? true,
                        barcodes,
                        ReadCustom(row, customColumns.Where(c => c.IsVariant))));
                    rowOfVariant.Add(rn);
                }

                // Keep existing variants that are not in the file
                if (existing is not null)
                {
                    foreach (var v in existing.Variants.Where(v => variantRequests.All(x => x.Id != v.Id)))
                        variantRequests.Add(new SaveVariantRequest(v.Id, v.Sku, v.Name,
                            v.Attributes is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(v.Attributes),
                            null, v.SalePrice, v.Mrp, v.IsDefault && variantRequests.All(x => !x.IsDefault), v.IsActive,
                            v.Barcodes.Select(b => new BarcodeDto(b.Barcode, b.Quantity)).ToList(), null));
                }

                if (unitId is null) rowErrors.Add(new ImportErrorDto(firstRow, ColUnit, "Unit is required."));

                if (rowErrors.Count > 0) { errors.AddRange(rowErrors); continue; }

                var request = new SaveProductRequest(
                    name, existing?.NameUrdu, existing?.Description, categoryId, brandId, unitId!.Value, taxId,
                    existing?.Type ?? ProductType.Standard, existing?.TrackStock ?? true, existing?.TrackBatches ?? false,
                    existing?.TrackSerials ?? false, existing?.ImageUrl,
                    ParseBool(Get(first, ColActive)) ?? existing?.IsActive ?? true,
                    variantRequests,
                    existing?.UnitConversions.Select(u => new UnitConversionInput(u.UnitId, u.Factor, u.IsPurchaseUnit, u.IsSaleUnit)).ToList(),
                    productCustom);

                try
                {
                    await products.UpsertAsync(existing, request, ct, batch);
                    if (existing is null) pCreated++; else pUpdated++;
                    vCreated += variantRequests.Count(v => v.Id is null);
                    vUpdated += variantRequests.Count(v => v.Id is not null);
                }
                catch (ValidationFailedException ex)
                {
                    foreach (var (key, messages) in ex.Errors)
                    {
                        var (rn, col) = MapErrorKey(key, firstRow, rowOfVariant, customColumns);
                        errors.AddRange(messages.Select(m => new ImportErrorDto(rn, col, m)));
                    }
                }
            }

            var committed = false;
            if (commit && errors.All(e => e.Row == 1 && e.Message.EndsWith("(ignored).")))
            {
                await db.SaveChangesAsync(ct);
                committed = true;
            }

            return Result(total, pCreated, pUpdated, vCreated, vUpdated, committed, errors);
        }
    }

    // ------------------------------------------------------------------ helpers
    private async Task<(IReadOnlyList<FieldDefinition> Product, IReadOnlyList<FieldDefinition> Variant)> ImportDefinitionsAsync(CancellationToken ct)
    {
        var p = (await fields.GetFormFieldsAsync(CustomFieldEntity.Product, ct)).Where(f => f.Field.IncludeInImport).Select(f => f.Field).ToList();
        var v = (await fields.GetFormFieldsAsync(CustomFieldEntity.ProductVariant, ct)).Where(f => f.Field.IncludeInImport).Select(f => f.Field).ToList();
        return (p, v);
    }

    private static List<string> Headers(IReadOnlyList<FieldDefinition> productDefs, IReadOnlyList<FieldDefinition> variantDefs, bool includeCost)
    {
        var headers = CoreColumns.Where(c => includeCost || c != ColCost).ToList();
        headers.AddRange(productDefs.Select(d => CustomHeader(d, false)));
        headers.AddRange(variantDefs.Select(d => CustomHeader(d, true)));
        return headers;
    }

    private static string CustomHeader(FieldDefinition d, bool variant) => $"{d.Label} [{(variant ? "v." : "")}{d.Key}]";

    private static string HeaderFor(IReadOnlyList<FieldDefinition> defs, string key, bool variant)
        => defs.FirstOrDefault(d => d.Key == key) is { } d ? CustomHeader(d, variant) : key;

    private static void WriteHeader(IXLWorksheet ws, List<string> headers)
    {
        for (var c = 0; c < headers.Count; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = RequiredColumns.Contains(headers[c]) ? headers[c] + "*" : headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        }
        ws.SheetView.FreezeRows(1);
    }

    private static Dictionary<string, JsonElement>? ReadCustom(IXLRow row, IEnumerable<(int Col, string Header, FieldDefinition Def, bool IsVariant)> cols)
    {
        Dictionary<string, JsonElement>? result = null;
        foreach (var (col, _, def, _) in cols)
        {
            var text = Text(row.Cell(col));
            if (text is null) continue; // empty cell keeps the stored value
            result ??= new Dictionary<string, JsonElement>();
            result[def.Key] = JsonSerializer.SerializeToElement(text);
        }
        return result;
    }

    private static (int Row, string Column) MapErrorKey(string key, int firstRow, List<int> rowOfVariant,
        List<(int Col, string Header, FieldDefinition Def, bool IsVariant)> customColumns)
    {
        var m = Regex.Match(key, @"^variants\[(\d+)\]\.?(.*)$");
        if (m.Success)
        {
            var i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var row = i < rowOfVariant.Count ? rowOfVariant[i] : firstRow;
            var rest = m.Groups[2].Value;
            if (rest.StartsWith("customFields.", StringComparison.Ordinal))
            {
                var k = rest["customFields.".Length..];
                return (row, customColumns.FirstOrDefault(c => c.IsVariant && c.Def.Key == k).Header ?? k);
            }
            return (row, rest == "sku" ? ColSku : rest.Length == 0 ? ColSku : rest);
        }
        if (key.StartsWith("customFields.", StringComparison.Ordinal))
        {
            var k = key["customFields.".Length..];
            return (firstRow, customColumns.FirstOrDefault(c => !c.IsVariant && c.Def.Key == k).Header ?? k);
        }
        return (firstRow, key switch
        {
            "baseUnitId" => ColUnit, "categoryId" => ColCategory, "brandId" => ColBrand, "taxGroupId" => ColTax,
            "variants" => ColSku, _ => key
        });
    }

    private static string? Text(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        var v = cell.Value;
        if (v.IsNumber) return v.GetNumber().ToString("0.##########", CultureInfo.InvariantCulture);
        if (v.IsBoolean) return v.GetBoolean() ? "true" : "false";
        if (v.IsDateTime) return v.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var s = cell.GetString().Trim();
        return s.Length == 0 ? null : s;
    }

    private static decimal? ParseDecimal(string? text, int row, string column, List<ImportErrorDto> errors)
    {
        if (text is null) return null;
        if (decimal.TryParse(text.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0) return d;
        errors.Add(new ImportErrorDto(row, column, $"'{text}' is not a valid amount."));
        return null;
    }

    private static bool? ParseBool(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null => null,
        "yes" or "y" or "true" or "1" or "active" => true,
        "no" or "n" or "false" or "0" or "inactive" => false,
        _ => null
    };

    private static string? Display(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Array => string.Join(", ", el.EnumerateArray().Select(x => x.ToString())),
        JsonValueKind.True => "Yes",
        JsonValueKind.False => "No",
        JsonValueKind.Null => null,
        _ => el.ToString()
    };

    private static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static ImportResultDto Result(int total, int pc, int pu, int vc, int vu, bool committed, List<ImportErrorDto> errors)
        => new(total, pc, pu, vc, vu, committed, errors.OrderBy(e => e.Row).ToList());
}
