using AiPos.Application.Common;
using AiPos.Domain.Entities;

namespace AiPos.Infrastructure.Services;

public static class TenantProvisioner
{
    /// <summary>Default units and tax groups for a new tenant (Phase 2).</summary>
    public static (List<Unit> Units, List<TaxGroup> TaxGroups) BuildCatalogDefaults(Guid tenantId)
    {
        var units = new List<Unit>
        {
            new() { TenantId = tenantId, Name = "Piece", Symbol = "pcs" },
            new() { TenantId = tenantId, Name = "Kilogram", Symbol = "kg", AllowsDecimal = true },
            new() { TenantId = tenantId, Name = "Gram", Symbol = "g", AllowsDecimal = true },
            new() { TenantId = tenantId, Name = "Litre", Symbol = "ltr", AllowsDecimal = true },
            new() { TenantId = tenantId, Name = "Millilitre", Symbol = "ml", AllowsDecimal = true },
            new() { TenantId = tenantId, Name = "Metre", Symbol = "m", AllowsDecimal = true },
            new() { TenantId = tenantId, Name = "Dozen", Symbol = "dzn" },
            new() { TenantId = tenantId, Name = "Pack", Symbol = "pack" },
            new() { TenantId = tenantId, Name = "Box", Symbol = "box" },
            new() { TenantId = tenantId, Name = "Carton", Symbol = "ctn" }
        };
        var taxes = new List<TaxGroup>
        {
            new() { TenantId = tenantId, Name = "No Tax", RatePercent = 0 },
            new() { TenantId = tenantId, Name = "GST 18%", RatePercent = 18 },
            new() { TenantId = tenantId, Name = "Reduced 5%", RatePercent = 5 }
        };
        return (units, taxes);
    }

    /// <summary>Creates the default roles (with permissions) for a new tenant.</summary>
    public static List<Role> BuildDefaultRoles(Guid tenantId)
    {
        var roles = new List<Role>();
        foreach (var def in DefaultRoles.All)
        {
            var role = new Role
            {
                TenantId = tenantId,
                Name = def.Name,
                Description = def.Description,
                IsSystem = true,
                MaxDiscountPercent = def.MaxDiscountPercent,
                MaxRefundAmount = def.MaxRefundAmount,
                MaxCashOutAmount = def.MaxCashOutAmount
            };
            foreach (var perm in Perms.All.Where(def.Includes))
                role.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = perm.Code });
            roles.Add(role);
        }
        return roles;
    }
}
