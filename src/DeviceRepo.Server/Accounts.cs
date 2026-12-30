using System.Security.Cryptography;
using System.Text;
using DeviceRepo.Core;
using Microsoft.Data.Sqlite;

namespace DeviceRepo.Server;

public sealed record Account(string UserName, bool IsAdmin, DateTimeOffset CreatedAt, DateTimeOffset? LastSeen, bool Disabled)
{
    /// <summary>For the list of users: the email address, or the service that someone signs in with. Null if an administrator made the account.</summary>
    public string? SignedUpWith { get; init; }
}
/// <summary>What someone has begun and has to finish with a token. <paramref name="Kind"/> is <see cref="Mail"/>, <see cref="Reset"/> or the ID of a service.</summary>
public sealed record Pending(string Kind, string? Email = null, string? Subject = null, string? User = null)
{
    public const string Mail = "mail", Reset = "reset";
    public static readonly TimeSpan ExternalLifetime = TimeSpan.FromMinutes(30);
    public static TimeSpan Lifetime(string kind) => kind switch { Mail => TimeSpan.FromHours(24), Reset => TimeSpan.FromHours(1), _ => ExternalLifetime };
}
/// <summary>Someone who signed up and may not sign in before an administrator has approved it.</summary>
public sealed record WaitingSignUp(string Id, string UserName, string SignedUpWith, string About, DateTimeOffset CreatedAt);
public sealed record SignedInComputer(string Id, string Name, bool IsBrowser, DateTimeOffset CreatedAt, DateTimeOffset LastSeen);

/// <summary>People who may use the server, and their sign-ins. Kept apart from the device library, so it is never synced.</summary>
public sealed class Accounts
{
    private const int Iterations = 600_000;
    private const int MinPassword = 10;
    private static readonly TimeSpan BrowserLifetime = TimeSpan.FromDays(14), AppLifetime = TimeSpan.FromDays(180);
    /// <summary>A sign-in ends after this time even if it is used every day.</summary>
    private static readonly TimeSpan LongestInBrowser = TimeSpan.FromDays(30), LongestInApp = TimeSpan.FromDays(365);
    private static readonly string Decoy = HashPassword("decoy password");
    private readonly string _connection;

    public Accounts(string file)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = file, DefaultTimeout = 30 }.ToString();
        Run("PRAGMA journal_mode = WAL");
        Run("""
            CREATE TABLE IF NOT EXISTS users (name TEXT PRIMARY KEY COLLATE NOCASE, password TEXT NOT NULL, is_admin INTEGER NOT NULL,
                disabled INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions (hash TEXT PRIMARY KEY, id TEXT NOT NULL, user TEXT NOT NULL COLLATE NOCASE REFERENCES users(name) ON DELETE CASCADE,
                computer TEXT NOT NULL, is_browser INTEGER NOT NULL, created_at TEXT NOT NULL, last_seen TEXT NOT NULL);
            -- Where people have signed in, so that the wrong passwords of others at the same address do not keep them out.
            CREATE TABLE IF NOT EXISTS known_addresses (user TEXT NOT NULL COLLATE NOCASE REFERENCES users(name) ON DELETE CASCADE, address TEXT NOT NULL,
                last_seen TEXT NOT NULL, PRIMARY KEY (user, address));
            -- For people who made their own account: the confirmed address, or the number of their account at another service.
            CREATE TABLE IF NOT EXISTS emails (user TEXT PRIMARY KEY COLLATE NOCASE REFERENCES users(name) ON DELETE CASCADE, email TEXT NOT NULL UNIQUE COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS identities (provider TEXT NOT NULL, subject TEXT NOT NULL, user TEXT NOT NULL COLLATE NOCASE REFERENCES users(name) ON DELETE CASCADE, PRIMARY KEY (provider, subject));
            CREATE TABLE IF NOT EXISTS pending (hash TEXT PRIMARY KEY, kind TEXT NOT NULL, email TEXT COLLATE NOCASE, subject TEXT, user TEXT COLLATE NOCASE, created_at TEXT NOT NULL);
            -- Names of removed users, which nobody can choose for themselves.
            CREATE TABLE IF NOT EXISTS former_names (name TEXT PRIMARY KEY COLLATE NOCASE);
            -- Those who wait for an administrator. Apart from the users, so that nothing here can take one of them for a user.
            CREATE TABLE IF NOT EXISTS waiting (id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, password TEXT NOT NULL, kind TEXT NOT NULL, email TEXT UNIQUE COLLATE NOCASE, subject TEXT,
                about TEXT NOT NULL, created_at TEXT NOT NULL, UNIQUE (kind, subject));
            """);
    }

    public bool Any => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM users")) > 0;

    public List<Account> List() => Read("SELECT name, is_admin, created_at, (SELECT MAX(last_seen) FROM sessions WHERE user = name), disabled, (SELECT email FROM emails WHERE user = name), (SELECT provider FROM identities WHERE user = name) FROM users ORDER BY name",
        r => new Account(r.GetString(0), r.GetBoolean(1), r.GetDateTimeOffset(2), r.IsDBNull(3) ? null : r.GetDateTimeOffset(3), r.GetBoolean(4)) { SignedUpWith = r.IsDBNull(5) ? r.IsDBNull(6) ? null : Provider.NameOf(r.GetString(6)) : r.GetString(5) });

    public void Add(string? name, string? password, bool isAdmin)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > 60 || name.Any(char.IsControl)) throw new DeviceRepoException("Enter a user name of up to 60 characters.");
        CheckPassword(password);
        if (Scalar("SELECT 1 FROM users WHERE name = $n", ("$n", name)) is not null) throw new DeviceRepoException($"There is already a user called {name}.");
        if (Scalar("SELECT 1 FROM waiting WHERE name = $n", ("$n", name)) is not null) throw new DeviceRepoException($"Someone called {name} waits for approval. Approve or decline that first.");
        Run("INSERT INTO users (name, password, is_admin, created_at) VALUES ($n, $p, $a, $c)", ("$n", name), ("$p", HashPassword(password!)), ("$a", isAdmin), ("$c", Now()));
    }

    /// <summary>Changes a user. A new password or a disabled account ends all of the user's sign-ins.</summary>
    public void Change(string name, bool? isAdmin, bool? disabled, string? password)
    {
        if (Scalar("SELECT 1 FROM users WHERE name = $n", ("$n", name)) is null) throw new NotFoundException("That user does not exist.");
        if (password is not null) CheckPassword(password);
        InTransaction((db, tx) =>
        {
            if (isAdmin is not null) Exec(db, tx, "UPDATE users SET is_admin = $v WHERE name = $n", ("$v", isAdmin), ("$n", name));
            if (disabled is not null) Exec(db, tx, "UPDATE users SET disabled = $v WHERE name = $n", ("$v", disabled), ("$n", name));
            if (password is not null) Exec(db, tx, "UPDATE users SET password = $v WHERE name = $n", ("$v", HashPassword(password)), ("$n", name));
            RequireAdmin(db, tx);
            if (password is not null || disabled == true) Exec(db, tx, "DELETE FROM sessions WHERE user = $n", ("$n", name));
        });
    }

    public void Remove(string name) => InTransaction((db, tx) =>
    {
        Exec(db, tx, "DELETE FROM sessions WHERE user = $n", ("$n", name));
        Exec(db, tx, "DELETE FROM known_addresses WHERE user = $n", ("$n", name));
        foreach (var table in new[] { "emails", "identities", "pending" }) Exec(db, tx, $"DELETE FROM {table} WHERE user = $n", ("$n", name));
        Exec(db, tx, "INSERT OR IGNORE INTO former_names SELECT name FROM users WHERE name = $n", ("$n", name));
        Exec(db, tx, "DELETE FROM users WHERE name = $n", ("$n", name));
        RequireAdmin(db, tx);
    });

    // ---------------------------------------------------------------- accounts that people make themselves

    public Account? WithEmail(string email) => Who("SELECT u.name, u.is_admin, u.created_at, u.disabled FROM emails e JOIN users u ON u.name = e.user WHERE e.email = $a", ("$a", email));
    public Account? WithIdentity(string provider, string subject) => Who("SELECT u.name, u.is_admin, u.created_at, u.disabled FROM identities i JOIN users u ON u.name = i.user WHERE i.provider = $p AND i.subject = $s", ("$p", provider), ("$s", subject));
    private Account? Who(string sql, params (string, object?)[] args) => Read(sql, r => new Account(r.GetString(0), r.GetBoolean(1), r.GetDateTimeOffset(2), null, r.GetBoolean(3)), args).FirstOrDefault();

    /// <summary>Whoever signs in with another service has none.</summary>
    public bool HasPassword(string name) => Scalar("SELECT password FROM users WHERE name = $n", ("$n", name)) is string { Length: > 0 };

    /// <summary>Remembers what someone has begun, and returns the token to finish it. Only its hash is kept.</summary>
    public string Begin(Pending what)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        InTransaction((db, tx) =>
        {
            Exec(db, tx, "DELETE FROM pending WHERE created_at < $o", ("$o", Date(DateTimeOffset.UtcNow - TimeSpan.FromHours(24))));
            Exec(db, tx, "INSERT INTO pending VALUES ($h, $k, $e, $s, $u, $n)", ("$h", HashToken(token)), ("$k", what.Kind), ("$e", what.Email), ("$s", what.Subject), ("$u", what.User), ("$n", Now()));
        });
        return token;
    }

    private Pending Begun(string token, bool reset) =>
        Read("SELECT kind, email, subject, user, created_at FROM pending WHERE hash = $h", r => (What: new Pending(r.GetString(0), Text(r, 1), Text(r, 2), Text(r, 3)), At: r.GetDateTimeOffset(4)), ("$h", HashToken(token)))
            .Where(p => p.What.Kind == Pending.Reset == reset && DateTimeOffset.UtcNow - p.At < Pending.Lifetime(p.What.Kind)).Select(p => p.What).FirstOrDefault()
        ?? throw new DeviceRepoException(reset ? "This link is no longer valid. Ask for a new one." : "This sign-up is no longer valid. Start again.");

    /// <summary>Makes the account that someone began with a confirmed address or another service. It is never an administrator.</summary>
    /// <param name="about">Who the person is, if an administrator has to approve the account first.</param>
    /// <returns>The account, or null if it waits for approval, and the kind of the sign-up.</returns>
    public (Account? Account, string Kind) Join(string token, string name, string? password, string? about = null)
    {
        var what = Begun(token, reset: false);
        if (what.Kind == Pending.Mail) CheckPassword(password);
        // Without a password nobody can sign in with one, because an empty text never matches.
        var hash = what.Kind == Pending.Mail ? HashPassword(password!) : "";
        InTransaction((db, tx) =>
        {
            if (Exec(db, tx, "DELETE FROM pending WHERE hash = $h", ("$h", HashToken(token))) == 0) throw new DeviceRepoException("This sign-up is no longer valid. Start again.");
            using (var taken = Command(db, tx, "SELECT 1 FROM users WHERE name = $n UNION SELECT 1 FROM former_names WHERE name = $n UNION SELECT 1 FROM waiting WHERE name = $n", ("$n", name)))
                if (taken.ExecuteScalar() is not null) throw new DeviceRepoException($"The name {name} is taken. Choose another one.");
            using (var known = Command(db, tx, "SELECT 1 FROM emails WHERE email = $e UNION SELECT 1 FROM identities WHERE provider = $k AND subject = $s", ("$e", what.Email), ("$k", what.Kind), ("$s", what.Subject)))
                if (known.ExecuteScalar() is not null) throw new DeviceRepoException("You already have an account. Sign in with it.");
            using (var waits = Command(db, tx, "SELECT 1 FROM waiting WHERE email = $e OR kind = $k AND subject = $s", ("$e", what.Email), ("$k", what.Kind), ("$s", what.Subject)))
                if (waits.ExecuteScalar() is not null) throw new DeviceRepoException("You already signed up. An administrator has to approve it before you can sign in.");
            if (what.Kind == Pending.Mail) Exec(db, tx, "DELETE FROM pending WHERE email = $e", ("$e", what.Email));
            if (about is null) { Create(db, tx, name, hash, what.Kind, what.Email, what.Subject); return; }
            using (var all = Command(db, tx, "SELECT COUNT(*) FROM waiting"))
                if (Convert.ToInt32(all.ExecuteScalar()) >= MostWaiting) throw new DeviceRepoException("Too many people wait for approval at the moment. Try again later.");
            Exec(db, tx, "INSERT INTO waiting VALUES ($i, $n, $p, $k, $e, $s, $a, $c)", ("$i", Guid.NewGuid().ToString("N")), ("$n", name), ("$p", hash), ("$k", what.Kind), ("$e", what.Email), ("$s", what.Subject), ("$a", about), ("$c", Now()));
        });
        return (about is null ? new Account(name, false, DateTimeOffset.UtcNow, null, false) : null, what.Kind);
    }

    private static void Create(SqliteConnection db, SqliteTransaction tx, string name, string hash, string kind, string? email, string? subject)
    {
        Exec(db, tx, "INSERT INTO users (name, password, is_admin, created_at) VALUES ($n, $p, 0, $c)", ("$n", name), ("$p", hash), ("$c", Now()));
        if (kind == Pending.Mail) Exec(db, tx, "INSERT INTO emails VALUES ($n, $e)", ("$n", name), ("$e", email));
        else Exec(db, tx, "INSERT INTO identities VALUES ($k, $s, $n)", ("$k", kind), ("$s", subject), ("$n", name));
    }

    // ---------------------------------------------------------------- waiting for approval

    /// <summary>Strangers can find the page, so the list must not grow without end.</summary>
    public const int MostWaiting = 100;
    /// <summary>After this time without a decision, a sign-up is deleted.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromDays(30);

    public List<WaitingSignUp> Waiting() => Read("SELECT id, name, kind, email, about, created_at FROM waiting WHERE created_at >= $o ORDER BY created_at",
        r => new WaitingSignUp(r.GetString(0), r.GetString(1), Text(r, 3) ?? Provider.NameOf(r.GetString(2)), r.GetString(4), r.GetDateTimeOffset(5)), ("$o", Date(DateTimeOffset.UtcNow - LongestWait)));
    public int CountWaiting() => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM waiting WHERE created_at >= $o", ("$o", Date(DateTimeOffset.UtcNow - LongestWait))));

    public bool WaitsWithEmail(string email) => Scalar("SELECT 1 FROM waiting WHERE email = $e", ("$e", email)) is not null;
    public bool WaitsWithIdentity(string provider, string subject) => Scalar("SELECT 1 FROM waiting WHERE kind = $k AND subject = $s", ("$k", provider), ("$s", subject)) is not null;

    /// <summary>Makes the account. What the person wrote about themselves is not needed any more, so it goes.</summary>
    /// <param name="before">Runs with the name before anyone can sign in with it.</param>
    /// <returns>The name, and the email address if there is one.</returns>
    public (string Name, string? Email) Approve(string id, Action<string> before)
    {
        (string, string?) done = default;
        InTransaction((db, tx) =>
        {
            string name, hash, kind; string? email, subject;
            using (var c = Command(db, tx, "SELECT name, password, kind, email, subject FROM waiting WHERE id = $i AND created_at >= $o", ("$i", id), ("$o", Date(DateTimeOffset.UtcNow - LongestWait))))
            using (var r = c.ExecuteReader())
            {
                if (!r.Read()) throw NotWaiting();
                (name, hash, kind, email, subject) = (r.GetString(0), r.GetString(1), r.GetString(2), Text(r, 3), Text(r, 4));
            }
            before(name);
            Exec(db, tx, "DELETE FROM waiting WHERE id = $i", ("$i", id));
            Create(db, tx, name, hash, kind, email, subject);
            done = (name, email);
        });
        return done;
    }

    /// <summary>Deletes all that is known about the person, so that they can also sign up again.</summary>
    public void Decline(string id) => InTransaction((db, tx) => { if (Exec(db, tx, "DELETE FROM waiting WHERE id = $i", ("$i", id)) == 0) throw NotWaiting(); });

    private static NotFoundException NotWaiting() => new("This sign-up does not wait any more. Someone else may have decided on it.");

    /// <summary>Removes the addresses of those who never finished signing up, those that nobody decided on, and old sign-ins.</summary>
    public void RemoveExpired(DateTimeOffset now)
    {
        RemoveOldSignIns(now); RemoveOldAddresses(now);
        InTransaction((db, tx) =>
        {
            foreach (var kind in Read("SELECT DISTINCT kind FROM pending", r => r.GetString(0)))
                Exec(db, tx, "DELETE FROM pending WHERE kind = $k AND created_at < $o", ("$k", kind), ("$o", Date(now - Pending.Lifetime(kind))));
            Exec(db, tx, "DELETE FROM waiting WHERE created_at < $o", ("$o", Date(now - LongestWait)));
        });
    }

    /// <summary>Sets the password of whoever got the link. It ends all sign-ins, and does not lift a block.</summary>
    /// <returns>The name of the user.</returns>
    public string ResetPassword(string token, string? password)
    {
        var name = Begun(token, reset: true).User!;
        CheckPassword(password);
        var hash = HashPassword(password!);
        InTransaction((db, tx) =>
        {
            if (Exec(db, tx, "DELETE FROM pending WHERE hash = $h", ("$h", HashToken(token))) == 0) throw new DeviceRepoException("This link is no longer valid. Ask for a new one.");
            Exec(db, tx, "DELETE FROM pending WHERE user = $n", ("$n", name));
            Exec(db, tx, "UPDATE users SET password = $p WHERE name = $n", ("$p", hash), ("$n", name));
            Exec(db, tx, "DELETE FROM sessions WHERE user = $n", ("$n", name));
        });
        return name;
    }

    private static string? Text(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);

    public void ChangeOwnPassword(string name, string? current, string? next)
    {
        if (Check(name, current ?? "") is null) throw new WrongPasswordException();
        Change(name, null, null, next ?? "");
    }

    /// <summary>Returns the account if the password is right. Takes as long for unknown names, so names cannot be guessed.</summary>
    public Account? Check(string name, string password) => Check(name, password, out _);

    /// <param name="waits">Whether the password is right, but an administrator has not approved the account yet.</param>
    public Account? Check(string name, string password, out bool waits)
    {
        var row = Read("SELECT name, is_admin, created_at, password, disabled FROM users WHERE name = $n",
            r => (Account: new Account(r.GetString(0), r.GetBoolean(1), r.GetDateTimeOffset(2), null, r.GetBoolean(4)), Password: r.GetString(3)), ("$n", name)).FirstOrDefault();
        var hash = row.Password ?? Scalar("SELECT password FROM waiting WHERE name = $n", ("$n", name)) as string;
        var matches = VerifyPassword(password, hash is { Length: > 0 } stored ? stored : Decoy) && hash is { Length: > 0 };
        waits = matches && row.Account is null;
        return matches && row.Account is { Disabled: false } ? row.Account : null;
    }

    public string SignIn(Account account, string computer, bool isBrowser)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        RemoveOldSignIns(now);
        Run("INSERT INTO sessions VALUES ($h, $i, $u, $c, $b, $n, $n)", ("$h", HashToken(token)), ("$i", Guid.NewGuid().ToString("N")), ("$u", account.UserName),
            ("$c", computer.Length > 100 ? computer[..100] : computer), ("$b", isBrowser), ("$n", Now()));
        return token;
    }

    private void RemoveOldSignIns(DateTimeOffset now) =>
        Run("DELETE FROM sessions WHERE last_seen < CASE is_browser WHEN 1 THEN $b ELSE $a END OR created_at < CASE is_browser WHEN 1 THEN $lb ELSE $la END",
            ("$b", Date(now - BrowserLifetime)), ("$a", Date(now - AppLifetime)), ("$lb", Date(now - LongestInBrowser)), ("$la", Date(now - LongestInApp)));
    private void RemoveOldAddresses(DateTimeOffset now) => Run("DELETE FROM known_addresses WHERE last_seen < $o", ("$o", Date(now - AppLifetime)));

    /// <summary>Remembers where someone got in with the right password.</summary>
    public void SignedInFrom(string user, string address)
    {
        RemoveOldAddresses(DateTimeOffset.UtcNow);
        Run("INSERT INTO known_addresses VALUES ($u, $a, $n) ON CONFLICT DO UPDATE SET last_seen = $n", ("$u", user), ("$a", address), ("$n", Now()));
    }

    public bool HasSignedInFrom(string user, string address) => Scalar("SELECT 1 FROM known_addresses WHERE user = $u AND address = $a", ("$u", user), ("$a", address)) is not null;

    public bool Exists(string name) => Scalar("SELECT 1 FROM users WHERE name = $n", ("$n", name)) is not null;

    /// <summary>Finds who a token belongs to. Rights are read each time, so changes to a user take effect at once.</summary>
    /// <param name="computer">Where it was signed in: a computer with the app, or a web browser.</param>
    public Account? Resolve(string token, out string? computer)
    {
        var hash = HashToken(token);
        var found = Read("SELECT u.name, u.is_admin, u.created_at, s.last_seen, s.is_browser, s.created_at, s.computer FROM sessions s JOIN users u ON u.name = s.user WHERE s.hash = $h AND u.disabled = 0",
            r => (Account: new Account(r.GetString(0), r.GetBoolean(1), r.GetDateTimeOffset(2), r.GetDateTimeOffset(3), false), Browser: r.GetBoolean(4), Since: r.GetDateTimeOffset(5), Computer: r.GetString(6)), ("$h", hash)).FirstOrDefault();
        computer = found.Computer;
        if (found.Account is null) return null;
        var age = DateTimeOffset.UtcNow - found.Account.LastSeen!.Value;
        if (age > (found.Browser ? BrowserLifetime : AppLifetime) || DateTimeOffset.UtcNow - found.Since > (found.Browser ? LongestInBrowser : LongestInApp)) return null;
        if (age > TimeSpan.FromMinutes(10)) Run("UPDATE sessions SET last_seen = $n WHERE hash = $h", ("$n", Now()), ("$h", hash));
        return found.Account;
    }

    public void SignOut(string token) => Run("DELETE FROM sessions WHERE hash = $h", ("$h", HashToken(token)));

    public List<SignedInComputer> Computers(string user) => Read("SELECT id, computer, is_browser, created_at, last_seen FROM sessions WHERE user = $u ORDER BY last_seen DESC",
        r => new SignedInComputer(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetDateTimeOffset(3), r.GetDateTimeOffset(4)), ("$u", user));

    public void SignOutComputer(string user, string id) => Run("DELETE FROM sessions WHERE user = $u AND id = $i", ("$u", user), ("$i", id));

    private static void RequireAdmin(SqliteConnection db, SqliteTransaction tx)
    {
        using var c = Command(db, tx, "SELECT COUNT(*) FROM users WHERE is_admin = 1 AND disabled = 0");
        if (Convert.ToInt32(c.ExecuteScalar()) == 0) throw new DeviceRepoException("The server needs at least one administrator.");
    }

    private static void CheckPassword(string? password)
    {
        if (password is null || password.Length < MinPassword) throw new DeviceRepoException($"A password needs at least {MinPassword} characters.");
        if (password.Length > 200) throw new DeviceRepoException("That password is too long.");
    }

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32))}";
    }

    private static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('.');
        var expected = Convert.FromBase64String(parts[2]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password.Length > 200 ? "" : password, Convert.FromBase64String(parts[1]), int.Parse(parts[0]), HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static string Now() => Date(DateTimeOffset.UtcNow);
    private static string Date(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffK");

    private void InTransaction(Action<SqliteConnection, SqliteTransaction> action)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        action(db, tx);
        tx.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        c.Transaction = tx;
        foreach (var (name, value) in args) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    private static int Exec(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var c = Command(db, tx, sql, args);
        return c.ExecuteNonQuery();
    }

    private void Run(string sql, params (string, object?)[] args)
    {
        using var db = Open();
        using var c = Command(db, null, sql, args);
        c.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var db = Open();
        using var c = Command(db, null, sql, args);
        return c.ExecuteScalar();
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var db = Open();
        using var c = Command(db, null, sql, args);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}

/// <summary>
/// Slows down password guessing. A name gets ten wrong tries from one address in a quarter of an hour. An address gets forty for all
/// names together, but that does not stop the people who have signed in from it before: behind Docker Desktop or a proxy, everyone
/// can have the same address.
/// </summary>
public sealed class SignInLimiter(Accounts accounts)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private const int PerName = 10, PerAddress = 40;
    private readonly Dictionary<string, List<DateTimeOffset>> _tries = [];
    private readonly Lock _lock = new();

    /// <summary>Counts a try before its password is checked, so that many at the same moment do not get past the limit.</summary>
    /// <returns>To be called if the password was right.</returns>
    public Action Begin(string user, string address)
    {
        string name = "u|" + user.ToLowerInvariant() + "|" + address, all = "a|" + address;
        var known = accounts.HasSignedInFrom(user, address);
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (Count(name) >= PerName || !known && Count(all) >= PerAddress) throw new TooManyTriesException();
            if (_tries.Count > 10_000) foreach (var key in _tries.Keys.ToList()) if (Count(key) == 0) _tries.Remove(key);
            Add(name, now); Add(all, now);
        }
        return () => { lock (_lock) { _tries.Remove(name); if (_tries.TryGetValue(all, out var list)) list.Remove(now); } };
    }

    private void Add(string key, DateTimeOffset at) { if (_tries.TryGetValue(key, out var list)) list.Add(at); else _tries[key] = [at]; }

    private int Count(string key)
    {
        if (!_tries.TryGetValue(key, out var list)) return 0;
        list.RemoveAll(t => DateTimeOffset.UtcNow - t > Window);
        return list.Count;
    }
}

public sealed class TooManyTriesException() : DeviceRepoException("Too many wrong passwords. Try again in 15 minutes.");
public sealed class WrongPasswordException() : DeviceRepoException("The current password is not correct.");
