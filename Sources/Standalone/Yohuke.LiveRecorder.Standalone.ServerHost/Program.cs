using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Yohuke.LiveRecorder.Standalone;
using Yohuke.LiveRecorder.Standalone.ServerHost;
using Yohuke.LiveRecorder.Transcoding.Worker.Hosting;

var pipeEncoding = new UTF8Encoding(false);
Console.InputEncoding = pipeEncoding;
Console.OutputEncoding = pipeEncoding;
var protocol = TextWriter.Synchronized(Console.Out);
Console.SetOut(Console.Error);
try
{
    var config = StandaloneFiles.ParseConfig(args) ?? throw new ArgumentException("缺少 --config。");
    if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
    {
        throw new InvalidOperationException("请通过桌面启动器运行子宿主。");
    }
    if (OperatingSystem.IsWindows())
    {
        WindowsWorkerProcessJob.AttachCurrentProcess();
    }
    ProcessGroup.Enter();
    void Send(HostReply reply)
    {
        protocol.WriteLine(JsonSerializer.Serialize(reply, StandaloneFiles.Json));
        protocol.Flush();
    }
    void Progress(string message)
    {
        try
        {
            Send(new HostReply(0, Progress: message));
        }
        catch (IOException)
        {
        }
    }

    using var lifetime = new CancellationTokenSource();
    await using var supervisor = new StandaloneSupervisor(config, Progress);
    var requests = Channel.CreateBounded<HostRequest>(8);
    var reader = Task.Run(async () =>
    {
        try
        {
            while (await Console.In.ReadLineAsync(lifetime.Token) is { } line)
            {
                var request = JsonSerializer.Deserialize<HostRequest>(line.AsSpan().TrimStart('\uFEFF'), StandaloneFiles.Json) ?? throw new InvalidDataException();
                await requests.Writer.WriteAsync(request, lifetime.Token);
            }
        }
        finally
        {
            requests.Writer.TryComplete();
            await lifetime.CancelAsync();
        }
    });
    await foreach (var request in requests.Reader.ReadAllAsync())
    {
        try
        {
            var value = await supervisor.ExecuteAsync(request, lifetime.Token);
            Send(new HostReply(request.Id, JsonSerializer.SerializeToElement(value, StandaloneFiles.Json)));
        }
        catch (Exception failure) when (!lifetime.IsCancellationRequested)
        {
            Send(new HostReply(request.Id, Error: failure.Message));
        }
        if (request.Command == "stop")
        {
            break;
        }
    }
    await lifetime.CancelAsync();
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
