using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Auth;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class StandaloneAdministrator(IServiceProvider services, ManagedIdentityStore identities)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly IIdentityService identity = services.GetRequiredService<IIdentityService>();
    private readonly IPasswordHasher<UserAccount> hasher = services.GetRequiredService<IPasswordHasher<UserAccount>>();
    private IMongoCollection<UserAccount> Users => services.GetRequiredService<IMongoContext>().Collection<UserAccount>("users");

    internal async Task BindAsync(CancellationToken cancellationToken)
    {
        var state = identities.State;
        if (state.AdminId is null)
        {
            var admin = await identity.AuthenticateAsync(new(state.Email, state.Password), cancellationToken);
            if (admin.Role != "Admin")
            {
                throw new InvalidDataException("此安装的桌面用户缺少管理员权限。");
            }
            await identities.SaveAsync(state with { AdminId = admin.Id }, cancellationToken);
        }
    }

    internal async Task<string> GetSessionAsync(CancellationToken cancellationToken)
    {
        var user = await identity.GetUserAsync(identities.State.AdminId!, cancellationToken);
        if (user is not { Role: "Admin", Status: "Active" })
        {
            throw new InvalidOperationException("桌面管理员已被停用或不再具有管理员权限。");
        }
        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now + options.ExpireTimeSpan };
        return options.TicketDataFormat.Protect(new AuthenticationTicket(UserPrincipalFactory.Create(user), properties, scheme));
    }

    internal async Task<StandaloneAdmin> GetAsync(bool reveal, bool reset, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var state = identities.State;
            var user = await Users.Find(user => user.Id == state.AdminId && user.Role == "Admin" && user.Status == "Active")
                .FirstOrDefaultAsync(cancellationToken) ?? throw new InvalidOperationException("桌面管理员已被停用或不再具有管理员权限。");
            if (state.PendingPassword is { } pending)
            {
                var savedPassword = Matches(user, pending) ? pending : state.Password;
                state = state with { Password = savedPassword, PendingPassword = null };
                await identities.SaveAsync(state, cancellationToken);
            }
            if (reset)
            {
                var password = ManagedIdentityStore.NewSecret();
                await identities.SaveAsync(state with { PendingPassword = password }, cancellationToken);
                if (Matches(user, state.Password))
                {
                    await services.GetRequiredService<IAccountSettingsService>().ChangePasswordAsync(user.Id, user.SessionVersion,
                        new(state.Password, password), cancellationToken);
                }
                else
                {
                    await RecoverChangedPasswordAsync(user, password, cancellationToken);
                }
                await identities.SaveAsync(state with { Password = password, PendingPassword = null }, cancellationToken);
                return new(user.Email, reveal ? password : null, false);
            }
            var changed = !Matches(user, state.Password);
            return new(user.Email, reveal && !changed ? state.Password : null, changed);
        }
        finally
        {
            gate.Release();
        }
    }

    private bool Matches(UserAccount user, string password) =>
        hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    private async Task RecoverChangedPasswordAsync(UserAccount user, string password, CancellationToken cancellationToken)
    {
        var updated = await Users.FindOneAndUpdateAsync(value => value.Id == user.Id && value.PasswordHash == user.PasswordHash
                && value.SessionVersion == user.SessionVersion && value.Status == "Active" && value.Role == "Admin",
            Builders<UserAccount>.Update.Set(value => value.PasswordHash, hasher.HashPassword(user, password))
                .Set(value => value.UpdatedAtUtc, DateTime.UtcNow).Unset(value => value.PendingEmailChange).Inc(value => value.SessionVersion, 1),
            new FindOneAndUpdateOptions<UserAccount> { ReturnDocument = ReturnDocument.After }, cancellationToken)
            ?? throw new InvalidOperationException("账号已在其他会话中更改，请重试。");
        services.GetRequiredService<IUserSessionRevoker>().Revoke(updated.Id, updated.SessionVersion);
    }
}
