using AiPos.Domain.Enums;

namespace AiPos.Application.CustomFields;

public sealed record TemplateField(
    CustomFieldEntity Entity,
    string Key,
    string Label,
    string? LabelUrdu,
    FieldType Type,
    bool IsRequired = false,
    string[]? Options = null,
    string? Formula = null,
    bool ShowOnPos = false,
    bool ShowOnReceipt = false,
    string? GroupName = null,
    bool IsIndexed = false,
    string? MinValue = null,
    string? MaxValue = null);

/// <summary>Ready-made dynamic column sets per industry (DYN-08), applied at onboarding or later.</summary>
public static class FieldTemplates
{
    private static readonly TemplateField Margin = new(
        CustomFieldEntity.ProductVariant, "margin_pct", "Margin %", "منافع %", FieldType.Calculated,
        Formula: "({salePrice} - {costPrice}) / {salePrice} * 100", GroupName: "Pricing");

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<TemplateField>> ByIndustry =
        new Dictionary<string, IReadOnlyList<TemplateField>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Pharmacy"] =
            [
                new(CustomFieldEntity.Product, "generic_name", "Generic Name", "جنرک نام", FieldType.Text, IsIndexed: true, ShowOnPos: true, GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "strength", "Strength", "طاقت", FieldType.Text, ShowOnReceipt: true, GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "dosage_form", "Dosage Form", "شکل", FieldType.Dropdown,
                    Options: ["Tablet", "Capsule", "Syrup", "Injection", "Drops", "Cream", "Inhaler", "Sachet"], GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "manufacturer", "Manufacturer", "کمپنی", FieldType.Text, IsIndexed: true, GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "prescription_required", "Prescription Required", "نسخہ ضروری", FieldType.Boolean, ShowOnPos: true, GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "storage", "Storage", "ذخیرہ", FieldType.Dropdown, Options: ["Room temperature", "Refrigerated", "Frozen"], GroupName: "Medicine"),
                new(CustomFieldEntity.Product, "drap_reg_no", "DRAP Reg. No.", null, FieldType.Text, GroupName: "Medicine"),
                Margin
            ],
            ["Grocery"] =
            [
                new(CustomFieldEntity.Product, "shelf_code", "Shelf Code", "شیلف کوڈ", FieldType.Text, ShowOnPos: true, IsIndexed: true),
                new(CustomFieldEntity.Product, "is_imported", "Imported", "درآمدی", FieldType.Boolean),
                new(CustomFieldEntity.Product, "origin_country", "Country of Origin", "ملک", FieldType.Text),
                new(CustomFieldEntity.Product, "is_perishable", "Perishable", "جلد خراب ہونے والا", FieldType.Boolean),
                new(CustomFieldEntity.Product, "shelf_life_days", "Shelf Life (days)", null, FieldType.Number, MinValue: "0"),
                Margin
            ],
            ["Garments"] =
            [
                new(CustomFieldEntity.Product, "season", "Season", "سیزن", FieldType.Dropdown, Options: ["Summer", "Winter", "Spring", "Autumn", "All season"], IsIndexed: true),
                new(CustomFieldEntity.Product, "gender", "Gender", "جنس", FieldType.Dropdown, Options: ["Men", "Women", "Boys", "Girls", "Unisex"]),
                new(CustomFieldEntity.Product, "fabric", "Fabric", "کپڑا", FieldType.Text, ShowOnReceipt: true),
                new(CustomFieldEntity.Product, "collection", "Collection", null, FieldType.Text),
                new(CustomFieldEntity.ProductVariant, "size", "Size", "سائز", FieldType.Dropdown, Options: ["XS", "S", "M", "L", "XL", "XXL"], ShowOnPos: true, ShowOnReceipt: true),
                new(CustomFieldEntity.ProductVariant, "color", "Color", "رنگ", FieldType.Text, ShowOnPos: true, ShowOnReceipt: true),
                Margin
            ],
            ["Electronics"] =
            [
                new(CustomFieldEntity.Product, "model_no", "Model No.", "ماڈل", FieldType.Text, IsIndexed: true, ShowOnReceipt: true),
                new(CustomFieldEntity.Product, "warranty_months", "Warranty (months)", "وارنٹی (ماہ)", FieldType.Number, ShowOnReceipt: true, MinValue: "0", MaxValue: "120"),
                new(CustomFieldEntity.Product, "warranty_type", "Warranty Type", null, FieldType.Dropdown, Options: ["Shop", "Company", "None"]),
                new(CustomFieldEntity.Product, "power_watts", "Power (W)", null, FieldType.Decimal),
                new(CustomFieldEntity.Product, "spec_sheet", "Spec Sheet", null, FieldType.File),
                Margin
            ],
            ["Restaurant"] =
            [
                new(CustomFieldEntity.Product, "spice_level", "Spice Level", "مرچ", FieldType.Dropdown, Options: ["Mild", "Medium", "Hot", "Extra hot"], ShowOnPos: true),
                new(CustomFieldEntity.Product, "prep_minutes", "Prep Time (min)", null, FieldType.Number, MinValue: "0"),
                new(CustomFieldEntity.Product, "kitchen_station", "Kitchen Station", null, FieldType.Dropdown, Options: ["Grill", "Fryer", "Tandoor", "Cold", "Drinks", "Dessert"]),
                new(CustomFieldEntity.Product, "is_veg", "Vegetarian", "سبزی", FieldType.Boolean, ShowOnPos: true),
                new(CustomFieldEntity.Product, "calories", "Calories", null, FieldType.Number),
                Margin
            ]
        };
}
