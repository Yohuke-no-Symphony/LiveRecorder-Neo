using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private string ReceiptPath(string turn, string activity) =>
        Path.Combine(paths.DataDirectory, "agent", "receipts", Hash(turn), Hash(activity) + ".json");
    private string BlobPath(string owner, string digest) => Path.Combine(paths.DataDirectory, "agent", "files", Hash(owner), digest);

    private async Task<HashSet<string>> PriorPlaybackUrlsAsync(IEnumerable<AgentTurn> turns, IReadOnlySet<string> authorized, CancellationToken ct)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var receipts = from turn in turns where !turn.SharedCopy
            from activity in turn.Activities
            where activity.State == "Completed" && activity.Name is ("create_playback_link" or "read_evidence") && authorized.Contains(activity.Name)
            select (turn, activity);
        foreach (var (turn, activity) in receipts)
        {
            if (string.IsNullOrEmpty(activity.Output))
            {
                continue;
            }
            JsonObject? receipt;
            try
            {
                receipt = JsonNode.Parse(activity.Output) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }
            if (receipt?["url"] is null && receipt?["truncated"]?.GetValue<bool>() == true)
            {
                var path = ReceiptPath(turn.SourceTurnId ?? turn.Id, activity.Id);
                if (File.Exists(path))
                {
                    await using var file = File.OpenRead(path);
                    receipt = await JsonNode.ParseAsync(file, cancellationToken: ct) as JsonObject;
                }
            }
            if (receipt?["url"]?.GetValue<string>() is { } url &&
                (url.StartsWith("/sessions/", StringComparison.Ordinal) || url.StartsWith("/archives/live/", StringComparison.Ordinal)))
            {
                urls.Add(url);
            }
        }
        return urls;
    }

    /// <summary>核验租约并记录或执行一个工具。所有业务写入复用同一份已批准参数。</summary>
    public async Task<object> ToolAsync(string worker, string id, int attempt, string token, string callId, JsonObject body, CancellationToken ct)
    {
        if (callId.Length is < 1 or > 200)
        {
            throw Invalid();
        }
        var name = Required(body, "name", 90);
        var args = body["arguments"] as JsonObject ?? throw Invalid();
        var arguments = args.ToJsonString();
        if (arguments.Length > 96000)
        {
            throw Invalid();
        }
        var local = name is "list_files" or "read_file" or "write_file" or "run_python" or "publish_file";
        var write = AgentDataTools.IsWrite(name);
        AgentTurn initial;
        await using (var guard = await LockAsync(ct))
        {
            var (turn, chat) = await LeaseAsync(worker, id, attempt, token, ct);
            if (chat.Deleted || turn.CancelRequested || turn.State is not ("Running" or "AwaitingApproval"))
            {
                throw Conflict();
            }
            await OwnedAsync(chat.Id, chat.OwnerId, ct);
            if (name == AgentUserInput.TOOL_NAME)
            {
                return await RequestUserInputAsync(turn, callId, args, arguments, ct);
            }
            if (!local)
            {
                if (!AgentDataTools.Describe().Any(d => d!["function"]!["name"]!.ToString() == name))
                {
                    throw Invalid();
                }
                await data.RequireAsync(chat.OwnerId, AgentDataTools.PermissionsFor(name, args), ct);
            }
            var activity = turn.Activities.FirstOrDefault(a => a.Id == callId);
            if (activity is null)
            {
                activity = new()
                {
                    Id = callId,
                    Name = name,
                    DraftOffset = turn.Draft.Length,
                    Arguments = arguments,
                    State = write ? "AwaitingApproval" : "Running"
                };
                turn.Activities.Add(activity);
            }
            else if (activity.Name != name || activity.Arguments != arguments)
            {
                throw Conflict();
            }
            if (activity.State is "Completed" or "Failed")
            {
                var path = ReceiptPath(id, callId);
                var value = File.Exists(path) ? JsonNode.Parse(await File.ReadAllTextAsync(path, ct)) : JsonValue.Create(activity.Output);
                if (!local && value is JsonObject receipt && receipt["sourceSessionIds"] is JsonArray sources)
                {
                    var ids = sources.Select(source => source!.GetValue<string>()).ToArray();
                    await data.RecheckSourcesAsync(chat.OwnerId, AgentDataTools.PermissionsFor(name, args), ids, ct,
                        AgentDataTools.ToolArchiveDependencies(name, args, ids));
                }
                return new
                {
                    state = activity.State,
                    value
                };
            }
            if (activity.State == "Declined")
            {
                return new
                {
                    state = "Declined",
                    value = new
                    {
                        declined = true
                    }
                };
            }
            if (activity.State == "AwaitingApproval")
            {
                turn.State = "AwaitingApproval";
                await SaveAsync(turn, ct);
                return new
                {
                    state = "AwaitingApproval"
                };
            }
            if (activity.State == "Interrupted")
            {
                return new
                {
                    state = "Interrupted",
                    value = new
                    {
                        error = "Operation outcome unknown"
                    }
                };
            }
            activity.State = "Running";
            await SaveAsync(turn, ct);
            initial = turn;
            if (local && !body.ContainsKey("result"))
            {
                return new
                {
                    state = "Running"
                };
            }
        }
        JsonNode? result;
        var success = true;
        try
        {
            result = local ? body["result"] : write
                ? await data.ExecuteApprovedAsync(initial.OwnerId, Hash(id + ":" + callId), name, args, ct, initial.CreatedAtUtc)
                : await data.ReadAsync(initial.OwnerId, name, args, initial.CreatedAtUtc, ct, initial.Id);
            success = result is not JsonObject value || value["error"] is null;
        }
        catch (InfrastructureException error)
        {
            success = false;
            result = new JsonObject { ["error"] = error.Code ?? error.Message };
        }
        await using var finish = await LockAsync(ct);
        var (current, conversation) = await LeaseAsync(worker, id, attempt, token, ct);
        if (conversation.Deleted || current.CancelRequested)
        {
            throw Conflict();
        }
        if (!local)
        {
            var permissions = AgentDataTools.PermissionsFor(name, args);
            var sources = (result as JsonObject)?["sourceSessionIds"] as JsonArray;
            var ids = sources?.Select(s => s!.ToString()).Distinct().ToArray() ?? [];
            var rawIds = AgentDataTools.ToolArchiveDependencies(name, args, ids);
            await data.RecheckSourcesAsync(initial.OwnerId, permissions, ids, ct, rawIds);
            current.RawArchiveSessionIds = AgentDataTools.ArchiveDependencies(current.RawArchiveSessionIds, current.RequiredPermissions,
                current.SourceSessionIds).Union(rawIds).ToArray();
            current.RequiredPermissions = current.RequiredPermissions.Union(permissions).ToArray();
            current.SourceSessionIds = current.SourceSessionIds.Union(ids).ToArray();
            var update = Builders<AgentConversation>.Update.AddToSetEach(c => c.RequiredPermissions, permissions)
                .AddToSetEach(c => c.SourceSessionIds, ids)
                .Set(c => c.RawArchiveSessionIds, AgentDataTools.ArchiveDependencies(conversation.RawArchiveSessionIds,
                    conversation.RequiredPermissions, conversation.SourceSessionIds).Union(rawIds).ToArray());
            await Conversations.UpdateOneAsync(c => c.Id == conversation.Id, update, cancellationToken: ct);
        }
        await JsonFiles.WriteAsync(ReceiptPath(id, callId), result, ct);
        var entry = current.Activities.Single(a => a.Id == callId);
        entry.State = success ? "Completed" : "Failed";
        var json = result?.ToJsonString(JsonFiles.Options) ?? "null";
        if (json.Length > 8192)
        {
            var preview = new JsonObject { ["preview"] = json[..4096], ["truncated"] = true };
            if (name is "create_playback_link" or "read_evidence" && result is JsonObject receipt && receipt["url"] is JsonValue url)
            {
                preview["url"] = url.DeepClone();
            }
            json = preview.ToJsonString();
        }
        entry.Output = json;
        await SaveAsync(current, ct);
        return new
        {
            state = entry.State,
            value = result
        };
    }

    /// <summary>发布当前回合的不可变文件，按内容校验重试。</summary>
    public async Task<AgentArtifact> UploadAsync(string worker, string id, int attempt, string token, string name, Stream input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Contains('\\') || name.Contains('/') || name.Any(char.IsControl))
        {
            throw Invalid();
        }
        var type = AgentArtifact.MediaTypeFor(name) ?? throw Invalid();
        var (initial, chat) = await LeaseAsync(worker, id, attempt, token, ct);
        if (chat.Deleted || initial.State != "Running" || initial.Kind != "chat")
        {
            throw Conflict();
        }
        var root = Path.GetDirectoryName(BlobPath(chat.OwnerId, "pending"))!;
        Directory.CreateDirectory(root);
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            var signature = new byte[8];
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                var decoder = type == AgentArtifact.HTML_CONTENT_TYPE ? new UTF8Encoding(false, true).GetDecoder() : null;
                var chars = decoder is null ? [] : new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) > 0)
                {
                    if (size < 8)
                    {
                        Array.Copy(buffer, 0, signature, size, Math.Min(8 - size, count));
                    }
                    size += count;
                    if (size > AgentArtifact.MAX_FILE_BYTES)
                    {
                        throw Invalid();
                    }
                    decoder?.GetChars(buffer, 0, count, chars, 0, flush: false);
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), ct);
                }
                decoder?.GetChars([], 0, 0, chars, 0, flush: true);
            }
            if (type == "image/png" && !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            {
                throw Invalid();
            }
            var digest = Convert.ToHexStringLower(hash.GetHashAndReset());
            var entry = new AgentArtifact
            {
                Id = Hash(id + ":" + name + ":" + digest),
                OwnerId = chat.OwnerId,
                TurnId = id,
                ConversationId = chat.Id,
                Name = name,
                ContentType = type,
                Size = size,
                Sha256 = digest
            };
            await using var guard = await LockAsync(ct);
            var (turn, current) = await LeaseAsync(worker, id, attempt, token, ct);
            if (current.Deleted || turn.CancelRequested)
            {
                throw Conflict();
            }
            var destination = BlobPath(current.OwnerId, digest);
            if (!File.Exists(destination))
            {
                File.Move(temp, destination);
            }
            await Artifacts.ReplaceOneAsync(a => a.Id == entry.Id, entry, new ReplaceOptions { IsUpsert = true }, ct);
            return entry;
        }
        catch (DecoderFallbackException)
        {
            throw Invalid();
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>按当前账号权限打开工件。</summary>
    public async Task<(AgentArtifact Metadata, Stream Content)> OpenAsync(string owner, string id, string artifactId, CancellationToken ct)
    {
        await OwnedAsync(id, owner, ct);
        var file = await Artifacts.Find(a => a.Id == artifactId && a.ConversationId == id && a.OwnerId == owner).FirstOrDefaultAsync(ct) ?? throw Missing();
        return (file, File.OpenRead(BlobPath(owner, file.Sha256)));
    }

    /// <summary>撤销会话、清理独占回执和文件，并为离线节点登记清理。</summary>
    public async Task DeleteAsync(string owner, string id, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var chat = await Conversations.Find(c => c.OwnerId == owner && c.Id == id).FirstOrDefaultAsync(ct) ?? throw Missing();
        if (chat.CatalogCleaned)
        {
            return;
        }
        await Conversations.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update.Set(c => c.Deleted, true)
            .Set(c => c.WorkspaceCleaned, chat.WorkspaceCleaned || chat.WorkerId == null), cancellationToken: ct);
        await PurgeAsync(chat, ct);
    }

    private async Task PurgeAsync(AgentConversation chat, CancellationToken ct)
    {
        var id = chat.Id;
        var owner = chat.OwnerId;
        await Shares.DeleteManyAsync(s => s.ConversationId == id, ct);
        await SharedTurns.DeleteManyAsync(t => t.ConversationId == id, ct);
        var turns = await Turns.Find(t => t.ConversationId == id && t.Kind == "chat").Project(t => new { t.Id, t.CreatedAtUtc }).ToListAsync(ct);
        await data.ReleaseSnapshotsAsync(owner, id, turns.Select(turn => turn.CreatedAtUtc), ct);
        foreach (var turn in turns)
        {
            var dir = Path.GetDirectoryName(ReceiptPath(turn.Id, "receipt"))!;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        await Turns.DeleteManyAsync(t => t.ConversationId == id && t.Kind == "chat", ct);
        foreach (var file in await Artifacts.Find(a => a.ConversationId == id).ToListAsync(ct))
        {
            if (!await Artifacts.Find(a => a.Id != file.Id && a.OwnerId == owner && a.Sha256 == file.Sha256).AnyAsync(ct))
            {
                File.Delete(BlobPath(owner, file.Sha256));
            }
            await Artifacts.DeleteOneAsync(a => a.Id == file.Id, ct);
        }
        if (chat.WorkerId is not null && !chat.WorkspaceCleaned)
        {
            var cleanup = new AgentTurn { Id = Hash("cleanup:" + id), OwnerId = owner, ConversationId = id, Kind = "cleanup" };
            await Turns.UpdateOneAsync(t => t.Id == cleanup.Id, Builders<AgentTurn>.Update.SetOnInsert(t => t.OwnerId, owner)
                .SetOnInsert(t => t.ConversationId, id).SetOnInsert(t => t.Kind, "cleanup").SetOnInsert(t => t.State, "Queued")
                .SetOnInsert(t => t.CreatedAtUtc, DateTime.UtcNow), new UpdateOptions { IsUpsert = true }, ct);
        }
        await Conversations.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update
            .Set(c => c.CatalogCleaned, true).Set(c => c.Title, "").Set(c => c.SourceSessionIds, [])
            .Set(c => c.RequiredPermissions, []).Set(c => c.RawArchiveSessionIds, []).Set(c => c.SourceWorkspaceIds, []).Set(c => c.ForkKey, null), cancellationToken: ct);
    }
}
