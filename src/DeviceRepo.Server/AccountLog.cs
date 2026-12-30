using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>Writes to the server's log who signed in and who changed which user, so that misuse can be seen afterwards. It never holds a password.</summary>
public sealed class AccountLog(ILogger<AccountLog> log, Accounts accounts, Repository repo)
{
    private readonly Dictionary<string, DateTimeOffset> _blocked = [];

    public void SignedIn(HttpContext http, string user, string computer) => log.LogInformation("{User} signed in from {Address} ({Computer}).", Clean(user), ApiEndpoints.Address(http), Clean(computer));
    public void Refused(HttpContext http, string user) => log.LogWarning("A sign-in as {User} from {Address} was refused.", Known(user), ApiEndpoints.Address(http));

    /// <summary>Once per name and address in a quarter of an hour, or someone could fill the log.</summary>
    public void Blocked(HttpContext http, string user)
    {
        var (who, address, now) = (Known(user), ApiEndpoints.Address(http), DateTimeOffset.UtcNow);
        lock (_blocked)
        {
            foreach (var key in _blocked.Where(b => now - b.Value > TimeSpan.FromMinutes(15)).Select(b => b.Key).ToList()) _blocked.Remove(key);
            if (!_blocked.TryAdd(who + "|" + address, now)) return;
        }
        log.LogWarning("Sign-ins as {User} from {Address} are blocked for now, after too many wrong passwords.", who, address);
    }

    public void OwnPassword(HttpContext http) => log.LogInformation("{User} changed their own password from {Address}.", Clean(http.User().UserName), ApiEndpoints.Address(http));
    public void WrongOwnPassword(HttpContext http) => log.LogWarning("{User} gave a wrong current password from {Address} while changing it.", Clean(http.User().UserName), ApiEndpoints.Address(http));

    public void SignedUp(HttpContext http, string user, string how)
    {
        log.LogInformation("{User} signed up with {How} from {Address}.", Clean(user), how, ApiEndpoints.Address(http));
        repo.Audit(user, "changed a user", $"{Clean(user)} signed up with {how}");
    }
    /// <summary>Without the name, because nothing about the person may stay if they are declined.</summary>
    public void Waits(HttpContext http, string how) => log.LogInformation("Someone signed up with {How} from {Address} and waits for approval.", how, ApiEndpoints.Address(http));
    public void Approved(HttpContext http, string user) => Write(http, user, "approved after signing up");
    public void Declined(HttpContext http) => Write(http, "Someone who signed up", "declined");
    public void Reset(HttpContext http, string user) => log.LogInformation("{User} chose a new password with a mailed link from {Address}.", Clean(user), ApiEndpoints.Address(http));

    public void Added(HttpContext http, NewUser user) => Write(http, user.UserName, user.IsAdmin ? "added as an administrator" : "added");
    public void HandedOver(HttpContext http, string user, int projects) => log.LogInformation("{Administrator} took over {Count} projects of an earlier user called {User}.", Clean(http.User().UserName), projects, Clean(user));
    public void Removed(HttpContext http, string user) => Write(http, user, "removed");
    public void Changed(HttpContext http, string user, UserChange change)
    {
        if (change.IsAdmin is { } admin) Write(http, user, admin ? "made an administrator" : "made an ordinary user");
        if (change.Disabled is { } disabled) Write(http, user, disabled ? "blocked" : "allowed in again");
        if (change.Password is not null) Write(http, user, "given a new password");
    }

    /// <summary>Also into the audit trail, because the log is lost when the container is replaced.</summary>
    private void Write(HttpContext http, string? user, string what)
    {
        log.LogInformation("{User} was {What} by {Administrator} from {Address}.", Clean(user), what, Clean(http.User().UserName), ApiEndpoints.Address(http));
        repo.Audit(http.User().UserName, "changed a user", $"{Clean(user)} was {what}");
    }

    /// <summary>People type a password into the wrong field at times, so a name that does not exist is not written down.</summary>
    private string Known(string user) => accounts.Exists(user) ? Clean(user) : "an unknown name";

    /// <summary>Names come from outside, and must not add lines of their own.</summary>
    private static string Clean(string? text) => new([.. (text ?? "").Trim().Where(c => !char.IsControl(c)).Take(100)]);
}
