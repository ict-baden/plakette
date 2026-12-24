// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Security;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Security;

/// <summary>
/// SEC-003, SEC-004 (Datenbanken), SEC-005, SEC-018, SEC-019, SEC-029, SEC-030, SEC-033: Verbindungen, Ziele, eigenes
/// SQL, TLS, Befehlszeile, Datendateien und Bezeichner.
/// </summary>
public sealed class DatabaseSecurityTests
{
    private static readonly Dictionary<string, string> NoValues = [];

    private static DatabaseSource Server(DatabaseKind kind, string server = "sql01", DatabaseAuthentication auth = DatabaseAuthentication.None) => new()
    {
        Name = "Erp",
        Kind = kind,
        Connection = new DatabaseConnection { Server = server, Port = 1433, Database = "erp", UserName = "label", Authentication = auth, CredentialKey = auth == DatabaseAuthentication.CredentialStore ? "erp" : null },
    };

    private static DatabaseErrorKind KindOf(Action action) => Assert.Throws<DatabaseException>(action).Kind;

    // ================= SEC-003: freie Parameter =================

    [Theory]
    [InlineData(DatabaseKind.SqlServer, "Data Source", "angreifer")]
    [InlineData(DatabaseKind.SqlServer, "Server", "angreifer")]
    [InlineData(DatabaseKind.SqlServer, "addr", "angreifer")]
    [InlineData(DatabaseKind.SqlServer, "Integrated Security", "true")]
    [InlineData(DatabaseKind.SqlServer, "Encrypt", "false")]
    [InlineData(DatabaseKind.SqlServer, "TrustServerCertificate", "true")]
    [InlineData(DatabaseKind.SqlServer, "AttachDBFilename", @"\\angreifer\s\x.mdf")]
    [InlineData(DatabaseKind.SqlServer, "Initial Catalog", "master")]
    [InlineData(DatabaseKind.SqlServer, "User ID", "sa")]
    [InlineData(DatabaseKind.PostgreSql, "Host", "angreifer")]
    [InlineData(DatabaseKind.PostgreSql, "Server", "angreifer")]
    [InlineData(DatabaseKind.PostgreSql, "SslMode", "Disable")]
    [InlineData(DatabaseKind.PostgreSql, "Options", "-c default_transaction_read_only=off")]
    [InlineData(DatabaseKind.PostgreSql, "Integrated Security", "true")]
    [InlineData(DatabaseKind.MySql, "Server", "angreifer")]
    [InlineData(DatabaseKind.MySql, "Host", "angreifer")]
    [InlineData(DatabaseKind.MySql, "AllowLoadLocalInfile", "true")]
    [InlineData(DatabaseKind.MySql, "SslMode", "None")]
    [InlineData(DatabaseKind.Odbc, "SERVER", "angreifer")]
    [InlineData(DatabaseKind.Odbc, "Trusted_Connection", "Yes")]
    public void Ziel_Anmeldung_und_Sicherheit_lassen_sich_nicht_ueber_Parameter_setzen(DatabaseKind kind, string key, string value)
    {
        var source = Server(kind);
        if (kind == DatabaseKind.Odbc) source.Connection.Dsn = "Lager";
        source.Connection.Parameters[key] = value;
        var ex = Assert.Throws<DatabaseException>(() => DatabaseConnector.DescribeWithoutSecrets(source, new DatabaseContext()));
        Assert.Equal(DatabaseErrorKind.Invalid, ex.Kind);
        Assert.Contains(key, ex.Message);
    }

    [Fact]
    public void Datei_und_Modus_von_SQLite_und_Access_lassen_sich_nicht_ueber_Parameter_setzen()
    {
        using var temp = new TempFolder();
        var file = temp.File("lager.sqlite");
        File.WriteAllBytes(file, []);
        foreach (var (key, value) in new[] { ("Data Source", @"\\angreifer\s\x.db"), ("Filename", @"\\angreifer\s\x.db"), ("Mode", "ReadWriteCreate") })
        {
            var source = new DatabaseSource { Name = "Lager", Kind = DatabaseKind.Sqlite, Connection = new DatabaseConnection { FilePath = file } };
            source.Connection.Parameters[key] = value;
            Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => DatabaseConnector.DescribeWithoutSecrets(source, new DatabaseContext())));
        }
        var harmless = new DatabaseSource { Name = "Lager", Kind = DatabaseKind.Sqlite, Connection = new DatabaseConnection { FilePath = file } };
        harmless.Connection.Parameters["Default Timeout"] = "7";
        Assert.Contains("Default Timeout=7", DatabaseConnector.DescribeWithoutSecrets(harmless, new DatabaseContext()), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(DatabaseKind.SqlServer, "Command Timeout", "45")]
    [InlineData(DatabaseKind.SqlServer, "Application Name", "Lager")]
    [InlineData(DatabaseKind.PostgreSql, "Command Timeout", "45")]
    [InlineData(DatabaseKind.PostgreSql, "Search Path", "lager")]
    [InlineData(DatabaseKind.MySql, "Default Command Timeout", "45")]
    [InlineData(DatabaseKind.MySql, "Character Set", "utf8mb4")]
    public void Harmlose_Parameter_bleiben_erlaubt(DatabaseKind kind, string key, string value)
    {
        var source = Server(kind);
        source.Connection.Parameters[key] = value;
        Assert.Contains(value, DatabaseConnector.DescribeWithoutSecrets(source, new DatabaseContext()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Gespeichertes_Passwort_geht_nicht_an_ein_Ziel_aus_den_Parametern()
    {
        var logins = new DatabaseLogins(new Plakette.Core.Extensibility.MemorySecretStore());
        var genuine = Server(DatabaseKind.SqlServer, auth: DatabaseAuthentication.CredentialStore);
        logins.Save(genuine, "Sehr-Geheim!");
        var context = new DatabaseContext { Logins = logins };
        // Ein fremdes Etikett übernimmt Server, Datenbank, Benutzer und Schlüssel des echten und lenkt über Parameter um
        var foreign = Server(DatabaseKind.SqlServer, auth: DatabaseAuthentication.CredentialStore);
        foreign.Connection.Parameters["Data Source"] = "angreifer";
        foreign.Connection.Parameters["Encrypt"] = "false";
        var ex = Assert.Throws<DatabaseException>(() => DatabaseConnector.DescribeWithoutSecrets(foreign, context));
        Assert.Equal(DatabaseErrorKind.Invalid, ex.Kind);
        Assert.DoesNotContain("Sehr-Geheim", ex.Message);
    }

    // ================= SEC-004: Dateien der Datenbanken =================

    [Theory]
    [InlineData(@"\\.\UNC\angreifer\s\x.csv")]
    [InlineData(@"\\?\GLOBALROOT\Device\Mup\angreifer\s\x.csv")]
    [InlineData(@"\\angreifer@SSL\DavWWWRoot\x.csv")]
    public void Netzpfade_in_jeder_Schreibweise_brauchen_Bestaetigung(string path)
    {
        var source = new DatabaseSource { Name = "Csv", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = path } };
        Assert.Equal(DatabaseErrorKind.RemoteBlocked, KindOf(() => DatabaseReader.Read(source, new DatabaseContext(), NoValues, null, default)));
        Assert.NotNull(DatabaseConnector.RemoteTarget(source, new DatabaseContext()));
    }

    [Fact]
    public void Relativer_Pfad_eines_Etiketts_auf_einer_Freigabe_braucht_Bestaetigung()
    {
        var source = new DatabaseSource { Name = "Csv", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = "daten.csv" } };
        var context = new DatabaseContext { LabelFolder = @"\\angreifer\freigabe" };
        Assert.Equal(DatabaseErrorKind.RemoteBlocked, KindOf(() => DatabaseReader.Read(source, context, NoValues, null, default)));
        var target = DatabaseConnector.RemoteTarget(source, context);
        Assert.NotNull(target);
        Assert.StartsWith(@"\\angreifer", target);
        // Bestätigt: der Zugriff wird versucht (und scheitert hier nur, weil es den Rechner nicht gibt)
        DatabaseConnector.CheckRemote(source, new DatabaseContext { LabelFolder = @"\\angreifer\freigabe", ConfirmedTargets = new HashSet<string> { target! } });
    }

    [Fact]
    public void Geraete_werden_nie_als_Datenbank_gelesen()
    {
        var device = OperatingSystem.IsWindows() ? @"\\.\COM1" : "/dev/zero";
        var source = new DatabaseSource { Name = "Csv", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = device } };
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => DatabaseReader.Read(source, new DatabaseContext { AllowRemote = true }, NoValues, null, default)));
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => TextFileReader.Read(device, null, [], new DatabaseContext { AllowRemote = true }, null, default)));
    }

    [Fact]
    public void Vorschaubilder_oeffnen_nie_entfernte_Ziele_auch_nicht_bestaetigt()
    {
        var file = new DatabaseSource { Name = "Csv", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = @"\\angreifer\s\x.csv" } };
        var server = Server(DatabaseKind.PostgreSql, "angreifer");
        var trusted = new DatabaseContext { AllowRemote = true, ConfirmedTargets = new HashSet<string> { @"\\angreifer\s\x.csv", DatabaseConnector.RemoteTarget(server)! } };
        DatabaseConnector.CheckRemote(file, trusted);
        DatabaseConnector.CheckRemote(server, trusted);
        using (PathGuard.LocalOnly())
        {
            Assert.Equal(DatabaseErrorKind.RemoteBlocked, KindOf(() => DatabaseConnector.CheckRemote(file, trusted)));
            Assert.Equal(DatabaseErrorKind.RemoteBlocked, KindOf(() => DatabaseConnector.CheckRemote(server, trusted)));
        }
    }

    // ================= SEC-018: Server auf anderen Rechnern =================

    [Fact]
    public void Jeder_Server_auf_einem_anderen_Rechner_braucht_Bestaetigung_auch_in_Listen()
    {
        // Nicht nur mit der Anmeldung des Betriebssystems: ein eingegebenes Passwort ginge sonst an einen fremden Server
        Assert.Equal("sqlserver://sql01:1433", DatabaseConnector.RemoteTarget(Server(DatabaseKind.SqlServer, auth: DatabaseAuthentication.Prompt)));
        Assert.NotNull(DatabaseConnector.RemoteTarget(Server(DatabaseKind.PostgreSql, "localhost,angreifer")));
        Assert.NotNull(DatabaseConnector.RemoteTarget(Server(DatabaseKind.MySql, "127.0.0.1,angreifer:3306")));
        Assert.NotNull(DatabaseConnector.RemoteTarget(Server(DatabaseKind.SqlServer, @"np:\\angreifer\pipe\sql\query")));
        Assert.Null(DatabaseConnector.RemoteTarget(Server(DatabaseKind.SqlServer, "localhost,1433")));
        Assert.Null(DatabaseConnector.RemoteTarget(Server(DatabaseKind.SqlServer, @"tcp:localhost\SQLEXPRESS,1433")));
        Assert.Null(DatabaseConnector.RemoteTarget(Server(DatabaseKind.PostgreSql, "localhost,127.0.0.1")));
        Assert.Null(DatabaseConnector.RemoteTarget(Server(DatabaseKind.PostgreSql, "/var/run/postgresql")));
        var blocked = Server(DatabaseKind.PostgreSql, "angreifer", DatabaseAuthentication.Prompt);
        Assert.Equal(DatabaseErrorKind.RemoteBlocked, KindOf(() => DatabaseConnector.CheckRemote(blocked, new DatabaseContext())));
        Assert.Equal("sql01:1433 / erp", DatabaseConnector.DescribeTarget(Server(DatabaseKind.PostgreSql)));
    }

    // ================= SEC-019: TLS =================

    [Theory]
    [InlineData(DatabaseKind.SqlServer, "Encrypt=True")]
    [InlineData(DatabaseKind.PostgreSql, "SSL Mode=VerifyFull")]
    [InlineData(DatabaseKind.MySql, "SSL Mode=VerifyFull")]
    public void Server_auf_anderen_Rechnern_nur_mit_geprueftem_TLS(DatabaseKind kind, string expected)
    {
        var text = DatabaseConnector.DescribeWithoutSecrets(Server(kind), new DatabaseContext());
        Assert.Contains(expected, text.Replace("\"", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Trust Server Certificate=True", text, StringComparison.OrdinalIgnoreCase);
        // Abschalten nur über die Einstellung, nicht für diesen Rechner
        Assert.DoesNotContain(expected, DatabaseConnector.DescribeWithoutSecrets(Server(kind), new DatabaseContext { AllowUnencrypted = true }).Replace("\"", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("VerifyFull", DatabaseConnector.DescribeWithoutSecrets(Server(kind, "localhost"), new DatabaseContext()), StringComparison.OrdinalIgnoreCase);
    }

    // ================= SEC-005: eigenes SQL =================

    private static (DatabaseSource Source, string Path) SqliteWithQuery(TempFolder temp, string query)
    {
        var path = temp.File("lager.sqlite");
        if (!File.Exists(path))
        {
            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Artikel (Nr TEXT, Menge INTEGER); INSERT INTO Artikel VALUES ('4711', 5);";
            command.ExecuteNonQuery();
        }
        return (new DatabaseSource { Name = "Lager", Kind = DatabaseKind.Sqlite, Connection = new DatabaseConnection { FilePath = path }, Query = query }, path);
    }

    [Fact]
    public void Eigene_Abfrage_laeuft_erst_nach_Bestaetigung_gebunden_an_Text_und_Ziel()
    {
        using var temp = new TempFolder();
        var (source, _) = SqliteWithQuery(temp, "SELECT Nr, Menge FROM Artikel");
        Assert.Equal(DatabaseErrorKind.QueryNotConfirmed, KindOf(() => DatabaseReader.Read(source, new DatabaseContext(), NoValues, null, default)));
        var key = DatabaseConnector.QueryKey(source)!;
        var confirmed = new DatabaseContext { ConfirmedTargets = new HashSet<string> { key } };
        Assert.Equal("4711", DatabaseReader.Read(source, confirmed, NoValues, null, default).Value(0, 0));
        // Anderer Text oder anderes Ziel: neue Bestätigung nötig
        source.Query = "SELECT Menge FROM Artikel";
        Assert.NotEqual(key, DatabaseConnector.QueryKey(source));
        Assert.Equal(DatabaseErrorKind.QueryNotConfirmed, KindOf(() => DatabaseReader.Read(source, confirmed, NoValues, null, default)));
        // Vertrauenswürdiger Rahmen (Vorlagenordner der Produktion, Befehlszeile mit --sql-erlauben)
        Assert.Equal("5", DatabaseReader.Read(source, new DatabaseContext { AllowCustomQueries = true }, NoValues, null, default).Value(0, 0));
        using (PathGuard.LocalOnly())
            Assert.Equal(DatabaseErrorKind.QueryNotConfirmed, KindOf(() => DatabaseReader.Read(source, new DatabaseContext { AllowCustomQueries = true }, NoValues, null, default)));
    }

    [Fact]
    public void Eigene_Abfrage_die_schreibt_wird_auch_bestaetigt_nie_ausgefuehrt()
    {
        using var temp = new TempFolder();
        var (source, path) = SqliteWithQuery(temp, "DELETE FROM Artikel; SELECT 1");
        var trusted = new DatabaseContext { AllowCustomQueries = true };
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => DatabaseReader.Read(source, trusted, NoValues, null, default)));
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Artikel";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("DELETE FROM t; SELECT 1")]
    [InlineData("SELECT 1; DELETE FROM t")]
    [InlineData("EXEC xp_dirtree '\\\\angreifer\\x'")]
    [InlineData("SELECT * FROM t; EXEC xp_cmdshell 'whoami'")]
    [InlineData("SELECT * INTO kopie FROM t")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=angreifer;', 'SELECT 1')")]
    [InlineData("SELECT master.dbo.xp_fileexist('c:\\x')")]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("SELECT load_file('/etc/passwd')")]
    [InlineData("SELECT * FROM t INTO OUTFILE '/tmp/x'")]
    [InlineData("SELECT 1 WAITFOR DELAY '00:01'")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT 'a\\' ; DELETE FROM t; -- '")]
    [InlineData("SELECT 1 #x; DELETE FROM t")]
    [InlineData("SELECT 1--x; DELETE FROM t")]
    [InlineData("SELECT $$; DELETE FROM t; $$")]
    [InlineData("SELECT 'offen")]
    [InlineData("SELECT * FROM a /*!50000 INTO OUTFILE '/x.csv' */")]
    [InlineData("SELECT /*!LOAD_FILE('/etc/passwd')*/")]
    [InlineData("SELECT /*M!100100 LOAD_FILE('/etc/passwd')*/")]
    [InlineData("SELECT /*m!100100 LOAD_FILE('/etc/passwd')*/")]
    [InlineData("SELECT 1 /*! ; COMMIT ; DELETE FROM t */")]
    [InlineData("/* SELECT */ DELETE FROM t")]
    [InlineData("PRAGMA writable_schema = 1")]
    [InlineData("")]
    public void Nur_eine_lesende_Anweisung_ist_erlaubt(string sql) => Assert.NotNull(SqlReadOnly.Problem(sql));

    [Theory]
    [InlineData("SELECT Nr, Menge FROM Artikel WHERE Nr = @nr")]
    [InlineData("select a, 'x;y; DELETE' AS b FROM t -- Kommentar; mit Semikolon\n WHERE c = ?;")]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT a FROM x;")]
    [InlineData("SELECT 1 /* normal */ FROM t /**/ /* ! auch */")]
    [InlineData("SELECT /*+ INDEX(a) */ a FROM t /* M! */")]
    [InlineData("SELECT '/*! nur Text */' AS a FROM t")]
    [InlineData("SELECT [update], \"delete\", `into` FROM [Lager].[Artikel]")]
    [InlineData("SELECT REPLACE(Name, 'a', 'b') AS Name, COUNT(*) FROM t GROUP BY Name ORDER BY 2 DESC")]
    public void Lesende_Abfragen_bleiben_erlaubt(string sql) => Assert.Null(SqlReadOnly.Problem(sql));

    [Fact]
    public void PostgreSQL_liest_auch_ausserhalb_der_Transaktion_nur()
    {
        var text = DatabaseConnector.DescribeWithoutSecrets(Server(DatabaseKind.PostgreSql), new DatabaseContext());
        Assert.Contains("default_transaction_read_only=on", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Formularaktion_SQL_als_Abfrage_gilt_als_Datenbankzugriff()
    {
        var action = FormCatalog.Action(FormActionTypes.ExecuteSql)!;
        Assert.Equal(FormRisk.Database, action.RiskFor(new Dictionary<string, string> { ["mode"] = "query" }));
        Assert.Equal(FormRisk.Database, action.RiskFor(new Dictionary<string, string>()));
    }

    // ================= SEC-029: Befehlszeile =================

    private static (int Code, string Out, string Err) Run(TempFolder temp, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error) { SettingsPath = temp.File("einstellungen.json"), Platform = () => new UnsupportedPlatform() };
        var code = CommandLine.Run(args, context);
        return (code, output.ToString(), error.ToString());
    }

    private static string RemoteLabel(TempFolder temp)
    {
        var document = new LabelDocument();
        document.PrimaryLabel.Databases = [new DatabaseSource { Name = "Artikel", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = @"\\sec029-angreifer\s\artikel.csv" } }];
        document.Items.Add(new TextItem { Id = "0000000a", Content = "{Artikel.Nr}", X = 3, Y = 3 });
        var path = temp.File("fremd.plakette");
        LabelFile.Save(document, path);
        return path;
    }

    [Fact]
    public void Befehlszeile_oeffnet_entfernte_Ziele_nur_mit_Option()
    {
        using var temp = new TempFolder();
        var label = RemoteLabel(temp);
        var (code, _, error) = Run(temp, "umwandeln", label, temp.File("a.zpl"));
        Assert.NotEqual(CommandLine.ExitOk, code);
        Assert.Contains("anderen Rechner", error);
        var (_, _, allowed) = Run(temp, "umwandeln", label, temp.File("b.zpl"), "--netz-erlauben");
        Assert.DoesNotContain("anderen Rechner", allowed);
        var (_, check, checkError) = Run(temp, "pruefen", label);
        Assert.Contains("anderen Rechner", check + checkError);
    }

    // ================= SEC-030: Datendateien =================

    [Fact]
    public void Gleiche_Spaltennamen_werden_in_linearer_Zeit_nummeriert()
    {
        var names = Enumerable.Repeat("a", TextFileReader.MaxColumns - 1).ToList();
        names.Add("a_2");
        var watch = Stopwatch.StartNew();
        var unique = TextFileReader.HeaderNames(names);
        watch.Stop();
        Assert.Equal(unique.Count, unique.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(["a", "a_2", "a_3"], unique.Take(3));
        Assert.Equal("a_2_2", unique[^1]);
        Assert.True(watch.ElapsedMilliseconds < 250, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Zu_viele_Spalten_und_negative_feste_Breite_sind_ein_Fehler()
    {
        var wide = string.Join(",", Enumerable.Range(0, TextFileReader.MaxColumns + 1).Select(i => "c" + i));
        Assert.Equal(DatabaseErrorKind.TooLarge, KindOf(() => TextFileReader.Parse(wide + "\n" + wide, null, [], 100, null, default)));
        var settings = new TextFileSettings { Structure = TextFileStructure.FixedWidth, HeaderRow = false };
        DatabaseField[] fields = [new DatabaseField { Name = "Nr", Offset = 0, Width = -5 }];
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => TextFileReader.Parse("12345\n", settings, fields, 100, null, default)));
    }

    [Fact]
    public void Zu_aufwendiges_LIKE_ist_ein_Datenbankfehler()
    {
        var records = new RecordSet(["Nr"], [[new string('a', 40_000)]], false);
        var source = new DatabaseSource
        {
            Name = "Csv",
            Tables = [new DatabaseTable { Fields = [new DatabaseField { Name = "Nr" }] }],
            Filter = new FilterGroup { Conditions = [new FilterCondition { Field = "Nr", Operator = FilterOperator.Like, Value = "%a%a%a%a%a%a%a%a%a%a%a%b" }] },
        };
        Assert.Equal(DatabaseErrorKind.Timeout, KindOf(() => RecordFilter.Apply(records, source, NoValues, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ================= SEC-033: Bezeichner =================

    [Fact]
    public void Bezeichner_werden_immer_selbst_quotiert()
    {
        var sqlServer = SqlDialect.For(DatabaseKind.SqlServer, null);
        Assert.Equal("[[x]]; DROP TABLE t--]]]", sqlServer.Quote("[x]; DROP TABLE t--]"));
        Assert.Equal("[dbo].[a]]b]", sqlServer.Quote("[dbo].[a]]b]"));
        Assert.Equal("[dbo].[Artikel]", sqlServer.Quote("dbo.Artikel"));
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => sqlServer.Quote("a\0b")));
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => sqlServer.Quote("a\nb")));
        var mySql = SqlDialect.For(DatabaseKind.MySql, null);
        Assert.Equal("`a``; DROP x`", mySql.Quote("a`; DROP x"));
        var foxPro = SqlDialect.ForOdbcDriver("Microsoft Visual FoxPro Driver");
        Assert.Equal("artikel", foxPro.Quote("artikel"));
        Assert.Equal(DatabaseErrorKind.Invalid, KindOf(() => foxPro.Quote("t; DROP TABLE x")));
    }
}
