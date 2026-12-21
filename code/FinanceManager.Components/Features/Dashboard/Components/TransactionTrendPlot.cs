using System.Globalization;
using System.Text;

namespace FinanceManager.Components.Features.Dashboard.Components;

public sealed record TransactionTrendPlot(string Path, string X, string Y, string Stop, string Start, string End, string Peak)
{
    // Daily balances are step values. Blend nearby closes with a Gaussian of width 1.5 days.
    public static double[] Smooth(IReadOnlyList<decimal> values)
    {
        if (values.Count == 0) return [];
        if (values.All(value => value == values[0])) return [.. values.Select(value => (double)value)];
        var result = new double[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            double total = 0, weights = 0;
            for (int k = 0; k < values.Count; k++)
            {
                var weight = Math.Exp(-(i - k) * (i - k) / 4.5);
                total += (double)values[k] * weight;
                weights += weight;
            }
            result[i] = total / weights;
        }
        return result;
    }

    public static TransactionTrendPlot Create(IReadOnlyList<double> values, int marker)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(values.Count, 2);
        var min = values.Min();
        var range = values.Max() - min;
        var step = 230d / (values.Count - 1);
        double XAt(int i) => 5 + step * i;
        var y = values.Select(value => range == 0 ? 19.5 : 33 - 27 * (value - min) / range).ToArray();

        // For equal intervals the monotone cubic tangent is the harmonic mean of
        // adjacent changes. Flatten extrema to avoid overshooting either endpoint.
        double Tangent(int i)
        {
            if (i == 0) return y[1] - y[0];
            if (i == y.Length - 1) return y[^1] - y[^2];
            var left = y[i] - y[i - 1];
            var right = y[i + 1] - y[i];
            return left * right <= 0 ? 0 : 2 * left * right / (left + right);
        }

        static string Number(double n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        var path = new StringBuilder($"M5 {Number(y[0])}");
        for (int i = 1; i < y.Length; i++)
        {
            path.Append($"C{Number(XAt(i - 1) + step / 3)} {Number(y[i - 1] + Tangent(i - 1) / 3)} ");
            path.Append($"{Number(XAt(i) - step / 3)} {Number(y[i] - Tangent(i) / 3)} {Number(XAt(i))} {Number(y[i])}");
        }
        // Gradient offsets along the curve. The line fades in and out over its outer thirds, unless the dot sits there:
        // the line always reaches the dot. The area is strongest near the dot and always fades to nothing at both ends.
        var stop = (double)marker / (values.Count - 1);
        return new(path.ToString(), Number(XAt(marker)), Number(y[marker]), Number(stop),
            Number(Math.Min(.35, stop)), Number(Math.Max(.65, stop)), Number(Math.Clamp(stop, .35, .65)));
    }
}