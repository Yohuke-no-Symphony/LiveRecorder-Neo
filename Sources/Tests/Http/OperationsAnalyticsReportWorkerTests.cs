using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>Checks the report worker's immutable inputs and published artifact format.</summary>
public sealed class OperationsAnalyticsReportWorkerTests
{
    private const string REPORT_ID = "report-1";
    private const string REPORT_FINGERPRINT = "report-version-1";
    private static readonly DateOnly ReportDay = new(2026, 5, 11);

    /// <summary>Loads one fixed index at a time and publishes the report, both pages, and UID details.</summary>
    [Fact]
    public async Task PublishesAnAddressableReportArtifact()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var staged = new MemoryStream();
        using var job = CreateJob();
        OperationsAnalyticsIndexUpload? published = null;
        var (input, indexes) = CreateInput();
        var sources = new List<string>();
        try
        {
            using var handler = new AiWorkerTestHttpHandler(respond: async (request, token) =>
            {
                Assert.Equal("1", Assert.Single(request.Headers.GetValues("X-Analytics-Attempt")));
                Assert.Equal("lease", Assert.Single(request.Headers.GetValues("X-Analytics-Lease-Token")));
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/report-input", StringComparison.Ordinal))
                {
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(input, options: WorkerProtocol.JsonOptions) };
                }
                if (path.Contains("/report-sources/", StringComparison.Ordinal))
                {
                    Assert.Empty(Directory.EnumerateFiles(directory, "source.json", SearchOption.AllDirectories));
                    var downloading = job.Snapshot();
                    Assert.Equal("Downloading", downloading.Stage);
                    Assert.Equal(new[] { "Preparing", "Downloading", "Aggregating", "Uploading", "Reporting" },
                        downloading.Stages.Select(stage => stage.Id));
                    Assert.Equal("Completed", downloading.Stages[0].State);
                    Assert.Equal("Running", downloading.Stages[1].State);
                    Assert.Equal(100d * sources.Count / input.Sources.Length, downloading.Stages[1].Progress, precision: 6);
                    Assert.Equal("Pending", downloading.Stages[2].State);
                    Assert.True(job.IsTransferStage());
                    var id = path.Split('/')[^1];
                    sources.Add(id);
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(indexes[id]) };
                }
                if (path.EndsWith("/index", StringComparison.Ordinal))
                {
                    if (request.Method == HttpMethod.Put)
                    {
                        Assert.Equal(staged.Length.ToString(CultureInfo.InvariantCulture),
                            Assert.Single(request.Headers.GetValues("Upload-Offset")));
                        await request.Content!.CopyToAsync(staged, token);
                    }
                    var response = new HttpResponseMessage(HttpStatusCode.NoContent);
                    response.Headers.Add("Upload-Offset", staged.Length.ToString(CultureInfo.InvariantCulture));
                    return response;
                }
                Assert.EndsWith("/complete", path, StringComparison.Ordinal);
                published = await request.Content!.ReadFromJsonAsync<OperationsAnalyticsIndexUpload>(WorkerProtocol.JsonOptions, token);
                return new(HttpStatusCode.NoContent);
            });
            var completed = await RunAsync(handler, directory, job);
            Assert.Equal(input.Sources.Select(source => source.Id), sources);
            Assert.NotNull(published);
            Assert.Equal(REPORT_FINGERPRINT, published.Fingerprint);
            Assert.Equal(staged.Length, published.Length);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(staged.ToArray())), published.Sha256);
            var stages = Assert.IsAssignableFrom<IReadOnlyList<OperationsAnalyticsStage>>(published.Stages);
            Assert.Equal(new[] { "Preparing", "Downloading", "Aggregating", "Uploading", "Reporting" }, stages.Select(stage => stage.Id));
            Assert.All(stages.Take(4), stage =>
            {
                Assert.Equal("Completed", stage.State);
                Assert.Equal(100, stage.Progress);
                Assert.NotNull(stage.StartedAtUtc);
                Assert.NotNull(stage.FinishedAtUtc);
                Assert.True(stage.ElapsedMs >= 0);
            });
            Assert.True(stages[1].FinishedAtUtc!.Value <= stages[2].StartedAtUtc!.Value);
            Assert.Equal("Running", stages[4].State);
            Assert.NotNull(stages[4].StartedAtUtc);
            Assert.Null(stages[4].FinishedAtUtc);
            Assert.Equal(1, completed.Progress);
            Assert.All(completed.Stages, stage => Assert.Equal("Completed", stage.State));
            staged.Position = 0;
            using var archive = new ZipArchive(staged, ZipArchiveMode.Read);
            var report = await ReadEntryAsync<OperationsAnalyticsReport>(archive, "summary.json");
            Assert.Equal(51, report.CombinationCount);
            Assert.Equal(51, report.Totals.InteractionUsers);
            Assert.Equal(50, (await ReadEntryAsync<OperationsAnalyticsCombination[]>(archive, "combinations/1.json")).Length);
            Assert.Single(await ReadEntryAsync<OperationsAnalyticsCombination[]>(archive, "combinations/2.json"));
            var users = await ReadEntryAsync<OperationsAnalyticsUserArtifact[]>(archive, "users/64.json");
            var user = Assert.Single(users, value => value.Detail.Uid == "868");
            Assert.Equal(2, user.Detail.Rooms.Length);
            Assert.NotEmpty(user.Evidence);
            Assert.NotEmpty(await ReadEntryAsync<OperationsAnalyticsEvidenceReference[]>(archive, "evidence.json"));
            Assert.Empty(Directory.EnumerateFiles(directory, "report.zip", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>Rejects an index whose digest differs before it can upload a report.</summary>
    [Fact]
    public async Task RejectsDifferentIndexContent()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var job = CreateJob();
        var (input, indexes) = CreateInput();
        var first = input.Sources[0];
        input.Sources[0] = first with { Sha256 = new string('0', 64) };
        try
        {
            using var handler = new AiWorkerTestHttpHandler(respond: (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                HttpResponseMessage response;
                if (path.EndsWith("/report-input", StringComparison.Ordinal))
                {
                    response = new(HttpStatusCode.OK) { Content = JsonContent.Create(input, options: WorkerProtocol.JsonOptions) };
                }
                else
                {
                    Assert.EndsWith("/report-sources/" + first.Id, path, StringComparison.Ordinal);
                    response = new(HttpStatusCode.OK) { Content = new ByteArrayContent(indexes[first.Id]) };
                }
                return Task.FromResult(response);
            });
            await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(handler, directory, job));
            var failed = Assert.Single(job.FailStage("OPERATIONS_ANALYTICS_WORKER_FAILED"), stage => stage.State == "Failed");
            Assert.Equal("Downloading", failed.Id);
            Assert.Empty(Directory.EnumerateFiles(directory, "source.json", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>无归档下载的索引仍记录实际计算阶段和失败位置。</summary>
    [Fact]
    public void IndexStagesSkipAnUnusedDownload()
    {
        using var job = new AnalyticsJobExecution(new() { Kind = OperationsAnalyticsAssignment.INDEX_SESSION }, CancellationToken.None);
        job.StartStage("Preparing");
        job.FinishStage();
        job.StartStage("Indexing");
        job.ReportStage(50);

        var running = job.Snapshot();
        Assert.Equal("Indexing", running.Stage);
        Assert.InRange(running.Progress, 0.35, 0.75);
        Assert.Equal(new[] { "Preparing", "Downloading", "Indexing", "Uploading", "Reporting" }, running.Stages.Select(stage => stage.Id));
        Assert.Equal("Skipped", running.Stages[1].State);
        Assert.Null(running.Stages[1].StartedAtUtc);
        Assert.Null(running.Stages[1].FinishedAtUtc);
        Assert.Equal(0, running.Stages[1].ElapsedMs);

        var failed = Assert.Single(job.FailStage("OPERATIONS_ANALYTICS_WORKER_FAILED"), stage => stage.State == "Failed");
        Assert.Equal("Indexing", failed.Id);
        Assert.Equal(50, failed.Progress);
        Assert.NotNull(failed.FinishedAtUtc);
        Assert.Equal("OPERATIONS_ANALYTICS_WORKER_FAILED", failed.ErrorCode);
    }

    private static AnalyticsJobExecution CreateJob() => new(new()
    {
        Kind = OperationsAnalyticsAssignment.BUILD_REPORT, JobId = REPORT_ID, Attempt = 1, LeaseToken = "lease", Fingerprint = REPORT_FINGERPRINT
    }, CancellationToken.None);

    private static async Task<WorkerJobProgress> RunAsync(HttpMessageHandler handler, string directory, AnalyticsJobExecution job)
    {
        using var workspace = new AnalyticsWorkspace("test", _ => { });
        using var transport = new AnalyticsExecutionTransport(new() { ApiBaseUrl = "http://127.0.0.1", WorkerId = "test", Secret = "test" }, handler);
        await new AnalyticsReportExecution(transport, workspace).RunAsync(job, new() { TempDirectory = directory, MinimumFreeBytes = 0 });
        return job.Snapshot();
    }

    private static async Task<T> ReadEntryAsync<T>(ZipArchive archive, string path)
    {
        await using var stream = Assert.Single(archive.Entries, value => value.FullName == path).Open();
        return (await JsonSerializer.DeserializeAsync<T>(stream, WorkerProtocol.JsonOptions))!;
    }

    private static (OperationsAnalyticsReportInput Input, Dictionary<string, byte[]> Indexes) CreateInput()
    {
        var rooms = Enumerable.Range(1, 6).Select(value => new OperationsAnalyticsRoom
        {
            Id = value.ToString(CultureInfo.InvariantCulture), Name = "Test room", StreamerId = value.ToString(CultureInfo.InvariantCulture)
        }).ToArray();
        var indexes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var sources = new List<OperationsAnalyticsReportSource>();
        var timestamp = ReportDay.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        for (var bit = 0; bit < rooms.Length; bit++)
        {
            var id = rooms[bit].Id;
            var index = new OperationsAnalyticsIndex
            {
                SessionId = "session-" + id, Fingerprint = "archive-" + id, RoomId = bit + 1, StreamerId = id, SourceCount = 1,
                Rows = Enumerable.Range(1, 51).Where(mask => (mask & (1 << bit)) != 0).Select(mask => new OperationsAnalyticsIndexRow
                {
                    Date = ReportDay, UserId = (100 + 256 * mask).ToString(CultureInfo.InvariantCulture),
                    DanmuCount = 1, FirstInteractionAtUtc = timestamp, DanmuSamples = [new("0", mask, 0, timestamp, 12)]
                }).ToArray()
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(index, WorkerProtocol.JsonOptions);
            indexes.Add(id, bytes);
            sources.Add(new()
            {
                Id = id, SessionId = index.SessionId, Fingerprint = index.Fingerprint, Length = bytes.LongLength,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes))
            });
        }
        return (new()
        {
            ReportId = REPORT_ID, Fingerprint = REPORT_FINGERPRINT, Rooms = rooms, Sources = sources.ToArray(),
            Coverage = new() { IndexedSessions = rooms.Length, SelectedSessions = rooms.Length },
            Query = new() { RoomIds = rooms.Select(value => value.Id).ToArray(), StartDate = ReportDay, EndDate = ReportDay }
        }, indexes);
    }
}
