using System.Globalization;
using System.Text;
using CustomerImport.SampleData;

// Usage: dotnet run --project tools/CustomerImport.SampleData -- --rows 10000 --out samples/customers_10k.csv
//        [--seed 42] [--invalid-rate 0.03] [--duplicate-rate 0.02] [--delimiter ,]
var arguments = ParseArguments(args);
if (arguments is null || !arguments.TryGetValue("rows", out var rowsText) || !arguments.TryGetValue("out", out var path))
{
    Console.Error.WriteLine("Usage: --rows <n> --out <path> [--seed 42] [--invalid-rate 0.03] [--duplicate-rate 0.02] [--delimiter ,]");
    return 1;
}

var options = new SampleOptions(
    Rows: int.Parse(rowsText, CultureInfo.InvariantCulture),
    Seed: int.Parse(arguments.GetValueOrDefault("seed", "42"), CultureInfo.InvariantCulture),
    InvalidRate: double.Parse(arguments.GetValueOrDefault("invalid-rate", "0.03"), CultureInfo.InvariantCulture),
    DuplicateRate: double.Parse(arguments.GetValueOrDefault("duplicate-rate", "0.02"), CultureInfo.InvariantCulture),
    Delimiter: arguments.GetValueOrDefault("delimiter", ",")[0]);

SampleSummary summary;
await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
await using (var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { NewLine = "\n" })
{
    summary = SampleCsvGenerator.Write(writer, options);
}

Console.WriteLine($"Wrote {options.Rows} rows to {path}");
Console.WriteLine($"Expected import result: successful={summary.Successful}, invalid={summary.Invalid}, duplicate={summary.Duplicate}");
return 0;

static Dictionary<string, string>? ParseArguments(string[] args)
{
    var result = new Dictionary<string, string>();
    for (var i = 0; i < args.Length; i += 2)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
        {
            return null;
        }

        result[args[i][2..]] = args[i + 1];
    }

    return result;
}
