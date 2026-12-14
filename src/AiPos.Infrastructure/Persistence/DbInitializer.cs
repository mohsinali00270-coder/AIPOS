using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Persistence;

public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration config)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer");

        // Use migrations when they exist; otherwise create the schema directly (first run in development).
        if (db.Database.GetMigrations().Any())
            await db.Database.MigrateAsync();
        else
            await db.Database.EnsureCreatedAsync();

        await SyncPermissionCatalogAsync(db);
        await EnsureCatalogDefaultsAsync(db);

        if (config.GetValue<bool>("Seed:DemoTenant"))
        {
            await SeedDemoTenantAsync(db, hasher, log);
            await SeedDemoCatalogAsync(db, log);
            await SeedDemoPosAsync(db, log);
            await SeedDemoPhase4Async(db, log);
            await SeedDemoPhase6Async(db, log);
        }
    }

    /// <summary>
    /// Phase 6 demo: 120 days of sales history (weekday pattern, a few fast movers, some slow lumpy items) so forecasts,
    /// reports and the AI have something to work on. Sales only — stock levels are not changed. Plus sample events.
    /// </summary>
    private static async Task SeedDemoPhase6Async(AppDbContext db, ILogger log)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == "demo");
        if (tenant is null) return;
        var tid = tenant.Id;
        if (await db.Sales.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tid && s.Notes == "Demo history")) return;

        var cashier = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.TenantId == tid && u.Username == "cashier1");
        var registers = await db.Registers.IgnoreQueryFilters().Where(r => r.TenantId == tid && !r.IsDeleted).ToListAsync();
        var variants = await db.ProductVariants.IgnoreQueryFilters().Where(v => v.TenantId == tid && !v.IsDeleted && v.IsActive && v.Product.TrackStock)
            .OrderBy(v => v.Sku).Select(v => new { v.Id, v.ProductId, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.SalePrice, v.CostPrice })
            .ToListAsync();
        if (cashier is null || registers.Count == 0 || variants.Count == 0) return;

        var rng = new Random(42);
        // Units per day: the first 3 items sell fast, every 5th item is slow and lumpy, the rest in between.
        var rates = variants.Select((v, i) => i < 3 ? 9.0 + i * 2 : i % 5 == 4 ? 0.3 : 1.5 + i % 4).ToArray();
        double Poisson(double lambda)
        {
            var l = Math.Exp(-lambda); var k = 0; var p = 1.0;
            do { k++; p *= rng.NextDouble(); } while (p > l);
            return k - 1;
        }

        var todayLocal = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5)); // Asia/Karachi
        var number = 0;
        foreach (var register in registers.GroupBy(r => r.StoreId).Select(g => g.First()))
            for (var day = 120; day >= 1; day--)
            {
                var date = todayLocal.AddDays(-day);
                var weekday = date.DayOfWeek switch { DayOfWeek.Friday => 1.3, DayOfWeek.Saturday => 1.35, DayOfWeek.Sunday => 1.2, _ => 1.0 };
                var trend = 1 + (120 - day) * 0.002; // slowly growing
                // Spread the day's units over 8 bills.
                var bills = Enumerable.Range(0, 8).Select(_ => new List<(int Index, decimal Qty)>()).ToList();
                for (var i = 0; i < variants.Count; i++)
                {
                    var qty = Poisson(rates[i] * weekday * trend);
                    for (var u = 0; u < qty; u++) bills[rng.Next(bills.Count)].Add((i, 1));
                }
                foreach (var bill in bills.Where(b => b.Count > 0))
                {
                    var at = date.ToDateTime(new TimeOnly(10 + rng.Next(11), rng.Next(60))).AddHours(-5); // local → UTC
                    var sale = new Sale
                    {
                        TenantId = tid, StoreId = register.StoreId, RegisterId = register.Id, CashierId = cashier.Id, CashierName = cashier.FullName,
                        Number = $"DEMO-H-{++number:000000}", Status = SaleStatus.Completed, CompletedAt = at, Notes = "Demo history"
                    };
                    var lineNo = 0;
                    foreach (var g in bill.GroupBy(x => x.Index))
                    {
                        var v = variants[g.Key];
                        var q = g.Sum(x => x.Qty);
                        sale.Lines.Add(new SaleLine
                        {
                            TenantId = tid, SaleId = sale.Id, LineNo = ++lineNo, ProductId = v.ProductId, VariantId = v.Id, Sku = v.Sku, Name = v.Name,
                            Quantity = q, BasePrice = v.SalePrice, UnitPrice = v.SalePrice, NetTotal = q * v.SalePrice, UnitCost = v.CostPrice, TrackStock = true
                        });
                    }
                    sale.Subtotal = sale.Total = sale.PaidTotal = sale.Lines.Sum(l => l.NetTotal);
                    sale.CostTotal = sale.Lines.Sum(l => l.Quantity * l.UnitCost);
                    sale.Payments.Add(new SalePayment { TenantId = tid, SaleId = sale.Id, Method = PaymentMethod.Cash, Amount = sale.Total, Tendered = sale.Total });
                    db.Sales.Add(sale);
                }
            }

        // Sample events (Islamic dates depend on the moon: check and adjust each year).
        db.ForecastEvents.AddRange(
            new ForecastEvent { TenantId = tid, Name = "Ramadan 2027 (check dates)", StartDate = new DateOnly(2027, 2, 8), EndDate = new DateOnly(2027, 3, 9), UpliftPercent = 30 },
            new ForecastEvent { TenantId = tid, Name = "Eid ul Fitr 2027 (check dates)", StartDate = new DateOnly(2027, 3, 9), EndDate = new DateOnly(2027, 3, 12), UpliftPercent = 60 });

        await db.SaveChangesAsync();
        log.LogInformation("Demo Phase 6 data seeded: {Bills} history bills over 120 days.", number);
    }

    /// <summary>Phase 4 demo: a supplier, reorder levels and three published workflows from the templates.</summary>
    private static async Task SeedDemoPhase4Async(AppDbContext db, ILogger log)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == "demo");
        if (tenant is null) return;
        var tid = tenant.Id;
        if (await db.Suppliers.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tid)) return;

        var supplier = new Supplier
        {
            TenantId = tid, Code = "SUP001", Name = "Metro Distributors", ContactPerson = "Kamran", Phone = "03009876543",
            City = "Lahore", PaymentTermsDays = 15, LeadTimeDays = 2
        };
        db.Suppliers.Add(supplier);

        // Reorder level 20 / reorder 60 for every item in every store
        var levels = await db.StockLevels.IgnoreQueryFilters().Where(l => l.TenantId == tid && !l.IsDeleted).ToListAsync();
        foreach (var l in levels) { l.ReorderLevel = 20; l.ReorderQuantity = 60; }

        foreach (var key in new[] { "po-approval", "low-stock-po", "refund-alert" })
        {
            var t = Application.Workflows.WorkflowTemplates.All.First(x => x.Key == key);
            var model = key == "low-stock-po"
                ? t.Model with { Steps = t.Model.Steps.Select(s => s.Type == "createPurchaseDraft" ? s with { SupplierId = supplier.Id } : s).ToList() }
                : t.Model;
            var json = Application.Workflows.WorkflowRules.Serialize(model);
            var def = new WorkflowDefinition
            {
                TenantId = tid, Name = t.Name, Description = t.Description, Entity = t.Entity, Trigger = t.Trigger, IsActive = true,
                ScheduleTime = t.ScheduleTime, DraftJson = json, PublishedVersion = 1
            };
            db.WorkflowDefinitions.Add(def);
            db.WorkflowVersions.Add(new WorkflowVersion { TenantId = tid, DefinitionId = def.Id, Version = 1, DefinitionJson = json, PublishedAt = DateTime.UtcNow, PublishedByName = "seed" });
        }

        await db.SaveChangesAsync();
        log.LogInformation("Demo Phase 4 data seeded: supplier SUP001, reorder levels, 3 published workflows.");
    }

    /// <summary>Phase 3 demo data: loyalty program, opening stock, customers, a promotion and a coupon.</summary>
    private static async Task SeedDemoPosAsync(AppDbContext db, ILogger log)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == "demo");
        if (tenant is null) return;
        var tid = tenant.Id;
        if (await db.Customers.IgnoreQueryFilters().AnyAsync(c => c.TenantId == tid)) return;

        db.LoyaltyPrograms.Add(new LoyaltyProgram
        {
            TenantId = tid, IsEnabled = true, SpendPerPoint = 100, PointValue = 1, MinRedeemPoints = 50, MaxRedeemPercent = 50, ExpiryDays = 365
        });

        db.Customers.AddRange(
            new Customer { TenantId = tid, Code = "C0001", Name = "Ali Raza", Phone = "03001234567", City = "Lahore", CreditLimit = 20000 },
            new Customer { TenantId = tid, Code = "C0002", Name = "Ayesha Bakers", Phone = "03211234567", City = "Lahore", CustomerGroup = "Wholesale", CreditLimit = 100000 },
            new Customer { TenantId = tid, Code = "C0003", Name = "Usman Khan", Phone = "03331234567", City = "Lahore", LoyaltyPoints = 250 });

        // Opening stock: 100 of every variant in every store
        var stores = await db.Stores.IgnoreQueryFilters().Where(s => s.TenantId == tid && !s.IsDeleted).Select(s => s.Id).ToListAsync();
        var variants = await db.ProductVariants.IgnoreQueryFilters().Where(v => v.TenantId == tid && !v.IsDeleted)
            .Select(v => new { v.Id, v.Sku, v.CostPrice }).ToListAsync();
        foreach (var storeId in stores)
            foreach (var v in variants)
            {
                db.StockLevels.Add(new StockLevel { TenantId = tid, StoreId = storeId, VariantId = v.Id, Quantity = 100 });
                db.StockMovements.Add(new StockMovement
                {
                    TenantId = tid, StoreId = storeId, VariantId = v.Id, Type = StockMovementType.Opening, Quantity = 100,
                    UnitCost = v.CostPrice, BalanceAfter = 100, Date = DateTime.UtcNow, Notes = "Demo opening stock"
                });
            }

        var pepsi = variants.FirstOrDefault(v => v.Sku == "PEPSI-345");
        if (pepsi is not null)
            db.Promotions.Add(new Promotion
            {
                TenantId = tid, Name = "Pepsi 345ml: buy 2 get 1 free", Type = PromotionType.BuyXGetYFree, BuyQuantity = 2, GetQuantity = 1,
                VariantIdsJson = System.Text.Json.JsonSerializer.Serialize(new[] { pepsi.Id }), Priority = 10
            });
        db.Promotions.Add(new Promotion
        {
            TenantId = tid, Name = "Rs 200 off on Rs 5,000+", Type = PromotionType.AmountOffBill, Value = 200, MinSubtotal = 5000, Priority = 5
        });
        db.Coupons.Add(new Coupon
        {
            TenantId = tid, Code = "WELCOME10", Description = "10% off, max Rs 500", DiscountType = DiscountType.Percent, Value = 10, MaxDiscount = 500, UsageLimit = 1000
        });

        await db.SaveChangesAsync();
        log.LogInformation("Demo POS data seeded: loyalty, 3 customers, opening stock, 2 promotions, coupon WELCOME10.");
    }

    /// <summary>Tenants created before Phase 2 get default units and tax groups.</summary>
    private static async Task EnsureCatalogDefaultsAsync(AppDbContext db)
    {
        var tenantIds = await db.Tenants.Select(t => t.Id).ToListAsync();
        var withUnits = await db.Units.IgnoreQueryFilters().Select(u => u.TenantId).Distinct().ToListAsync();
        foreach (var tenantId in tenantIds.Except(withUnits))
        {
            var (units, taxes) = TenantProvisioner.BuildCatalogDefaults(tenantId);
            db.Units.AddRange(units);
            db.TaxGroups.AddRange(taxes);
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoCatalogAsync(AppDbContext db, ILogger log)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == "demo");
        if (tenant is null) return;
        var tid = tenant.Id;
        if (await db.Products.IgnoreQueryFilters().AnyAsync(p => p.TenantId == tid)) return;

        var units = await db.Units.IgnoreQueryFilters().Where(u => u.TenantId == tid).ToListAsync();
        var taxes = await db.TaxGroups.IgnoreQueryFilters().Where(t => t.TenantId == tid).ToListAsync();
        Guid UnitId(string symbol) => units.Single(u => u.Symbol == symbol).Id;
        Guid Tax(string name) => taxes.Single(t => t.Name == name).Id;

        // Grocery template fields (definitions only; indexes are created when edited through the API)
        var order = 10;
        foreach (var t in Application.CustomFields.FieldTemplates.ByIndustry["Grocery"])
        {
            db.FieldDefinitions.Add(new FieldDefinition
            {
                TenantId = tid, Entity = t.Entity, Key = t.Key, Label = t.Label, LabelUrdu = t.LabelUrdu, Type = t.Type,
                OptionsJson = t.Options is null ? null : System.Text.Json.JsonSerializer.Serialize(t.Options),
                Formula = t.Formula, Decimals = t.Type == FieldType.Calculated ? 2 : null,
                ShowOnPos = t.ShowOnPos, ShowOnReceipt = t.ShowOnReceipt, GroupName = t.GroupName,
                MinValue = t.MinValue, MaxValue = t.MaxValue, DisplayOrder = order += 10,
                IncludeInImport = t.Type != FieldType.Calculated
            });
        }

        var dairy = new Category { TenantId = tid, Name = "Dairy", NameUrdu = "ڈیری", SortOrder = 1 };
        var beverages = new Category { TenantId = tid, Name = "Beverages", NameUrdu = "مشروبات", SortOrder = 2 };
        var softDrinks = new Category { TenantId = tid, Name = "Soft Drinks", ParentId = beverages.Id, SortOrder = 1 };
        var snacks = new Category { TenantId = tid, Name = "Snacks", NameUrdu = "اسنیکس", SortOrder = 3 };
        var staples = new Category { TenantId = tid, Name = "Staples", NameUrdu = "راشن", SortOrder = 4 };
        db.Categories.AddRange(dairy, beverages, softDrinks, snacks, staples);

        var nestle = new Brand { TenantId = tid, Name = "Nestle" };
        var pepsi = new Brand { TenantId = tid, Name = "Pepsi" };
        var lays = new Brand { TenantId = tid, Name = "Lays" };
        var guard = new Brand { TenantId = tid, Name = "Guard" };
        db.Brands.AddRange(nestle, pepsi, lays, guard);

        Product P(string name, Category cat, Brand brand, string unit, string tax, string shelf, params (string Sku, string? Name, decimal Cost, decimal Sale, string Barcode)[] variants)
        {
            var p = new Product
            {
                TenantId = tid, Name = name, CategoryId = cat.Id, BrandId = brand.Id, BaseUnitId = UnitId(unit), TaxGroupId = Tax(tax),
                CustomFields = $"{{\"shelf_code\":\"{shelf}\",\"is_imported\":false}}"
            };
            var first = true;
            foreach (var (sku, vname, cost, sale, barcode) in variants)
            {
                var margin = Math.Round((sale - cost) / sale * 100, 2);
                var v = new ProductVariant
                {
                    TenantId = tid, ProductId = p.Id, Sku = sku, Name = vname, CostPrice = cost, SalePrice = sale, IsDefault = first,
                    CustomFields = $"{{\"margin_pct\":{margin.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}"
                };
                v.Barcodes.Add(new ProductBarcode { TenantId = tid, VariantId = v.Id, Barcode = barcode });
                p.Variants.Add(v);
                first = false;
            }
            return p;
        }

        db.Products.AddRange(
            P("Nestle Milkpak", dairy, nestle, "pcs", "No Tax", "A1",
                ("MILK-250", "250 ml", 85, 95, "8964000100011"), ("MILK-1L", "1 litre", 290, 320, "8964000100028")),
            P("Pepsi", softDrinks, pepsi, "pcs", "GST 18%", "B2",
                ("PEPSI-345", "345 ml", 70, 90, "8964000200014"), ("PEPSI-1.5L", "1.5 litre", 170, 210, "8964000200021")),
            P("Lays Classic Salted", snacks, lays, "pcs", "GST 18%", "C4",
                ("LAYS-SALT-S", "Small", 42, 50, "8964000300017"), ("LAYS-SALT-L", "Family", 120, 150, "8964000300024")),
            P("Guard Basmati Rice", staples, guard, "kg", "No Tax", "D1",
                ("RICE-GUARD-1KG", "1 kg", 420, 480, "8964000400010"), ("RICE-GUARD-5KG", "5 kg", 2050, 2350, "8964000400027")));

        await db.SaveChangesAsync();
        log.LogInformation("Demo catalog seeded: 5 categories, 4 brands, 4 products, Grocery custom fields.");
    }

    private static async Task SyncPermissionCatalogAsync(AppDbContext db)
    {
        var existing = await db.Permissions.ToDictionaryAsync(p => p.Code);
        foreach (var def in Perms.All)
        {
            if (existing.TryGetValue(def.Code, out var p))
            {
                p.Module = def.Module;
                p.Action = def.Action;
                p.Description = def.Description;
            }
            else
            {
                db.Permissions.Add(new Permission { Code = def.Code, Module = def.Module, Action = def.Action, Description = def.Description });
            }
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoTenantAsync(AppDbContext db, IPasswordHasher hasher, ILogger log)
    {
        if (await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Code == "demo")) return;

        var tenant = new Tenant
        {
            Code = "demo",
            Name = "Demo Mart",
            BusinessType = BusinessType.Grocery,
            Plan = SubscriptionPlan.Standard,
            MaxStores = 5,
            MaxRegisters = 10,
            MaxUsers = 25
        };
        var main = new Store { TenantId = tenant.Id, Code = "MAIN", Name = "Demo Mart - Gulberg", City = "Lahore", Phone = "042-0000000" };
        var branch = new Store { TenantId = tenant.Id, Code = "DHA", Name = "Demo Mart - DHA", City = "Lahore" };
        var reg1 = new Register { TenantId = tenant.Id, StoreId = main.Id, Code = "REG-01", Name = "Counter 1" };
        var reg2 = new Register { TenantId = tenant.Id, StoreId = branch.Id, Code = "REG-02", Name = "DHA Counter 1" };
        var roles = TenantProvisioner.BuildDefaultRoles(tenant.Id);
        Guid RoleId(string name) => roles.Single(r => r.Name == name).Id;

        var owner = NewUser(tenant.Id, "admin", "Demo Owner", "Admin@12345", null, hasher);
        owner.IsOwner = true;
        owner.UserRoles.Add(new UserRole { UserId = owner.Id, RoleId = RoleId(DefaultRoles.Owner) });

        var manager = NewUser(tenant.Id, "manager1", "Store Manager", "Manager@123", "9999", hasher);
        manager.UserRoles.Add(new UserRole { UserId = manager.Id, RoleId = RoleId(DefaultRoles.StoreManager) });
        manager.UserStores.Add(new UserStore { UserId = manager.Id, StoreId = main.Id });

        var cashier = NewUser(tenant.Id, "cashier1", "Cashier One", "Cashier@123", "1234", hasher);
        cashier.UserRoles.Add(new UserRole { UserId = cashier.Id, RoleId = RoleId(DefaultRoles.Cashier) });
        cashier.UserStores.Add(new UserStore { UserId = cashier.Id, StoreId = main.Id });

        db.Tenants.Add(tenant);
        db.Stores.AddRange(main, branch);
        db.Registers.AddRange(reg1, reg2);
        db.Roles.AddRange(roles);
        db.Users.AddRange(owner, manager, cashier);

        var (units, taxes) = TenantProvisioner.BuildCatalogDefaults(tenant.Id);
        db.Units.AddRange(units);
        db.TaxGroups.AddRange(taxes);
        await db.SaveChangesAsync();

        log.LogInformation("Demo tenant created. Business code 'demo'; users admin/Admin@12345, manager1/Manager@123 (PIN 9999), cashier1/Cashier@123 (PIN 1234). Register REG-01 id {RegisterId}", reg1.Id);
    }

    private static AppUser NewUser(Guid tenantId, string username, string fullName, string password, string? pin, IPasswordHasher hasher) => new()
    {
        TenantId = tenantId,
        Username = username,
        FullName = fullName,
        PasswordHash = hasher.Hash(password),
        PinHash = pin is null ? null : hasher.Hash(pin)
    };
}
