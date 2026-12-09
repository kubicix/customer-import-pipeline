using System.Text;
using CustomerImport.Application.Validation;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.SampleData;
using CustomerImport.UnitTests.Validation;

namespace CustomerImport.UnitTests.SampleData;

public class SampleDataTests
{
    [Fact]
    public void Generated_national_ids_pass_the_validator()
    {
        var rng = new Random(7);

        for (var i = 0; i < 10_000; i++)
        {
            var id = NationalIdGenerator.Create(rng);

            Assert.True(NationalIdChecksum.IsValid(id), $"Generated id failed the checksum at iteration {i}.");
        }
    }

    [Fact]
    public void Same_seed_produces_identical_output()
    {
        var options = new SampleOptions(Rows: 500, Seed: 42, InvalidRate: 0.03, DuplicateRate: 0.02, Delimiter: ',');

        var first = Generate(options);
        var second = Generate(options);
        var otherSeed = Generate(options with { Seed = 43 });

        Assert.Equal(first.Bytes, second.Bytes);
        Assert.NotEqual(first.Bytes, otherSeed.Bytes);
    }

    [Fact]
    public async Task Generated_file_matches_requested_rates()
    {
        var options = new SampleOptions(Rows: 2_000, Seed: 42, InvalidRate: 0.05, DuplicateRate: 0.05, Delimiter: ',');
        var (bytes, summary) = Generate(options);

        var validator = ValidationTestSupport.CreateValidator();
        var seenCustomerNos = new HashSet<string>();
        var seenNationalIds = new HashSet<string>();
        var rows = 0;
        var invalid = 0;
        var duplicate = 0;

        await foreach (var row in new CsvHelperCustomerReader().ReadAsync(new MemoryStream(bytes), 0, CancellationToken.None))
        {
            rows++;
            var customer = validator.Validate(row).Customer;
            if (customer is null)
            {
                invalid++;
            }
            else if (!seenCustomerNos.Add(customer.CustomerNo) | !seenNationalIds.Add(customer.NationalId))
            {
                // Non-short-circuit "|": both keys must be recorded even when the first one is already known.
                duplicate++;
            }
        }

        Assert.Equal(2_000, rows);
        Assert.Equal(100, invalid);
        Assert.Equal(100, duplicate);
        Assert.Equal(new SampleSummary(Successful: 1_800, Invalid: 100, Duplicate: 100), summary);
        Assert.StartsWith("Customer ID,First Name", Encoding.UTF8.GetString(bytes));
    }

    private static (byte[] Bytes, SampleSummary Summary) Generate(SampleOptions options)
    {
        using var stream = new MemoryStream();
        SampleSummary summary;
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" })
        {
            summary = SampleCsvGenerator.Write(writer, options);
        }

        return (stream.ToArray(), summary);
    }
}
