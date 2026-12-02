using Xunit;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentIdentityScaleFactAttribute : FactAttribute
{
    public AgentIdentityScaleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("LIVE_RECORDER_MENTION_BENCHMARK") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIVE_RECORDER_TEST_MONGO")))
        {
            Skip = "Set LIVE_RECORDER_MENTION_BENCHMARK=1 and LIVE_RECORDER_TEST_MONGO to run the 100000 identity benchmark.";
        }
    }
}
