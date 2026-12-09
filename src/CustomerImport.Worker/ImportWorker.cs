using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using Microsoft.Extensions.Options;

namespace CustomerImport.Worker;

/// <summary>
/// Runs MaxConcurrentJobs independent loops. Each loop claims a job, processes it in its own DI scope and claims
/// the next one; when the queue is empty it waits PollInterval. A loop never dies on an error: it logs it, waits
/// and tries again. On shutdown the processor releases the running job, and the loops exit.
/// </summary>
public sealed partial class ImportWorker(
    IImportJobQueue queue,
    IServiceScopeFactory scopeFactory,
    IOptions<ImportOptions> options,
    TimeProvider timeProvider,
    ILogger<ImportWorker> logger) : BackgroundService
{
    // locked_by is varchar(100).
    private const int MaxWorkerIdLength = 100;

    // One worker instance per process, so this identifies the process. It keeps two containers that happen
    // to share a host name apart, and a restarted process from its own earlier claims.
    private readonly Guid _processId = Guid.NewGuid();
    private readonly ImportOptions _options = options.Value;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loops = Enumerable.Range(0, _options.MaxConcurrentJobs)
            .Select(loopIndex => RunLoopAsync(WorkerIdFor(loopIndex), stoppingToken))
            .ToArray();
        return Task.WhenAll(loops);
    }

    private async Task RunLoopAsync(string workerId, CancellationToken stoppingToken)
    {
        LogLoopStarted(logger, workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            var processedJob = false;
            try
            {
                processedJob = await TryProcessNextJobAsync(workerId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Claim or scope failure (e.g. a rare deadlock on the claim). The message carries no row data.
                LogLoopError(logger, ex, workerId);
            }

            // After a job, claim the next one right away; after an empty queue or an error, wait first.
            if (!processedJob)
            {
                await WaitForNextPollAsync(stoppingToken);
            }
        }

        LogLoopStopped(logger, workerId);
    }

    private async Task<bool> TryProcessNextJobAsync(string workerId, CancellationToken stoppingToken)
    {
        var job = await queue.TryClaimAsync(workerId, stoppingToken);
        if (job is null)
        {
            return false;
        }

        LogJobClaimed(logger, job.Id, job.JobNumber, job.Attempt, workerId);

        // ImportProcessor is scoped: every job gets fresh scoped services, disposed when the job ends.
        await using var scope = scopeFactory.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<ImportProcessor>();
        await processor.ProcessAsync(job, stoppingToken);
        return true;
    }

    // Returns early on shutdown; the loop condition then ends the loop.
    private async Task WaitForNextPollAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(_options.PollInterval, timeProvider, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    // "{machine}:{process}:{loop}". Only the machine name is shortened, so the id always fits locked_by and
    // the process and loop parts that make it unique are never cut.
    private string WorkerIdFor(int loopIndex)
    {
        var suffix = $":{_processId:N}:{loopIndex}";
        var machineName = Environment.MachineName;
        var maxMachineNameLength = MaxWorkerIdLength - suffix.Length;
        if (machineName.Length > maxMachineNameLength)
        {
            machineName = machineName[..maxMachineNameLength];
        }

        return machineName + suffix;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker loop {WorkerId} started")]
    private static partial void LogLoopStarted(ILogger logger, string workerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker loop {WorkerId} stopped")]
    private static partial void LogLoopStopped(ILogger logger, string workerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker loop {WorkerId} claimed job {JobId} ({JobNumber}), attempt {Attempt}")]
    private static partial void LogJobClaimed(ILogger logger, Guid jobId, string jobNumber, int attempt, string workerId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Worker loop {WorkerId} hit an unexpected error; it retries after the poll interval")]
    private static partial void LogLoopError(ILogger logger, Exception exception, string workerId);
}
