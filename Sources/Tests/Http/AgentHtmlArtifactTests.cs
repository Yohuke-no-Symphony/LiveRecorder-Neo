using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Agent;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentHtmlArtifactTests
{
    private const string MARKER = "<!-- agent:echarts -->";
    private const string SIMPLE_REPORT = "<p>📈 互动概况</p>";

    [Fact]
    public async Task EmbedsLicensedLibraryOnlyOnRequestAndMeasuresFinalBytes()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "report.html");
        try
        {
            async Task<byte[]> Publish(byte[] source)
            {
                await File.WriteAllBytesAsync(path, source);
                await using var file = File.OpenRead(path);
                return await AgentHtmlReport.PrepareAsync(file, default);
            }
            var plain = Encoding.UTF8.GetBytes(SIMPLE_REPORT);
            Assert.Equal(plain, await Publish(plain));
            var utf8Error = await Assert.ThrowsAsync<InvalidDataException>(() => Publish([0xc3]));
            Assert.Contains("UTF-8", utf8Error.Message);

            var source = Encoding.UTF8.GetBytes(MARKER + SIMPLE_REPORT + MARKER);
            var report = await Publish(source);
            var html = Encoding.UTF8.GetString(report);
            Assert.DoesNotContain(MARKER, html);
            Assert.Contains("The Apache Software Foundation", html);
            Assert.Contains("BSD 3-Clause", html);
            Assert.Contains("echarts", html);
            Assert.EndsWith(SIMPLE_REPORT, html);
            Assert.Equal(html.IndexOf("<script>", StringComparison.Ordinal), html.LastIndexOf("<script>", StringComparison.Ordinal));
            Assert.Equal(report, await Publish(source));

            var exact = new byte[AgentArtifact.MAX_FILE_BYTES - report.Length + source.Length];
            Array.Fill(exact, (byte)' ');
            source.CopyTo(exact, 0);
            Assert.Equal(AgentArtifact.MAX_FILE_BYTES, (await Publish(exact)).Length);
            var tooLarge = await Assert.ThrowsAsync<InvalidDataException>(() => Publish([.. exact, (byte)' ']));
            Assert.Contains("split", tooLarge.Message);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [MongoHttpFact]
    public async Task CoordinatorValidatesFinalUtf8AndServesOwnedHtmlAsAnAttachment()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var created = await site.Admin.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { title = "Report" });
        var chatId = (await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString();
        using var registration = await site.Admin.SendAsync(HttpMethod.Post, "/api/transcoding/workers", new { name = "reports", kind = "Agent" });
        var credentials = (await registration.Content.ReadFromJsonAsync<JsonObject>())!;
        var workerId = credentials["worker"]!["id"]!.ToString();
        var chats = site.Context.Collection<AgentConversation>("agent_conversations");
        var chat = await chats.Find(c => c.Id == chatId).SingleAsync();
        await chats.UpdateOneAsync(c => c.Id == chatId, Builders<AgentConversation>.Update.Set(c => c.WorkerId, workerId));
        var turn = new AgentTurn
        {
            ConversationId = chatId, OwnerId = chat.OwnerId, State = "Running", Attempt = 1,
            LeaseUntilUtc = DateTime.UtcNow.AddMinutes(5), LeaseHash = Convert.ToHexStringLower(SHA256.HashData("lease"u8))
        };
        await site.Context.Collection<AgentTurn>("agent_turns").InsertOneAsync(turn);
        using var job = new HttpClient { BaseAddress = new Uri(site.Address, $"/api/agent-worker/jobs/{turn.Id}/") };
        job.DefaultRequestHeaders.Add("X-Worker-Id", workerId);
        job.DefaultRequestHeaders.Add("X-Worker-Secret", credentials["secret"]!.ToString());
        job.DefaultRequestHeaders.Add("X-Worker-Attempt", "1");
        job.DefaultRequestHeaders.Add("X-Worker-Lease", "lease");
        async Task<HttpResponseMessage> Publish(byte[] source)
        {
            using var content = new ByteArrayContent(source);
            return await job.PostAsync("artifacts?name=report.HTML", content);
        }

        var exact = new byte[AgentArtifact.MAX_FILE_BYTES];
        Array.Fill(exact, (byte)' ');
        Encoding.UTF8.GetBytes(SIMPLE_REPORT).CopyTo(exact, 65532);
        using var first = await Publish(exact);
        first.EnsureSuccessStatusCode();
        var id = (await first.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString();
        using var second = await Publish(exact);
        Assert.Equal(id, (await second.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString());
        using var direct = await site.Admin.Client.GetAsync($"/api/agent/conversations/{chatId}/artifacts/{id}");
        Assert.Equal("attachment", direct.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("text/html", direct.Content.Headers.ContentType?.MediaType);
        Assert.Equal(exact, await direct.Content.ReadAsByteArrayAsync());

        using var invalid = await Publish([0x3c, 0xe4, 0xba]);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var excess = await Publish([..exact, (byte)' ']);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, excess.StatusCode);
        var files = site.Context.Collection<AgentArtifact>("agent_artifacts");
        Assert.Equal(1, await files.CountDocumentsAsync(a => a.TurnId == turn.Id));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(exact)), (await files.Find(a => a.Id == id).SingleAsync()).Sha256);
    }
}
