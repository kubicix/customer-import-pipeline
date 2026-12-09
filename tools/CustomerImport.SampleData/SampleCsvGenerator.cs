namespace CustomerImport.SampleData;

public sealed record SampleOptions(int Rows, int Seed, double InvalidRate, double DuplicateRate, char Delimiter);

/// <summary>What the generated file should produce when it is imported.</summary>
public sealed record SampleSummary(int Successful, int Invalid, int Duplicate);

/// <summary>Writes the sample file one row at a time, so memory stays flat however many rows are asked for.</summary>
public static class SampleCsvGenerator
{
    // Earlier valid keys that duplicates may copy. Bounded, so a million-row file does not keep a million keys.
    private const int PoolSize = 1_000;

    private static readonly int _invalidKindCount = Enum.GetValues<InvalidKind>().Length;

    private enum RowKind
    {
        Valid,
        Invalid,
        Duplicate,
    }

    public static SampleSummary Write(TextWriter writer, SampleOptions options)
    {
        var invalidCount = (int)Math.Round(options.Rows * options.InvalidRate, MidpointRounding.AwayFromZero);
        var duplicateCount = (int)Math.Round(options.Rows * options.DuplicateRate, MidpointRounding.AwayFromZero);
        if (options.Rows < 1 || invalidCount + duplicateCount >= options.Rows)
        {
            throw new ArgumentException("Rows must be positive and leave at least one valid row after the invalid and duplicate rows.");
        }

        var rng = new Random(options.Seed);
        var factory = new SampleRowFactory(rng, options.Delimiter);
        var pool = new List<(string CustomerId, string NationalId)>(PoolSize);
        var invalidLeft = invalidCount;
        var duplicateLeft = duplicateCount;
        var invalidSeen = 0;
        var duplicateSeen = 0;

        WriteLine(writer, SampleRowFactory.Header.Split(','), options.Delimiter);
        for (var i = 0; i < options.Rows; i++)
        {
            // Each kind is picked with odds left/remaining, so the totals come out exact and the positions depend only on the seed.
            // Row 0 stays valid when duplicates are wanted, so there is always an earlier row to copy.
            var roll = rng.Next(options.Rows - i);
            var kind = i == 0 && duplicateCount > 0 ? RowKind.Valid : PickKind(roll, invalidLeft, duplicateLeft);

            string[] fields;
            switch (kind)
            {
                case RowKind.Invalid:
                    fields = factory.CreateInvalid(i, (InvalidKind)(invalidSeen++ % _invalidKindCount));
                    invalidLeft--;
                    break;
                case RowKind.Duplicate:
                    var earlier = pool[rng.Next(pool.Count)];
                    fields = factory.CreateDuplicate(i, repeatCustomerId: duplicateSeen++ % 2 == 0, earlier);
                    duplicateLeft--;
                    break;
                default:
                    fields = factory.CreateValid(i);
                    Remember(pool, rng, (fields[0], fields[3]));
                    break;
            }

            WriteLine(writer, fields, options.Delimiter);
        }

        return new SampleSummary(options.Rows - invalidCount - duplicateCount, invalidCount, duplicateCount);
    }

    private static RowKind PickKind(int roll, int invalidLeft, int duplicateLeft)
    {
        if (roll < invalidLeft)
        {
            return RowKind.Invalid;
        }

        return roll < invalidLeft + duplicateLeft ? RowKind.Duplicate : RowKind.Valid;
    }

    private static void Remember(List<(string CustomerId, string NationalId)> pool, Random rng, (string, string) keys)
    {
        if (pool.Count < PoolSize)
        {
            pool.Add(keys);
        }
        else
        {
            pool[rng.Next(PoolSize)] = keys;
        }
    }

    private static void WriteLine(TextWriter writer, string[] fields, char delimiter)
    {
        writer.Write(string.Join(delimiter, fields));
        writer.Write('\n');
    }
}
