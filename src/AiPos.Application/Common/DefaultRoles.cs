namespace AiPos.Application.Common;

public sealed record DefaultRoleDef(
    string Name,
    string Description,
    decimal MaxDiscountPercent,
    decimal? MaxRefundAmount,
    decimal? MaxCashOutAmount,
    Func<PermissionDef, bool> Includes);

/// <summary>Roles seeded into every new tenant. Tenants can edit them or create their own.</summary>
public static class DefaultRoles
{
    public const string Owner = "Owner";
    public const string StoreManager = "Store Manager";
    public const string Cashier = "Cashier";
    public const string InventoryClerk = "Inventory Clerk";
    public const string Accountant = "Accountant";

    private static readonly HashSet<string> CashierPerms =
    [
        "Sales.View", "Sales.Create", Perms.SalesDiscount,
        "Returns.View", "Returns.Create",
        "Shifts.View", "Shifts.Create", "Shifts.Edit",
        "Customers.View", "Customers.Create",
        "Products.View"
    ];

    private static readonly HashSet<string> ManagerExcluded =
    [
        Perms.TenantEdit, Perms.RolesCreate, Perms.RolesEdit, Perms.RolesDelete,
        Perms.UsersDelete, "CustomFields.Delete", "Workflows.Delete", "Ai.Edit", "Integrations.Create", "Integrations.Edit", "Integrations.Delete"
    ];

    private static readonly HashSet<string> InventoryModules = ["Inventory", "Purchasing", "Suppliers"];

    public static IReadOnlyList<DefaultRoleDef> All { get; } =
    [
        new(Owner, "Full access to the business", 100m, null, null, _ => true),

        new(StoreManager, "Runs a store: approvals, stock, reports", 30m, 50_000m, 20_000m,
            p => !ManagerExcluded.Contains(p.Code)),

        new(Cashier, "Sells, takes payments, simple returns", 5m, 2_000m, 0m,
            p => CashierPerms.Contains(p.Code)),

        new(InventoryClerk, "Receives goods, counts stock, transfers", 0m, 0m, 0m,
            p => InventoryModules.Contains(p.Module) && p.Action != Perms.Delete
                 || p.Code is "Products.View" or "Products.Create" or "Products.Edit" or Perms.ProductsViewCost),

        new(Accountant, "Read-only finance, reports and exports", 0m, 0m, 0m,
            p => p.Action is Perms.View or Perms.Export || p.Code == Perms.ProductsViewCost)
    ];
}
