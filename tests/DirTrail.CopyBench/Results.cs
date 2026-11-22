using System.Globalization;
using System.Text;

internal sealed class Csv(string directory, string name, string header) : IDisposable
{
    private readonly StreamWriter writer = Open(directory, name, header);

    private static StreamWriter Open(string directory, string name, string header)
    {
        var output = new StreamWriter(Path.Combine(directory, name), false, new UTF8Encoding(true))
        { AutoFlush = true };
        output.WriteLine(header);
        return output;
    }

    public void Write(params object?[] values) =>
        writer.WriteLine(string.Join(',', values.Select(value => "\"" +
            (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Replace("\"", "\"\"") + "\"")));
    public void Dispose() => writer.Dispose();
}

internal record Trial(string Engine, string Scenario, string Dataset, bool Passed, double? Elapsed, double? Speed);

internal static class Summary
{
    public static void Write(Csv output, List<Trial> trials)
    {
        foreach (var condition in trials.GroupBy(t => (t.Scenario, t.Dataset)))
        {
            var engines = condition.GroupBy(t => t.Engine).Select(group =>
            {
                var passed = group.Where(t => t.Passed).ToArray();
                return (Engine: group.Key, Total: group.Count(), Count: passed.Length,
                    Min: passed.Length == 0 ? null : passed.Min(t => t.Elapsed),
                    Median: Median(passed.Select(t => t.Elapsed!.Value)),
                    Max: passed.Length == 0 ? null : passed.Max(t => t.Elapsed),
                    Speed: Median(passed.Select(t => t.Speed!.Value)));
            }).OrderBy(e => e.Median ?? double.MaxValue).ToArray();
            var shell = engines.FirstOrDefault(e => e.Engine == "shell").Median;
            int rank = 0;
            foreach (var engine in engines)
                output.Write(engine.Engine, condition.Key.Scenario, condition.Key.Dataset, engine.Count,
                    engine.Min, engine.Median, engine.Max, engine.Speed, shell / engine.Median,
                    engine.Count == engine.Total, engine.Count == 0 ? null : ++rank);
        }
    }

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
