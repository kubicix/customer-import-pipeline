using System.Globalization;
using System.Text;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure.Importing;
using CustomerImport.Infrastructure.Storage;
using CustomerImport.IntegrationTests.Infrastructure;
using CustomerImport.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CustomerImport.IntegrationTests.Worker;

[Collection("postgres")]
public sealed class ImportWorkerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";
    private const int RowsPerFile = 2000;

    private readonly string _storageDirectory = Path.Combine(Path.GetTempPath(), $"worker-tests-{Guid.NewGuid():N}");

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync()
    {
        if (Directory.Exists(_storageDirectory))
        {
            Directory.Delete(_storageDirectory, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Worker_processes_two_pending_files_concurrently_to_terminal_status()
    {
        // Distinct keys across both files, so neither job meets a duplicate and both end Completed.
        var firstJobId = await SeedJobAsync("IMP-20261130-000001", CsvFile(firstKey: 0));
        var secondJobId = await SeedJobAsync("IMP-20261130-000002", CsvFile(firstKey: RowsPerFile));

        var gate = new TwoJobGate();
        using var host = BuildHost(gate);

        // A bounded wait for the whole test, not a timing assertion: it only turns a hang into a failure.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await host.StartAsync(timeout.Token);
        try
        {
            // Each job's first write waits here until the other job has written too. With a single loop the
            // second job would never be claimed, the gate would never open and this await would time out.
            await gate.Opened.WaitAsync(timeout.Token);

            var jobs = await WaitUntilTerminalAsync([firstJobId, secondJobId], timeout.Token);

            Assert.All(jobs, job => Assert.Equal(ImportStatus.Completed, job.Status));
            Assert.All(jobs, job => Assert.Equal((RowsPerFile, RowsPerFile), (job.ProcessedRows, job.SuccessRows)));
            Assert.Equal(2 * RowsPerFile, await CountCustomersAsync());
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    // The production composition (AddImportWorker) with test settings, and the real writer behind the gate.
    private IHost BuildHost(TwoJobGate gate)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = fixture.ConnectionString,
            ["Import:BatchSize"] = "500",
            ["Import:MaxConcurrentJobs"] = "2",
            ["Import:PollInterval"] = "00:00:00.100",
            ["Import:LeaseDuration"] = "00:02:00",
            ["Import:StoragePath"] = _storageDirectory,
        });

        builder.Services.AddImportWorker(builder.Configuration);

        // Registered last, so this IImportBatchWriter replaces the one from AddInfrastructure.
        builder.Services.AddSingleton<PostgresImportBatchWriter>();
        builder.Services.AddSingleton<IImportBatchWriter>(provider =>
            new GatedBatchWriter(provider.GetRequiredService<PostgresImportBatchWriter>(), gate));

        return builder.Build();
    }

    private static byte[] CsvFile(int firstKey)
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var key = firstKey; key < firstKey + RowsPerFile; key++)
        {
            text.Append(CultureInfo.InvariantCulture, $"C-{key:D5},Ayşe,Yılmaz,{SyntheticNationalId.From(key + 1)},user{key}@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    // Stores the file through the real LocalFileStorage, in the directory the worker reads from.
    private async Task<Guid> SeedJobAsync(string jobNumber, byte[] content)
    {
        var storage = new LocalFileStorage(Options.Create(new ImportOptions { StoragePath = _storageDirectory }));
        var stored = await storage.SaveAsync(new MemoryStream(content), long.MaxValue, CancellationToken.None);
        var userId = await fixture.SeedUserAsync(Roles.Operator);
        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            jobNumber,
            "customers.csv",
            stored.StoredFileName,
            stored.SizeBytes,
            stored.Sha256,
            userId,
            DateTimeOffset.UtcNow);

        await using var context = fixture.CreateDbContext();
        context.ImportJobs.Add(job);
        await context.SaveChangesAsync();
        return job.Id;
    }

    // Polls until no job is Pending or Processing; the caller's token bounds the wait.
    private async Task<List<ImportJob>> WaitUntilTerminalAsync(Guid[] ids, CancellationToken ct)
    {
        while (true)
        {
            await using var context = fixture.CreateDbContext();
            var jobs = await context.ImportJobs.AsNoTracking().Where(j => ids.Contains(j.Id)).ToListAsync(ct);
            if (jobs.TrueForAll(j => j.Status is not (ImportStatus.Pending or ImportStatus.Processing)))
            {
                return jobs;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
    }

    private async Task<long> CountCustomersAsync()
    {
        await using var command = fixture.DataSource.CreateCommand("SELECT count(*) FROM customers");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Opens once writes from two different jobs have arrived, i.e. both jobs are being processed at once.</summary>
    private sealed class TwoJobGate
    {
        private readonly HashSet<Guid> _jobIds = [];
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Opened => _opened.Task;

        public Task PassAsync(Guid jobId, CancellationToken ct)
        {
            lock (_jobIds)
            {
                _jobIds.Add(jobId);
                if (_jobIds.Count == 2)
                {
                    _opened.TrySetResult();
                }
            }

            // The token lets a shutdown release a job that is still waiting here.
            return _opened.Task.WaitAsync(ct);
        }
    }

    /// <summary>Holds every write at the gate until it opens (afterwards it passes straight through).</summary>
    private sealed class GatedBatchWriter(IImportBatchWriter inner, TwoJobGate gate) : IImportBatchWriter
    {
        public async Task<BatchResult> WriteAsync(ClaimedJob job, ImportBatch batch, CancellationToken ct)
        {
            await gate.PassAsync(job.Id, ct);
            return await inner.WriteAsync(job, batch, ct);
        }
    }
}
