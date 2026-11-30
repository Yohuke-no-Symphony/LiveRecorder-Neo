using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.AI.Tests;

internal sealed class AiTaskLogFaultContext(IMongoContext context, bool invalidFormat) : IMongoContext
{
    private int logLookups;

    public IMongoDatabase Database => context.Database;
    internal int LogLookups => Volatile.Read(ref logLookups);

    public IMongoCollection<T> Collection<T>(string name)
    {
        if (typeof(T) == typeof(TranscodeWorkerLogBatch))
        {
            Interlocked.Increment(ref logLookups);
            if (invalidFormat)
            {
                throw new FormatException("The test task log payload could not be formatted.");
            }
            throw new TimeoutException("The test task log collection is unavailable.");
        }

        return context.Collection<T>(name);
    }
}
