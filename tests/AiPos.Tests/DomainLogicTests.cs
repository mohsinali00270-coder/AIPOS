using AiPos.Application.Forecasting;
using AiPos.Application.Pos;
using AiPos.Application.Workflows;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Integrations;
using Xunit;

namespace AiPos.Tests;

/// <summary>Unit tests for pure domain logic (10: 70%+ coverage on domain logic is the target).</summary>
public sealed class SaleCalculatorTests
{
    private static CalcLine Line(int no, decimal qty, decimal price, decimal tax = 0, decimal discPct = 0)
        => new(no, Guid.NewGuid(), Guid.NewGuid(), null, $"SKU{no}", $"Item {no}", qty, price, price, discPct, 0, tax, price * 0.7m);

    [Fact]
    public void Inclusive_tax_is_extracted_and_total_matches_prices()
    {
        var r = SaleCalculator.Calculate([Line(1, 2, 590, tax: 18)], [], 0, 0, null, pricesIncludeTax: true, roundingStep: 0);
        Assert.Equal(1180m, r.Total);
        Assert.Equal(180m, r.TaxTotal);
    }

    [Fact]
    public void Exclusive_tax_is_added_on_top()
    {
        var r = SaleCalculator.Calculate([Line(1, 1, 1000, tax: 17)], [], 0, 0, null, pricesIncludeTax: false, roundingStep: 0);
        Assert.Equal(1170m, r.Total);
    }

    [Fact]
    public void Bill_discount_is_spread_over_lines_and_never_lost()
    {
        var r = SaleCalculator.Calculate([Line(1, 1, 300), Line(2, 1, 700)], [], 0, 100, null, true, 0);
        Assert.Equal(900m, r.Total);
        Assert.Equal(100m, r.Lines.Sum(l => l.BillDiscountShare));
    }

    [Fact]
    public void Cash_rounding_to_nearest_rupee_step()
    {
        var r = SaleCalculator.Calculate([Line(1, 1, 99.4m)], [], 0, 0, null, true, roundingStep: 1);
        Assert.Equal(99m, r.Total);
        Assert.Equal(-0.4m, r.Rounding);
    }
}

public sealed class ForecastMathTests
{
    private static double[] Weekly(int days, double weekday, double friday)
    {
        var first = new DateOnly(2026, 1, 1);
        return Enumerable.Range(0, days).Select(i => first.AddDays(i).DayOfWeek == DayOfWeek.Friday ? friday : weekday).ToArray();
    }

    [Fact]
    public void Steady_weekly_pattern_is_learned()
    {
        var h = Weekly(120, 10, 20);
        var f = ForecastMath.Forecast(new ForecastInput(h, new bool[h.Length], new DateOnly(2026, 1, 1), 14));
        var start = new DateOnly(2026, 1, 1).AddDays(120);
        for (var i = 0; i < 14; i++)
        {
            var expected = start.AddDays(i).DayOfWeek == DayOfWeek.Friday ? 20 : 10;
            Assert.InRange(f.Daily[i], expected * 0.8, expected * 1.2);
        }
        Assert.True(f.WapePercent < 15);
        Assert.All(f.Low.Zip(f.High), b => Assert.True(b.First <= b.Second));
    }

    [Fact]
    public void Stockout_days_are_not_treated_as_zero_demand()
    {
        var h = Enumerable.Repeat(10.0, 90).ToArray();
        var censored = new bool[90];
        for (var i = 60; i < 75; i++) { h[i] = 0; censored[i] = true; }
        var f = ForecastMath.Forecast(new ForecastInput(h, censored, new DateOnly(2026, 1, 1), 7));
        Assert.Equal(15, f.CensoredDays);
        Assert.InRange(f.Daily.Average(), 9, 11);
    }

    [Fact]
    public void Slow_lumpy_items_get_a_small_steady_rate()
    {
        var h = new double[120];
        for (var i = 0; i < 120; i += 6) h[i] = 3;
        var f = ForecastMath.Forecast(new ForecastInput(h, new bool[120], new DateOnly(2026, 1, 1), 7));
        Assert.True(f.Intermittent);
        Assert.Contains(f.Method, new[] { "croston", "moving-average" }); // picked by back-test
        Assert.InRange(f.Daily[0], 0.3, 0.7); // about 3 units every 6 days
    }

    [Fact]
    public void No_sales_gives_no_forecast()
    {
        var f = ForecastMath.Forecast(new ForecastInput(new double[60], new bool[60], new DateOnly(2026, 1, 1), 7));
        Assert.Equal("none", f.Method);
        Assert.All(f.Daily, d => Assert.Equal(0, d));
    }

    [Theory]
    [InlineData(0.95, 1.6449)]
    [InlineData(0.99, 2.3263)]
    [InlineData(0.90, 1.2816)]
    public void Normal_inverse_matches_tables(double p, double z) => Assert.Equal(z, ForecastMath.NormalInverse(p), 3);

    [Theory]
    [InlineData(5, 24, 24, 24)]
    [InlineData(30, 0, 12, 36)]
    [InlineData(0.2, 0, 1, 1)]
    public void Orders_round_to_minimum_and_packs(double qty, double min, double pack, double expected)
        => Assert.Equal(expected, ForecastMath.RoundOrder(qty, min, pack));

    [Fact]
    public void Stockout_day_is_found()
        => Assert.Equal(2, ForecastMath.DaysUntilStockout(25, [10, 10, 10, 10]));
}

public sealed class IntegrationTests
{
    [Fact]
    public void JazzCash_secure_hash_matches_the_published_example()
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["pp_Amount"] = "25000", ["pp_MerchantID"] = "MC25041", ["pp_MerchantMPIN"] = "1234",
            ["pp_Password"] = "sz1v4agvyf", ["pp_TxnCurrency"] = "PKR", ["pp_TxnRefNo"] = "T20220518150213"
        };
        Assert.Equal("2C595361C2DA0E502D18BFBAA92CF4740330215E5E8AD0CF4489A64E7400B117", WalletPaymentService.JazzCashHash(fields, "3vv9wu3a18"));
    }

    [Theory]
    [InlineData("03001234567", "923001234567")]
    [InlineData("+92 300 1234567", "923001234567")]
    [InlineData("0092-300-1234567", "923001234567")]
    [InlineData("3001234567", "923001234567")]
    [InlineData("12345", null)]
    public void Pakistani_numbers_become_international(string input, string? expected) => Assert.Equal(expected, PhoneNumbers.ToInternational(input));

    [Fact]
    public void Webhook_signature_is_stable_and_secret_dependent()
    {
        var a = PublicApiService.Sign("whsec_test", 1733900000, "{\"a\":1}");
        Assert.Equal(a, PublicApiService.Sign("whsec_test", 1733900000, "{\"a\":1}"));
        Assert.NotEqual(a, PublicApiService.Sign("whsec_other", 1733900000, "{\"a\":1}"));
        Assert.StartsWith("t=1733900000,v1=", a);
    }

    [Theory]
    [InlineData("Sale", WorkflowTrigger.Completed, "sale.completed")]
    [InlineData("Stock", WorkflowTrigger.BelowReorder, "stock.low")]
    [InlineData("Product", WorkflowTrigger.Updated, null)]
    public void Business_events_map_to_webhook_names(string entity, WorkflowTrigger trigger, string? expected)
        => Assert.Equal(expected, IntegrationEvents.NameFor(entity, trigger));
}

public sealed class WorkflowRuleTests
{
    [Fact]
    public void Block_steps_need_the_completing_trigger()
    {
        var model = new WorkflowDefinitionModel(null, [new WorkflowStep("block", Message: "No")]);
        Assert.NotEmpty(WorkflowRules.Validate(model, WorkflowTrigger.Completed));
        Assert.Empty(WorkflowRules.Validate(model, WorkflowTrigger.Completing));
    }

    [Fact]
    public void Approvals_need_an_approver()
    {
        var model = new WorkflowDefinitionModel(null, [new WorkflowStep("approval", Title: "Approve")]);
        Assert.Contains(WorkflowRules.Validate(model, WorkflowTrigger.Submitted), e => e.Contains("approver"));
    }

    [Fact]
    public void Every_built_in_template_is_valid()
    {
        foreach (var t in WorkflowTemplates.All)
            Assert.True(WorkflowRules.Validate(t.Model, t.Trigger).Count == 0, $"Template {t.Key} is invalid");
    }
}
