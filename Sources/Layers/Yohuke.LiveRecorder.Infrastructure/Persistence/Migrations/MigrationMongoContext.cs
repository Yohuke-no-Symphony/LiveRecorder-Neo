using MongoDB.Driver;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

internal sealed class MigrationMongoContext(IMongoDatabase database) : IMongoContext
{
    public IMongoDatabase Database => database;

    public IMongoCollection<T> Collection<T>(string name) => database.GetCollection<T>(name);
}
