namespace AiPos.Domain.Enums;

public enum ProductType
{
    Standard = 0,   // counted items
    Weighted = 1,   // sold by weight (scale)
    Service = 2,    // no stock
    Composite = 3   // recipe / bundle (components consumed on sale, Phase 4)
}

/// <summary>Data type of an admin-defined dynamic column.</summary>
public enum FieldType
{
    Text = 0,
    LongText = 1,
    Number = 2,       // whole number
    Decimal = 3,
    Currency = 4,
    Date = 5,
    DateTime = 6,
    Boolean = 7,
    Dropdown = 8,
    MultiSelect = 9,
    Lookup = 10,      // points to another entity (stores its id)
    File = 11,        // stores uploaded file URL
    Barcode = 12,
    Calculated = 13,  // read-only formula
    Rating = 14,      // 1-5
    Color = 15,
    Url = 16,
    Phone = 17,
    Email = 18
}

/// <summary>Entities that can carry dynamic columns.</summary>
public enum CustomFieldEntity
{
    Product = 0,
    ProductVariant = 1,
    Category = 2,
    Brand = 3,
    Store = 4,
    Customer = 10,
    Supplier = 11,
    Sale = 12,
    SaleLine = 13,
    PurchaseOrder = 14,
    PurchaseOrderLine = 15,
    StockCount = 16,
    Employee = 17,
    Expense = 18
}
