using Xunit;
using Yohuke.LiveRecorder.Transcoding.Worker.CommandLine;

namespace Yohuke.LiveRecorder.Agent.Worker.Tests;

public sealed class AgentServiceCommandLineTests
{
    [Fact]
    public void InstallDefaultsToTheCurrentAccount()
    {
        var command = WorkerCommandLine.Parse(["install"], agent: true);

        Assert.Equal(WorkerCommand.Install, command.Command);
        Assert.False(command.UseVirtualAccount);
    }

    [Fact]
    public void InstallCanSelectTheVirtualAccountWithAnExplicitConfiguration()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), "agent settings.json");
        var command = WorkerCommandLine.Parse(["install", "--virtual-account", "--config", configurationPath], agent: true);

        Assert.Equal(WorkerCommand.Install, command.Command);
        Assert.True(command.UseVirtualAccount);
        Assert.Equal(configurationPath, command.ConfigurationPath);
    }

    [Fact]
    public void VirtualAccountOptionIsLimitedToAgentInstallation()
    {
        Assert.Throws<ArgumentException>(() => WorkerCommandLine.Parse(["start", "--virtual-account"], agent: true));
        Assert.Throws<ArgumentException>(() => WorkerCommandLine.Parse(["install", "--virtual-account"]));
        Assert.Throws<ArgumentException>(() =>
            WorkerCommandLine.Parse(["install", "--virtual-account", "--virtual-account"], agent: true));
    }
}
