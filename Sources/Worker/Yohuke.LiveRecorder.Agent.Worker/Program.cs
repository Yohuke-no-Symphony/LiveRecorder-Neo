using System.Globalization;
using System.Reflection;
using Yohuke.LiveRecorder.Agent.Worker.Hosting;
using Yohuke.LiveRecorder.Transcoding.Worker.CommandLine;
using Yohuke.LiveRecorder.Transcoding.Worker.Hosting;
using Yohuke.LiveRecorder.Transcoding.Worker.Services;

namespace Yohuke.LiveRecorder.Agent.Worker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var command = WorkerCommandLine.Parse(args, agent: true);
            if (command.Command == WorkerCommand.Help)
            {
                WorkerCommandHelp.Write(command.HelpCommand, "ylr-agent-worker", "Agent worker", "Agent");
                return 0;
            }
            if (command.Command == WorkerCommand.Version)
            {
                var assembly = typeof(Program).Assembly;
                Console.WriteLine(assembly.GetName().Name + " " + (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString() ?? "unknown"));
                return 0;
            }

            using var lifetime = new WorkerConsoleLifetime();
            try
            {
                switch (command.Command)
                {
                    case WorkerCommand.Register:
                        await AgentApplication.RegisterAsync(command.ConfigurationPath, lifetime.Token);
                        break;
                    case WorkerCommand.Config:
                        await AgentApplication.ConfigureAsync(command.ConfigurationPath, lifetime.Token, command.PythonWorkDirectory);
                        break;
                    case WorkerCommand.Run:
                        await WorkerServiceRunner.RunAsync(command.ConfigurationPath, WorkerServiceIdentity.Agent, AgentApplication.RunAsync, lifetime.Token);
                        break;
                    case WorkerCommand.Status:
                    case WorkerCommand.Log:
                        return await WorkerServiceInspection.ExecuteAsync(command.Command, WorkerServiceIdentity.Agent, lifetime.Token);
                    default:
                        await WorkerServices.ExecuteAsync(command.Command, command.ConfigurationPath, WorkerServiceIdentity.Agent,
                            lifetime.Token, command.UseVirtualAccount);
                        break;
                }
                return 0;
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested)
            {
                return 0;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Agent worker command failed: " + error.Message);
            return 1;
        }
    }
}
