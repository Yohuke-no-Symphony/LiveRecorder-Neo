using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class LocalMongo : IAsyncDisposable
{
    internal const string DATABASE = "live_recorder";
    private const string OWNER = "desktop_owner";
    private const string APP = "desktop_app";
    private readonly OwnedProcess process;
    private readonly MongoClient owner;
    private readonly DatabaseCredentials credentials;
    private readonly int port;
    internal bool Exited => process.Exited;
    internal string Connection => credentials.Uri(port, APP);
    internal string ToolConnection => credentials.Uri(port, OWNER);

    private LocalMongo(OwnedProcess process, DatabaseCredentials credentials, int port)
    {
        this.process = process;
        this.credentials = credentials;
        this.port = port;
        owner = Client(credentials.Uri(port, OWNER));
    }

    private static MongoClient Client(string connection)
    {
        var settings = MongoClientSettings.FromConnectionString(connection);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);
        return new MongoClient(settings);
    }

    internal static async Task<LocalMongo> StartAsync(BundledPrograms programs, DatabaseCredentials credentials, string data, CancellationToken token)
    {
        StandaloneFiles.SecureDirectory(data);
        for (var attempt = 0; ; attempt++)
        {
            var port = LocalPorts.Available();
            var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var arguments = new List<string> { "--dbpath", data, "--bind_ip", "127.0.0.1", "--port", port.ToString(), "--auth" };
            if (!OperatingSystem.IsWindows())
            {
                arguments.Add("--nounixsocket");
            }
            var process = new OwnedProcess(programs.Mongo("mongod"), arguments, data, line =>
            {
                if (line.Contains("23016", StringComparison.Ordinal))
                {
                    try
                    {
                        using var message = JsonDocument.Parse(line);
                        if (message.RootElement.TryGetProperty("id", out var id) && id.TryGetInt32(out var value) && value == 23016)
                        {
                            listening.TrySetResult();
                        }
                    }
                    catch (JsonException)
                    {
                    }
                }
            });
            var mongo = new LocalMongo(process, credentials, port);
            try
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
                startup.CancelAfter(TimeSpan.FromMinutes(5));
                var exit = process.WaitAsync(startup.Token);
                var ready = listening.Task.WaitAsync(startup.Token);
                if (await Task.WhenAny(exit, ready) == exit)
                {
                    await exit;
                    var code = process.ExitCode;
                    if (code == 48 && attempt < 4)
                    {
                        await mongo.DisposeAsync();
                        continue;
                    }
                    throw new IOException($"MongoDB 启动失败，退出码 {code}。");
                }
                await ready;
                await mongo.AuthenticateAsync(data, startup.Token);
                await startup.CancelAsync();
                return mongo;
            }
            catch
            {
                await mongo.DisposeAsync();
                throw;
            }
        }
    }

    private async Task AuthenticateAsync(string data, CancellationToken token)
    {
        var admin = owner.GetDatabase("admin");
        var initialized = Path.Combine(data, ".standalone-authenticated");
        if (!File.Exists(initialized))
        {
            using var bootstrap = Client($"mongodb://127.0.0.1:{port}/?directConnection=true");
            try
            {
                await bootstrap.GetDatabase("admin").RunCommandAsync<BsonDocument>(CreateUser(OWNER, "root", "admin"), cancellationToken: token);
            }
            catch (MongoCommandException error) when (error.Code == 13)
            {
                // A previous launch may have created the first user before the local marker was committed.
            }
        }
        var info = await admin.RunCommandAsync<BsonDocument>(new BsonDocument("usersInfo", APP), cancellationToken: token);
        if (info["users"].AsBsonArray.Count == 0)
        {
            await admin.RunCommandAsync<BsonDocument>(CreateUser(APP, "dbOwner", DATABASE), cancellationToken: token);
        }
        if (!File.Exists(initialized))
        {
            StandaloneFiles.Save(initialized, true);
        }
    }

    private BsonDocument CreateUser(string user, string role, string database) => new()
    {
        { "createUser", user }, { "pwd", credentials.Password(user) },
        { "roles", new BsonArray { new BsonDocument { { "role", role }, { "db", database } } } }
    };

    internal async Task VerifyRestoredAsync(CancellationToken token)
    {
        Yohuke.LiveRecorder.Infrastructure.Persistence.MongoSerialization.EnsureInitialized();
        var users = owner.GetDatabase(DATABASE).GetCollection<Yohuke.LiveRecorder.Domain.UserAccount>("users");
        if (!await users.Find(user => user.Role == "Admin" && user.Status == "Active").AnyAsync(token))
        {
            throw new InvalidDataException("归档中未找到活动管理员。");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!process.Exited)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                try
                {
                    await owner.GetDatabase("admin").RunCommandAsync<BsonDocument>(
                        new BsonDocument { { "shutdown", 1 }, { "timeoutSecs", 5 } }, cancellationToken: timeout.Token);
                }
                catch (Exception error) when (error is MongoException or TimeoutException or OperationCanceledException)
                {
                    // MongoDB closes its authenticated shutdown connection before sending a reply.
                }
                try
                {
                    await process.WaitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            owner.Dispose();
            await process.DisposeAsync();
        }
    }
}
