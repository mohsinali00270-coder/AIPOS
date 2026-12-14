namespace AiPos.Application.Common;

public sealed record PermissionDef(string Code, string Module, string Action, string Description);

/// <summary>
/// The permission catalog. Every module gets the standard actions (View, Create, Edit, Delete, Approve, Export),
/// plus a few special POS actions. Synced to the Permissions table at startup.
/// Modules for later phases are listed now so roles can be set up once.
/// </summary>
public static class Perms
{
    public const string View = "View";
    public const string Create = "Create";
    public const string Edit = "Edit";
    public const string Delete = "Delete";
    public const string Approve = "Approve";
    public const string Export = "Export";

    private static readonly string[] StandardActions = [View, Create, Edit, Delete, Approve, Export];

    public static readonly string[] Modules =
    [
        "Tenant", "Stores", "Registers", "Users", "Roles", "AuditLogs",
        "Products", "Customers", "Suppliers", "Sales", "Returns", "Shifts",
        "Inventory", "Purchasing", "Reports", "CustomFields", "Workflows", "Ai", "Integrations"
    ];

    // ---- Phase 1 permissions used by controllers ----
    public const string TenantView = "Tenant.View";
    public const string TenantEdit = "Tenant.Edit";

    public const string StoresView = "Stores.View";
    public const string StoresCreate = "Stores.Create";
    public const string StoresEdit = "Stores.Edit";
    public const string StoresDelete = "Stores.Delete";

    public const string RegistersView = "Registers.View";
    public const string RegistersCreate = "Registers.Create";
    public const string RegistersEdit = "Registers.Edit";
    public const string RegistersDelete = "Registers.Delete";

    public const string UsersView = "Users.View";
    public const string UsersCreate = "Users.Create";
    public const string UsersEdit = "Users.Edit";
    public const string UsersDelete = "Users.Delete";

    public const string RolesView = "Roles.View";
    public const string RolesCreate = "Roles.Create";
    public const string RolesEdit = "Roles.Edit";
    public const string RolesDelete = "Roles.Delete";

    public const string AuditLogsView = "AuditLogs.View";
    public const string AuditLogsExport = "AuditLogs.Export";

    // ---- Special POS actions (used from Phase 3) ----
    public const string SalesDiscount = "Sales.Discount";
    public const string SalesPriceOverride = "Sales.PriceOverride";
    public const string SalesVoid = "Sales.Void";
    public const string SalesRefund = "Sales.Refund";
    public const string RegistersOpenDrawer = "Registers.OpenDrawer";
    public const string ProductsViewCost = "Products.ViewCost";

    private static readonly PermissionDef[] Specials =
    [
        new(SalesDiscount, "Sales", "Discount", "Give discounts within role limit"),
        new(SalesPriceOverride, "Sales", "PriceOverride", "Change item price at the register"),
        new(SalesVoid, "Sales", "Void", "Void lines or bills"),
        new(SalesRefund, "Sales", "Refund", "Refund money to customers"),
        new(RegistersOpenDrawer, "Registers", "OpenDrawer", "Open cash drawer without a sale"),
        new(ProductsViewCost, "Products", "ViewCost", "See cost price and margin")
    ];

    public static IReadOnlyList<PermissionDef> All { get; } = Build();

    public static bool Exists(string code) => All.Any(p => p.Code == code);

    private static List<PermissionDef> Build()
    {
        var list = new List<PermissionDef>();
        foreach (var module in Modules)
            foreach (var action in StandardActions)
                list.Add(new PermissionDef($"{module}.{action}", module, action, $"{action} {module}"));
        list.AddRange(Specials);
        return list;
    }
}
