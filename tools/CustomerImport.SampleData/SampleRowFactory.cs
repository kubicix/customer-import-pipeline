using System.Globalization;

namespace CustomerImport.SampleData;

/// <summary>The six ways an invalid row can be broken. Invalid rows cycle through them in this order.</summary>
public enum InvalidKind
{
    EmptyField,
    BadNationalId,
    BadEmail,
    BadPhone,
    FutureBirthDate,
    MissingColumn,
}

/// <summary>Builds the fields of one CSV row. Every value comes from the given Random or the row index, never from the clock.</summary>
public sealed class SampleRowFactory(Random rng, char delimiter)
{
    public const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";

    private const int CustomerIdIndex = 0;
    private const int NationalIdIndex = 3;
    private const int EmailIndex = 4;

    // Spreads row indexes over the nine-digit space without repeats: the step shares no factor with 900,000,000.
    private const long NationalIdStep = 48_271;

    private const int BirthDays = 20_000; // 1950-01-01 to about 2004
    private const int CreatedDays = 4_000; // 2015-01-01 to about 2025-12

    private static readonly string[] _firstNames =
        ["Ayşe", "Mehmet", "Şule", "İbrahim", "Buğra", "Zeynep", "Ömer", "Gülşen", "Çağla", "Emre", "Yağmur", "Hakan"];

    private static readonly string[] _lastNames =
        ["Yılmaz", "Kaya", "Şahin", "Çelik", "Doğan", "Öztürk", "Aydın", "Güneş", "Arslan", "Koç", "Işık", "Demir"];

    private static readonly string[] _birthFormats = ["yyyy-MM-dd", "dd.MM.yyyy"];

    private static readonly string[] _createdFormats =
        ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ss", "dd.MM.yyyy HH:mm:ss"];

    private static readonly DateTime _birthStart = new(1950, 1, 1);
    private static readonly DateTime _createdStart = new(2015, 1, 1);

    private readonly int _nationalIdOffset = rng.Next(NationalIdGenerator.BaseCount);

    public string[] CreateValid(int rowIndex)
    {
        var birth = _birthStart.AddDays(rng.Next(BirthDays));
        var created = _createdStart.AddDays(rng.Next(CreatedDays));
        var nationalIdBase = (int)((_nationalIdOffset + (rowIndex * NationalIdStep)) % NationalIdGenerator.BaseCount);

        return
        [
            string.Create(CultureInfo.InvariantCulture, $"CUST-{rowIndex + 1:D7}"),
            _firstNames[rng.Next(_firstNames.Length)],
            _lastNames[rng.Next(_lastNames.Length)],
            NationalIdGenerator.FromBase(nationalIdBase),
            string.Create(CultureInfo.InvariantCulture, $"customer{rowIndex + 1}@example.com"),
            string.Create(CultureInfo.InvariantCulture, $"05{rng.Next(30, 60)}{rng.Next(10_000_000):D7}"),
            Format(birth, _birthFormats),
            Format(created, _createdFormats),
        ];
    }

    /// <summary>Breaks exactly one thing in an otherwise valid row. Its keys stay unique, so it is never a duplicate too.</summary>
    public string[] CreateInvalid(int rowIndex, InvalidKind kind)
    {
        var fields = CreateValid(rowIndex);
        switch (kind)
        {
            case InvalidKind.EmptyField:
                fields[1] = string.Empty;
                break;
            case InvalidKind.BadNationalId:
                // Changing the last digit always breaks the 11th-digit checksum.
                var id = fields[NationalIdIndex];
                var lastDigit = ((id[^1] - '0') + 1) % 10;
                fields[NationalIdIndex] = id[..^1] + lastDigit.ToString(CultureInfo.InvariantCulture);
                break;
            case InvalidKind.BadEmail:
                // A quoted value that contains the delimiter: the CSV stays well formed, the e-mail is not valid.
                fields[EmailIndex] = $"\"customer{delimiter}{rowIndex + 1}@example.com\"";
                break;
            case InvalidKind.BadPhone:
                fields[5] = "12345";
                break;
            case InvalidKind.FutureBirthDate:
                fields[6] = "2099-01-01";
                break;
            case InvalidKind.MissingColumn:
                return fields[..^1];
        }

        return fields;
    }

    /// <summary>Valid in every way, but repeats the Customer ID or the National ID of an earlier valid row.</summary>
    public string[] CreateDuplicate(int rowIndex, bool repeatCustomerId, (string CustomerId, string NationalId) earlier)
    {
        var fields = CreateValid(rowIndex);
        if (repeatCustomerId)
        {
            fields[CustomerIdIndex] = earlier.CustomerId;
        }
        else
        {
            fields[NationalIdIndex] = earlier.NationalId;
        }

        return fields;
    }

    private string Format(DateTime date, string[] formats) =>
        date.ToString(formats[rng.Next(formats.Length)], CultureInfo.InvariantCulture);
}
