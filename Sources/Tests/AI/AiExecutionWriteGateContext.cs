using System.Reflection;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.AI.Tests;

internal sealed class AiExecutionWriteGateContext(IMongoContext context, bool loseAcknowledgement = false) : IMongoContext
{
    private readonly TaskCompletionSource firstWriteReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource allowWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int intercepted;

    public IMongoDatabase Database => context.Database;
    internal Task FirstWriteReached => firstWriteReached.Task;

    internal void Release() => allowWrite.TrySetResult();

    public IMongoCollection<T> Collection<T>(string name)
    {
        if (typeof(T) != typeof(AiAnalysisJob))
        {
            return context.Collection<T>(name);
        }

        var collection = DispatchProxy.Create<IMongoCollection<AiAnalysisJob>, AiExecutionWriteGateProxy>();
        var proxy = (AiExecutionWriteGateProxy)(object)collection;
        proxy.Target = context.Collection<AiAnalysisJob>(name);
        proxy.Update = InterceptUpdateAsync;
        return (IMongoCollection<T>)(object)collection;
    }

    private async Task<UpdateResult> InterceptUpdateAsync(Func<Task<UpdateResult>> write, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref intercepted, 1) != 0)
        {
            return await write();
        }

        firstWriteReached.TrySetResult();
        await allowWrite.Task.WaitAsync(cancellationToken);
        var result = await write();
        if (loseAcknowledgement && result.MatchedCount > 0)
        {
            throw new TimeoutException("The MongoDB update committed before the acknowledgement was lost.");
        }

        return result;
    }
}
