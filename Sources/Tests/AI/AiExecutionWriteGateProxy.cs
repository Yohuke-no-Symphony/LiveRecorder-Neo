using System.Reflection;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI.Tests;

/// <summary>拦截 AI 任务集合的异步更新，其他调用交给真实 MongoDB 集合。</summary>
public class AiExecutionWriteGateProxy : DispatchProxy
{
    internal IMongoCollection<AiAnalysisJob> Target { get; set; } = null!;
    internal Func<Func<Task<UpdateResult>>, CancellationToken, Task<UpdateResult>> Update { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IMongoCollection<AiAnalysisJob>.UpdateOneAsync) && args?[^1] is CancellationToken cancellationToken)
        {
            return Update(() => (Task<UpdateResult>)targetMethod.Invoke(Target, args)!, cancellationToken);
        }

        return targetMethod!.Invoke(Target, args);
    }
}
