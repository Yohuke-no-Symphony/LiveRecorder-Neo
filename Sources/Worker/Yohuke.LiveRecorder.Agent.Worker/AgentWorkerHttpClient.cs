using System.Globalization;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Agent.Worker;

internal sealed class AgentWorkerHttpClient(Uri scope, WorkerConnectionOptions options, JsonObject? assignment) : DelegatingHandler
{
    internal static readonly TimeSpan CONTROL_TIMEOUT = TimeSpan.FromSeconds(35);

    internal static HttpClient Create(WorkerConnectionOptions options, JsonObject? assignment = null)
    {
        var baseAddress = new Uri(options.ApiBaseUrl.TrimEnd('/') + "/api/agent-worker/");
        if (assignment is not null)
        {
            var id = AgentWorkerWorkspace.Segment(assignment["jobId"]?.GetValue<string>());
            baseAddress = new(baseAddress, $"jobs/{id}/");
        }
        var handler = new AgentWorkerHttpClient(baseAddress, options, assignment)
        {
            InnerHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
                SslOptions = { RemoteCertificateValidationCallback = (_, cert, _, errors) => WorkerCertificatePolicy.Validate(options, cert, errors, true) }
            }
        };
        return new(handler) { BaseAddress = baseAddress, Timeout = assignment is null ? CONTROL_TIMEOUT : Timeout.InfiniteTimeSpan };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri || !scope.IsBaseOf(uri) || uri.UserInfo.Length > 0 ||
            uri.AbsolutePath.Contains('%', StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The Agent transport can only reach its assigned server endpoint.");
        }
        request.Headers.Add("X-Worker-Id", options.WorkerId);
        request.Headers.Add(AgentExecutionProtocol.VERSION_HEADER, AgentExecutionProtocol.FROZEN_PROMPTS_VERSION.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Worker-Secret", options.Secret);
        if (assignment is not null)
        {
            request.Headers.Add("X-Worker-Attempt", assignment["attempt"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture));
            request.Headers.Add("X-Worker-Lease", assignment["lease"]!.GetValue<string>());
        }
        return base.SendAsync(request, cancellationToken);
    }
}
