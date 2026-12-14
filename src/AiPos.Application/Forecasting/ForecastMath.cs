namespace AiPos.Application.Forecasting;

/// <param name="History">Units sold per day, oldest first. Day 0 = <paramref name="FirstDate"/>.</param>
/// <param name="Censored">True for days the item was out of stock with no sales: real demand is unknown, so those days are imputed.</param>
/// <param name="HistoryMultipliers">Event effect per history day (1.4 = Eid +40%); history is divided by it. Null = none.</param>
/// <param name="FutureMultipliers">Event effect per forecast day; forecasts are multiplied by it. Null = none.</param>
public sealed record ForecastInput(double[] History, bool[] Censored, DateOnly FirstDate, int Horizon,
    double[]? HistoryMultipliers = null, double[]? FutureMultipliers = null);

public sealed record ForecastOutput(
    string Method, double[] Daily, double[] Low, double[] High, double DailyStdDev,
    double? WapePercent, double? BiasPercent, bool Intermittent, bool LowConfidence, double TrendPercent,
    int HistoryDays, int CensoredDays);

/// <summary>
/// Demand forecasting for one item in one store (Phase 6). Small, explainable models picked per item by back-testing
/// the last 14 days: moving average, weekday-seasonal level, damped Holt trend with weekday seasonality, and
/// Croston (SBA) for slow, lumpy items. Pure code — no database, no AI — so it is easy to unit test.
/// </summary>
public static class ForecastMath
{
    public const int BacktestDays = 14;
    private const double Z80 = 1.2816;   // 80% two-sided band

    private delegate double[] Model(double[] data, DateOnly first, int horizon);

    public static ForecastOutput Forecast(ForecastInput input)
    {
        var h = Math.Max(1, input.Horizon);
        var raw = input.History;

        // Ignore the time before the item's first sale (not yet listed).
        var start = Array.FindIndex(raw, v => v > 0);
        if (start < 0)
            return new ForecastOutput("none", new double[h], new double[h], new double[h], 0, null, null, false, true, 0, 0, 0);

        var n = raw.Length - start;
        var first = input.FirstDate.AddDays(start);
        var data = new double[n];
        var censored = 0;
        for (var i = 0; i < n; i++)
        {
            var v = Math.Max(0, raw[start + i]);
            var m = input.HistoryMultipliers is { } hm && hm.Length > start + i && hm[start + i] > 0 ? hm[start + i] : 1;
            data[i] = v / m;
        }
        // Stock-out days: replace with the average of nearby in-stock days (else they would pull the forecast down).
        for (var i = 0; i < n; i++)
        {
            if (!(input.Censored.Length > start + i && input.Censored[start + i]) || data[i] > 0) continue;
            censored++;
            var near = Enumerable.Range(Math.Max(0, i - 28), Math.Min(n, i + 15) - Math.Max(0, i - 28))
                .Where(j => j != i && !(input.Censored.Length > start + j && input.Censored[start + j])).Select(j => data[j]).ToList();
            data[i] = near.Count > 0 ? near.Average() : 0;
        }

        var nonZero = data.Count(v => v > 0);
        var intermittent = nonZero > 0 && (double)n / nonZero >= 1.32;

        var models = new List<(string Name, Model Fit)> { ("moving-average", MovingAverage) };
        if (n >= 21 && !intermittent) models.Add(("seasonal", Seasonal));
        if (n >= 42 && !intermittent) models.Add(("holt", Holt));
        if (intermittent) models.Add(("croston", Croston));

        // Pick the model with the lowest back-test error on the last 14 days.
        string method = intermittent ? "croston" : models.Count > 1 ? models[1].Name : models[0].Name;
        double? wape = null, bias = null;
        double std;
        if (n >= BacktestDays + 14)
        {
            var train = data[..(n - BacktestDays)];
            var actual = data[(n - BacktestDays)..];
            var best = double.MaxValue;
            double[]? bestErrors = null;
            foreach (var (name, fit) in models)
            {
                var f = fit(train, first, BacktestDays);
                var errors = actual.Select((a, i) => a - f[i]).ToArray();
                var sumActual = actual.Sum();
                var score = errors.Sum(Math.Abs) / Math.Max(sumActual, 1e-9);
                if (score < best - 1e-9)
                {
                    best = score;
                    method = name;
                    bestErrors = errors;
                    wape = sumActual > 0 ? score * 100 : null;
                    bias = sumActual > 0 ? -errors.Sum() / sumActual * 100 : null; // + = forecast too high
                }
            }
            var mean = bestErrors!.Average();
            std = Math.Sqrt(bestErrors.Sum(e => (e - mean) * (e - mean)) / Math.Max(1, bestErrors.Length - 1));
        }
        else
        {
            // Short history: Poisson-like spread, or the spread of what we have.
            var mean = data.Average();
            var sd = Math.Sqrt(data.Sum(v => (v - mean) * (v - mean)) / Math.Max(1, n - 1));
            std = Math.Max(Math.Sqrt(Math.Max(mean, 0)), sd);
        }

        var model = models.First(m => m.Name == method).Fit;
        var daily = model(data, first, h);
        var low = new double[h];
        var high = new double[h];
        for (var i = 0; i < h; i++)
        {
            var m = input.FutureMultipliers is { } fm && fm.Length > i && fm[i] > 0 ? fm[i] : 1;
            daily[i] = Math.Max(0, daily[i] * m);
            var spread = Z80 * std * m * Math.Sqrt(1 + i / 14.0); // uncertainty grows slowly with distance
            low[i] = Math.Max(0, daily[i] - spread);
            high[i] = daily[i] + spread;
        }

        var trend = 0.0;
        if (n >= 56)
        {
            var recent = data[(n - 28)..].Average();
            var before = data[(n - 56)..(n - 28)].Average();
            trend = before > 0 ? (recent - before) / before * 100 : 0;
        }

        var lowConfidence = n < 28 || wape is > 60 || data[Math.Max(0, n - 28)..].Sum() < 3;
        return new ForecastOutput(method, daily, low, high, std, wape, bias, intermittent, lowConfidence, trend, n, censored);
    }

    // ------------------------------------------------------------------ models
    /// <summary>Flat: mean of the last 28 days.</summary>
    private static double[] MovingAverage(double[] d, DateOnly first, int h)
    {
        var level = d[Math.Max(0, d.Length - 28)..].Average();
        return Enumerable.Repeat(level, h).ToArray();
    }

    /// <summary>Recent level × weekday pattern (Friday and Sunday are often different in Pakistan).</summary>
    private static double[] Seasonal(double[] d, DateOnly first, int h)
    {
        var idx = WeekdayIndex(d, first);
        var tail = Math.Max(0, d.Length - 28);
        var level = Enumerable.Range(tail, d.Length - tail).Average(i => d[i] / idx[Weekday(first, i)]);
        return Enumerable.Range(0, h).Select(k => level * idx[Weekday(first, d.Length + k)]).ToArray();
    }

    /// <summary>Damped-trend Holt on the weekday-adjusted series; parameters chosen by one-step error.</summary>
    private static double[] Holt(double[] d, DateOnly first, int h)
    {
        var idx = WeekdayIndex(d, first);
        var x = d.Select((v, i) => v / idx[Weekday(first, i)]).ToArray();
        const double phi = 0.9;
        double bestSse = double.MaxValue, bestL = x[0], bestT = 0;
        foreach (var alpha in new[] { 0.1, 0.2, 0.3, 0.5 })
            foreach (var beta in new[] { 0.01, 0.05, 0.1 })
            {
                double level = x[..7].Average(), trend = 0, sse = 0;
                for (var i = 7; i < x.Length; i++)
                {
                    var forecast = level + phi * trend;
                    sse += (x[i] - forecast) * (x[i] - forecast);
                    var newLevel = alpha * x[i] + (1 - alpha) * forecast;
                    trend = beta * (newLevel - level) + (1 - beta) * phi * trend;
                    level = newLevel;
                }
                if (sse < bestSse) { bestSse = sse; bestL = level; bestT = trend; }
            }
        var result = new double[h];
        double damp = 0;
        for (var k = 0; k < h; k++)
        {
            damp += Math.Pow(phi, k + 1);
            result[k] = Math.Max(0, bestL + damp * bestT) * idx[Weekday(first, d.Length + k)];
        }
        return result;
    }

    /// <summary>Croston with the Syntetos–Boylan correction, for items that sell on few days.</summary>
    private static double[] Croston(double[] d, DateOnly first, int h)
    {
        const double alpha = 0.1;
        double? size = null, interval = null;
        var gap = 1;
        foreach (var v in d)
        {
            if (v > 0)
            {
                size = size is null ? v : alpha * v + (1 - alpha) * size.Value;
                interval = interval is null ? gap : alpha * gap + (1 - alpha) * interval.Value;
                gap = 1;
            }
            else gap++;
        }
        var rate = size is null || interval is null ? 0 : (1 - alpha / 2) * size.Value / interval.Value;
        return Enumerable.Repeat(rate, h).ToArray();
    }

    /// <summary>Weekday multipliers from the last 8 weeks (mean 1). Weekdays with no data get 1.</summary>
    private static double[] WeekdayIndex(double[] d, DateOnly first)
    {
        var from = Math.Max(0, d.Length - 56);
        var sums = new double[7];
        var counts = new int[7];
        for (var i = from; i < d.Length; i++) { sums[Weekday(first, i)] += d[i]; counts[Weekday(first, i)]++; }
        var overall = Enumerable.Range(from, d.Length - from).Select(i => d[i]).DefaultIfEmpty(0).Average();
        var idx = new double[7];
        for (var w = 0; w < 7; w++)
            idx[w] = counts[w] == 0 || overall <= 0 ? 1 : Math.Clamp(sums[w] / counts[w] / overall, 0.2, 5);
        var mean = idx.Average();
        for (var w = 0; w < 7; w++) idx[w] /= mean;
        return idx;
    }

    private static int Weekday(DateOnly first, int offset) => (int)first.AddDays(offset).DayOfWeek;

    // ------------------------------------------------------------------ inventory math
    /// <summary>Inverse of the standard normal CDF (Acklam). 0.95 → 1.645.</summary>
    public static double NormalInverse(double p)
    {
        p = Math.Clamp(p, 0.5, 0.9999);
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] e = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];
        const double high = 1 - 0.02425;
        if (p > high)
        {
            var q = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((e[0] * q + e[1]) * q + e[2]) * q + e[3]) * q + 1);
        }
        var r = p - 0.5;
        var s = r * r;
        return (((((a[0] * s + a[1]) * s + a[2]) * s + a[3]) * s + a[4]) * s + a[5]) * r / (((((b[0] * s + b[1]) * s + b[2]) * s + b[3]) * s + b[4]) * s + 1);
    }

    /// <summary>First day (0-based) on which cumulative forecast demand exceeds stock; null if not within the horizon.</summary>
    public static int? DaysUntilStockout(double onHand, IReadOnlyList<double> daily)
    {
        if (onHand <= 0) return 0;
        var left = onHand;
        for (var i = 0; i < daily.Count; i++)
        {
            left -= daily[i];
            if (left < 0) return i;
        }
        return null;
    }

    /// <summary>Rounds an order up to the minimum and to whole packs.</summary>
    public static double RoundOrder(double qty, double minOrder, double packSize)
    {
        if (qty <= 0) return 0;
        qty = Math.Max(qty, minOrder);
        return packSize > 1 ? Math.Ceiling(qty / packSize - 1e-9) * packSize : Math.Ceiling(qty - 1e-9);
    }
}
