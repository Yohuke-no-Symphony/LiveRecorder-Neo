using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class ManagedIdentityStore
{
    private readonly string path;
    private readonly IDataProtector protector;

    internal ManagedIdentityState State { get; private set; }

    private ManagedIdentityStore(string path, IDataProtector protector, ManagedIdentityState state)
    {
        this.path = path;
        this.protector = protector;
        State = state;
    }

    internal static async Task<ManagedIdentityStore> OpenAsync(AppPaths paths, IDataProtectionProvider provider, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(paths.DataDirectory, "standalone");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "identities.dat");
        StandaloneFiles.RejectLink(path);
        var protector = provider.CreateProtector("Yohuke.LiveRecorder.Standalone.Identities.v1");
        if (File.Exists(path))
        {
            var contents = protector.Unprotect(await File.ReadAllTextAsync(path, cancellationToken));
            var state = JsonSerializer.Deserialize<ManagedIdentityState>(contents)
                ?? throw new InvalidDataException("桌面身份文件无效，请恢复完整的数据目录。");
            if (string.IsNullOrWhiteSpace(state.Email) || string.IsNullOrWhiteSpace(state.Password) || state.Workers is null
                || StandaloneWorkers.Kinds.Keys.Where(kind => kind != "agent" || !state.Workers.ContainsKey("ai")).Any(kind => !state.Workers.TryGetValue(kind, out var worker)
                    || worker.Id == Guid.Empty || worker.Secret?.Length != 64))
            {
                throw new InvalidDataException("桌面身份文件不完整，请恢复完整的数据目录。");
            }
            if (!state.Workers.ContainsKey("agent") && state.Workers.TryGetValue("ai", out var legacy) &&
                legacy.Id != Guid.Empty && legacy.Secret?.Length == 64)
            {
                state.Workers.Add("agent", new(Guid.NewGuid(), NewSecret()));
                var upgraded = new ManagedIdentityStore(path, protector, state);
                await upgraded.SaveAsync(state, cancellationToken);
                return upgraded;
            }
            if (!state.Workers.TryGetValue("agent", out var agent) || agent.Id == Guid.Empty || agent.Secret?.Length != 64)
            {
                throw new InvalidDataException("桌面 Agent 身份无效，请恢复完整的数据目录。");
            }
            return new(path, protector, state);
        }
        if (File.Exists(paths.BootstrapFile))
        {
            throw new InvalidDataException("缺少此安装的桌面身份文件，请恢复完整的数据目录。");
        }
        var workers = StandaloneWorkers.Kinds.Keys.ToDictionary(kind => kind, _ => new ManagedWorkerIdentity(Guid.NewGuid(), NewSecret()));
        var created = new ManagedIdentityState("admin@standalone.invalid", null, NewSecret(), null, workers);
        var store = new ManagedIdentityStore(path, protector, created);
        await store.SaveAsync(created, cancellationToken);
        return store;
    }

    internal async Task SaveAsync(ManagedIdentityState state, CancellationToken cancellationToken)
    {
        var contents = protector.Protect(JsonSerializer.Serialize(state));
        await PrivateFiles.WriteAllTextAsync(path, contents, cancellationToken);
        State = state;
    }

    internal static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
