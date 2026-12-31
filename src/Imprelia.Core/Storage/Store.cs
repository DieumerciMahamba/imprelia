namespace Imprelia.Storage;

/// <summary>
/// Base du serveur. Chaque ecriture survit a un arret brutal du programme. Contre une coupure de courant, un document
/// n'est annonce comme recu qu'apres Durable() : le journal est alors physiquement sur le disque. Les autres etapes
/// se retrouvent au redemarrage grace a la trace laissee par le processus d'impression.
/// </summary>
public sealed class Store : IDisposable
{
    readonly SqliteDb _db;
    public string Folder { get; }
    public string JobsFolder { get; }

    public Store(string folder)
    {
        Folder = folder;
        JobsFolder = Path.Combine(folder, "file");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(JobsFolder);
        var path = Path.Combine(folder, "imprelia.db");
        _db = OpenOrRepair(path);
        Migrate();
    }

    static SqliteDb OpenOrRepair(string path)
    {
        SqliteDb? db = null;
        try
        {
            db = new SqliteDb(path);
            db.Query("PRAGMA journal_mode=WAL");
            db.Execute("PRAGMA synchronous=NORMAL");
            if ((db.Query("PRAGMA quick_check")[0][0] as string) == "ok") return db;
            throw new SqliteException("base endommagee", 11);
        }
        catch (SqliteException e) when (e.Code is 11 or 26)
        {
            // Base illisible (disque abime) : on la met de cote et on repart, plutot que de rester en panne.
            db?.Dispose();
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            foreach (var ext in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + ext)) File.Move(path + ext, $"{path}.endommagee-{stamp}{ext}");
            var fresh = new SqliteDb(path);
            fresh.Query("PRAGMA journal_mode=WAL");
            fresh.Execute("PRAGMA synchronous=NORMAL");
            return fresh;
        }
    }

    readonly Lock _flushGate = new(); Task? _flushing, _next;
    /// <summary>Attend que tout ce qui est deja ecrit soit physiquement sur le disque. Les demandes simultanees partagent une seule ecriture.</summary>
    public Task Durable()
    {
        lock (_flushGate)
        {
            if (_flushing is null || _flushing.IsCompleted) return _flushing = Task.Run(Flush);
            // Une ecriture est deja en cours, commencee avant nos donnees : tout le monde attend la suivante.
            return _next ??= _flushing.ContinueWith(_ => { lock (_flushGate) { _flushing = _next; _next = null; } Flush(); }, TaskScheduler.Default);
        }
    }

    void Flush()
    {
        var wal = Path.Combine(Folder, "imprelia.db-wal"); if (!File.Exists(wal)) return;
        using var h = File.OpenHandle(wal, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete); RandomAccess.FlushToDisk(h);
    }

    void Migrate()
    {
        _db.Execute("CREATE TABLE IF NOT EXISTS settings(id INTEGER PRIMARY KEY CHECK(id=1), json TEXT NOT NULL)");
        _db.Execute("CREATE TABLE IF NOT EXISTS printers(id TEXT PRIMARY KEY, json TEXT NOT NULL)");
        _db.Execute("CREATE TABLE IF NOT EXISTS ignored(key TEXT PRIMARY KEY)");
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS jobs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, state INTEGER NOT NULL, user TEXT NOT NULL, printer TEXT NOT NULL,
              created INTEGER NOT NULL, finished INTEGER, impressions INTEGER NOT NULL DEFAULT 0, color INTEGER NOT NULL DEFAULT 0,
              cost REAL NOT NULL DEFAULT 0, rerouted INTEGER NOT NULL DEFAULT 0, json TEXT NOT NULL)
            """);
        _db.Execute("CREATE INDEX IF NOT EXISTS jobs_state ON jobs(state)");
        _db.Execute("CREATE INDEX IF NOT EXISTS jobs_finished ON jobs(finished)");
        _db.Execute("CREATE TABLE IF NOT EXISTS log(id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, level TEXT NOT NULL, category TEXT NOT NULL, message TEXT NOT NULL, job INTEGER, printer TEXT NOT NULL DEFAULT '')");
        _db.Execute("CREATE TABLE IF NOT EXISTS people(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE, json TEXT NOT NULL)");
        _db.Execute("CREATE TABLE IF NOT EXISTS folders(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE, json TEXT NOT NULL)");
        _db.Execute("CREATE TABLE IF NOT EXISTS devices(id TEXT PRIMARY KEY, json TEXT NOT NULL)");
        _db.Execute("PRAGMA user_version=1");
    }

    // ---- reglages
    public Settings LoadSettings() =>
        _db.Query("SELECT json FROM settings WHERE id=1") is [var r] ? Json.Read<Settings>((string)r[0]!) : new Settings();
    public void SaveSettings(Settings s) =>
        _db.Execute("INSERT INTO settings(id,json) VALUES(1,?) ON CONFLICT(id) DO UPDATE SET json=excluded.json", Json.Write(s with { NewWebAccessCode = null }));

    // ---- imprimantes
    public List<PrinterConfig> LoadPrinters() => _db.Query("SELECT json FROM printers").Select(r => Json.Read<PrinterConfig>((string)r[0]!)).ToList();
    public void SavePrinter(PrinterConfig p) =>
        _db.Execute("INSERT INTO printers(id,json) VALUES(?,?) ON CONFLICT(id) DO UPDATE SET json=excluded.json", p.Id, Json.Write(p));
    public void DeletePrinter(string id) => _db.Execute("DELETE FROM printers WHERE id=?", id);
    public HashSet<string> Ignored() => _db.Query("SELECT key FROM ignored").Select(r => (string)r[0]!).ToHashSet();
    public void SetIgnored(string key, bool on)
    {
        if (on) _db.Execute("INSERT OR IGNORE INTO ignored(key) VALUES(?)", key);
        else _db.Execute("DELETE FROM ignored WHERE key=?", key);
    }

    // ---- travaux
    public long InsertJob(Job j)
    {
        long id = 0;
        _db.Transaction(() =>
        {
            id = _db.Insert("INSERT INTO jobs(state,user,printer,created,json) VALUES(?,?,?,?,'{}')", j.State, j.User, j.PrinterName, j.Created);
            j.Id = id;
            SaveJob(j);
        });
        return id;
    }

    public void SaveJob(Job j)
    {
        var done = j.State == JobState.Completed;
        var printed = done ? j.Impressions : 0;
        _db.Execute("UPDATE jobs SET state=?,user=?,printer=?,finished=?,impressions=?,color=?,cost=?,rerouted=?,json=? WHERE id=?",
            j.State, j.User, j.PrinterName, j.Finished, printed, done ? j.ColorPages * Math.Max(1, j.Options.Copies) : 0,
            done ? j.Cost : 0m, j.Attempts.Count > 1 ? 1 : 0, Json.Write(j), j.Id);
    }

    static Job ReadJob(object?[] r) { var j = Json.Read<Job>((string)r[1]!); j.Id = (long)r[0]!; return j; }

    public List<Job> ActiveJobs() => _db.Query("SELECT id,json FROM jobs WHERE state<? ORDER BY id", (int)JobState.Completed).Select(ReadJob).ToList();
    public Job? GetJob(long id) => _db.Query("SELECT id,json FROM jobs WHERE id=?", id).Select(ReadJob).FirstOrDefault();
    public List<Job> History(int limit, long before, string? search, JobState? state)
    {
        var sql = "SELECT id,json FROM jobs WHERE state>=?"; var a = new List<object?> { (int)JobState.Completed };
        if (before > 0) { sql += " AND id<?"; a.Add(before); }
        if (state is { } s) { sql += " AND state=?"; a.Add((int)s); }
        if (!string.IsNullOrWhiteSpace(search))
        {
            sql += " AND (user LIKE ? ESCAPE '\\' OR printer LIKE ? ESCAPE '\\' OR json_extract(json,'$.name') LIKE ? ESCAPE '\\')";
            var like = "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            a.AddRange([like, like, like]);
        }
        a.Add(Math.Clamp(limit, 1, 5000));
        return _db.Query(sql + " ORDER BY id DESC LIMIT ?", [.. a]).Select(ReadJob).ToList();
    }
    public List<Job> JobsWithExpiredFiles(DateTime before) =>
        _db.Query("SELECT id,json FROM jobs WHERE state>=? AND finished<? AND json_extract(json,'$.file')<>''", (int)JobState.Completed, before).Select(ReadJob).ToList();
    public void PurgeHistory(DateTime before)
    {
        _db.Execute("DELETE FROM jobs WHERE state>=? AND finished<?", (int)JobState.Completed, before);
        _db.Execute("DELETE FROM log WHERE at<? OR id<(SELECT MAX(id)-20000 FROM log)", before);
    }

    static long Ms(DateTime local) => new DateTimeOffset(local.ToUniversalTime()).ToUnixTimeMilliseconds();
    static DateTime Today => DateTime.Now.Date;
    static DateTime Month => new(DateTime.Now.Year, DateTime.Now.Month, 1);
    static int I(object? v) => v is null ? 0 : Convert.ToInt32(v);
    static decimal D(object? v) => v is null ? 0 : Math.Round(Convert.ToDecimal(v), 2);

    public (int pages, int jobs) Printed(DateTime since) =>
        _db.Query("SELECT SUM(impressions),COUNT(*) FROM jobs WHERE state=? AND finished>=?", (int)JobState.Completed, Ms(since)) is [var r] ? (I(r[0]), I(r[1])) : (0, 0);
    public int PagesOf(string user) =>
        I(_db.Query("SELECT SUM(impressions) FROM jobs WHERE state=? AND finished>=? AND user=? COLLATE NOCASE", (int)JobState.Completed, Ms(Month), user)[0][0]);
    public Dictionary<string, (int today, int total)> PagesByPrinter() =>
        _db.Query("SELECT json_extract(json,'$.printerId'),SUM(CASE WHEN finished>=? THEN impressions ELSE 0 END),SUM(impressions) FROM jobs WHERE state=? GROUP BY 1", Ms(Today), (int)JobState.Completed)
           .Where(r => r[0] is string).ToDictionary(r => (string)r[0]!, r => (I(r[1]), I(r[2])));

    public Stats Stats()
    {
        var s = new Stats();
        (s.PagesToday, s.JobsToday) = Printed(Today);
        var m = _db.Query("SELECT SUM(impressions),COUNT(*),SUM(cost),SUM(rerouted) FROM jobs WHERE state=? AND finished>=?", (int)JobState.Completed, Ms(Month))[0];
        s.PagesMonth = I(m[0]); s.JobsMonth = I(m[1]); s.CostMonth = D(m[2]); s.Rerouted = I(m[3]);
        s.FailedMonth = I(_db.Query("SELECT COUNT(*) FROM jobs WHERE state=? AND finished>=?", (int)JobState.Failed, Ms(Month))[0][0]);
        var from = Today.AddDays(-29);
        // Le jour local est calcule ici : le SQLite de Windows ne sait pas toujours convertir l'heure (il rend alors NULL).
        var days = _db.Query("SELECT finished/900000,SUM(impressions),SUM(color),COUNT(*),SUM(cost) FROM jobs WHERE state=? AND finished>=? GROUP BY 1", (int)JobState.Completed, Ms(from))
            .GroupBy(r => DateTimeOffset.FromUnixTimeMilliseconds((long)r[0]! * 900000).LocalDateTime.ToString("yyyy-MM-dd"))
            .ToDictionary(g => g.Key, g => new DayStat(g.Key, g.Sum(r => I(r[1])), g.Sum(r => I(r[2])), g.Sum(r => I(r[3])), g.Sum(r => D(r[4]))));
        for (var i = 0; i < 30; i++) { var k = from.AddDays(i).ToString("yyyy-MM-dd"); s.Days.Add(days.GetValueOrDefault(k) ?? new DayStat(k, 0, 0, 0, 0)); }
        List<NamedStat> By(string col) => _db.Query($"SELECT {col},SUM(impressions),COUNT(*),SUM(cost) FROM jobs WHERE state=? AND finished>=? GROUP BY 1 ORDER BY 2 DESC LIMIT 10", (int)JobState.Completed, Ms(Month))
            .Select(r => new NamedStat(r[0] as string ?? "", I(r[1]), I(r[2]), D(r[3]))).ToList();
        s.Printers = By("printer"); s.People = By("user COLLATE NOCASE");
        return s;
    }

    // ---- journal
    public LogEntry Log(string level, string category, string message, long? job = null, string printer = "")
    {
        var e = new LogEntry { At = DateTime.UtcNow, Level = level, Category = category, Message = message, JobId = job, PrinterId = printer };
        e.Id = _db.Insert("INSERT INTO log(at,level,category,message,job,printer) VALUES(?,?,?,?,?,?)", e.At, level, category, message, job, printer);
        return e;
    }
    public List<LogEntry> ReadLog(int limit, long before = 0, string? level = null, long? job = null)
    {
        var sql = "SELECT id,at,level,category,message,job,printer FROM log WHERE 1=1"; var a = new List<object?>();
        if (before > 0) { sql += " AND id<?"; a.Add(before); }
        if (!string.IsNullOrEmpty(level)) { sql += " AND level=?"; a.Add(level); }
        if (job is { } j) { sql += " AND job=?"; a.Add(j); }
        a.Add(Math.Clamp(limit, 1, 5000));
        return _db.Query(sql + " ORDER BY id DESC LIMIT ?", [.. a]).Select(r => new LogEntry
        {
            Id = (long)r[0]!, At = DateTimeOffset.FromUnixTimeMilliseconds((long)r[1]!).UtcDateTime, Level = (string)r[2]!,
            Category = (string)r[3]!, Message = (string)r[4]!, JobId = r[5] as long?, PrinterId = r[6] as string ?? ""
        }).ToList();
    }

    // ---- personnes
    public List<Person> People() => _db.Query("SELECT id,json FROM people ORDER BY name").Select(r => Json.Read<Person>((string)r[1]!) with { Id = (long)r[0]! }).ToList();
    public Person? FindPerson(string name) => _db.Query("SELECT id,json FROM people WHERE name=?", name).Select(r => Json.Read<Person>((string)r[1]!) with { Id = (long)r[0]! }).FirstOrDefault();
    public long SavePerson(Person p)
    {
        p = p with { NewPassword = null, UsedThisMonth = 0 };
        if (p.Id == 0) return _db.Insert("INSERT INTO people(name,json) VALUES(?,?)", p.Name, Json.Write(p));
        _db.Execute("UPDATE people SET name=?,json=? WHERE id=?", p.Name, Json.Write(p), p.Id);
        return p.Id;
    }
    public void DeletePerson(long id) => _db.Execute("DELETE FROM people WHERE id=?", id);

    // ---- dossiers
    public List<SharedFolder> Folders() => _db.Query("SELECT id,json FROM folders ORDER BY name").Select(r => Json.Read<SharedFolder>((string)r[1]!) with { Id = (long)r[0]! }).ToList();
    public long SaveFolder(SharedFolder f)
    {
        f = f with { Problem = "" };
        if (f.Id == 0) return _db.Insert("INSERT INTO folders(name,json) VALUES(?,?)", f.Name, Json.Write(f));
        _db.Execute("UPDATE folders SET name=?,json=? WHERE id=?", f.Name, Json.Write(f), f.Id);
        return f.Id;
    }
    public List<Device> Devices() => _db.Query("SELECT json FROM devices").Select(r => Json.Read<Device>((string)r[0]!)).ToList();
    public void SaveDevice(Device d) => _db.Execute("INSERT INTO devices(id,json) VALUES(?,?) ON CONFLICT(id) DO UPDATE SET json=excluded.json", d.Id, Json.Write(d));
    public void DeleteDevice(string id) => _db.Execute("DELETE FROM devices WHERE id=?", id);

    public void DeleteFolder(long id) => _db.Execute("DELETE FROM folders WHERE id=?", id);

    public void Checkpoint() => _db.Query("PRAGMA wal_checkpoint(TRUNCATE)");
    public void Dispose() { try { Checkpoint(); } catch { } _db.Dispose(); }
}
