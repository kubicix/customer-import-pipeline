# Sample data

`customers_10k.csv`: 10,000 rows (excluding the header) of synthetic customer data. Contains no real people. UTF-8 (no BOM), `\n` line endings, `,` delimiter.

## Generation

```
dotnet run --project tools/CustomerImport.SampleData -- --rows 10000 --out samples/customers_10k.csv --seed 42
```

The same `--seed` always produces a byte-for-byte identical file. Default rates: `--invalid-rate 0.03`, `--duplicate-rate 0.02`, `--delimiter ,`.

## Expected result

At the end of a run the generator prints this line:

```
Expected import result: successful=9500, invalid=300, duplicate=200
```

| Result | Rows |
|---|---|
| Successful | 9,500 |
| Invalid | 300 |
| Duplicate | 200 |

- Invalid rows are distributed in turn across six error types: empty field, malformed Turkish national ID number (TCKN), malformed email (quoted, contains a comma), malformed phone number, birth date in the future, missing column. Each invalid row has exactly one defect.
- Duplicate rows are valid; they repeat the `Customer ID` or `National ID` value of an earlier row, in turn.
- Names include Turkish characters (Ş, İ, ğ, ç, ö, ü, ı).
