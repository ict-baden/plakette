// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using Plakette.Core.Format;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Cli.Production;

/// <summary>
/// Befehle für Produktion und regulierte Umgebungen (B19): <c>protokoll</c>/<c>log</c> (anzeigen, <c>pruefen</c>/<c>verify</c>,
/// <c>export</c>, <c>nachdrucken</c>/<c>reprint</c>), <c>freigeben</c>/<c>approve</c>, <c>zurueckziehen</c>/<c>revoke</c>,
/// <c>freigaben</c>/<c>approvals</c>, <c>aenderungen</c>/<c>changes</c>, <c>ueberwachen</c>/<c>watch</c>,
/// <c>dienst</c>/<c>serve</c>, <c>befehlsdatei</c>/<c>run</c> und <c>api-token</c>. Exitcodes wie überall: 0 = erfolgreich,
/// 3 = Fehler (bei <c>protokoll pruefen</c> auch: Kette beschädigt).
/// </summary>
internal static class ProductionCommands
{
    /// <summary>Die Befehlswörter.</summary>
    internal static readonly string[] Words =
    [
        "protokoll", "log", "freigeben", "approve", "zurueckziehen", "zurückziehen", "revoke", "freigaben", "approvals",
        "aenderungen", "änderungen", "changes", "ueberwachen", "überwachen", "watch", "dienst", "serve", "befehlsdatei", "run", "api-token",
        // B14 IC-565: reprint als Kurzform von protokoll nachdrucken
        "nachdrucken", "reprint",
        // SEC-008: Freigabeschlüssel des Kontos
        "freigabe-schluessel", "freigabe-schlüssel", "approval-key",
    ];

    /// <summary>Die Hilfe zu allen Befehlen in der Sprache der Oberfläche.</summary>
    internal static string Help() => string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Help, CommandLine.CommandName)
        + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_HelpSecurity, CommandLine.CommandName);

    /// <summary>Führt den Befehl aus.</summary>
    /// <exception cref="UsageException">Falscher Aufruf.</exception>
    public static int Run(string command, IReadOnlyList<string> args, CliContext context)
    {
        if (args.Any(CommandLine.IsHelpWord))
        {
            context.Output.WriteLine(Help());
            return CommandLine.ExitOk;
        }
        string word = command.ToLowerInvariant().Replace('ü', 'u').Replace("ue", "u", StringComparison.Ordinal).Replace('ä', 'a').Replace("ae", "a", StringComparison.Ordinal);
        return word switch
        {
            "protokoll" or "log" => Log(command, args, context),
            "freigeben" or "approve" => Approve(command, args, context),
            "zuruckziehen" or "revoke" => Revoke(command, args, context),
            "freigaben" or "approvals" => Approvals(command, args, context),
            "anderungen" or "changes" => Changes(command, args, context),
            "uberwachen" or "watch" => Watch(command, args, context),
            "dienst" or "serve" => Serve(command, args, context),
            "befehlsdatei" or "run" => RunFile(command, args, context),
            "nachdrucken" or "reprint" => Log(command, ["nachdrucken", .. args], context),
            "freigabe-schlussel" or "approval-key" => ApprovalKey(command, args, context),
            _ => Token(command, args, context),
        };
    }

    // ================= protokoll =================

    private static int Log(string command, IReadOnlyList<string> args, CliContext context)
    {
        string sub = args.Count > 0 && !args[0].StartsWith('-') ? args[0].Trim().ToLowerInvariant() : "anzeigen";
        var rest = args.Count > 0 && !args[0].StartsWith('-') ? args.Skip(1).ToList() : args.ToList();
        var monitor = Monitor(context);
        switch (sub)
        {
            case "anzeigen" or "show":
            {
                var o = Options.Parse(rest, command, ["--von", "--from", "--bis", "--to", "--anzahl", "--count"], ["--json"], 0, 0);
                var entries = Range(monitor.Log.Read(ct: context.CancellationToken), o);
                if (o.Value("--anzahl", "--count") is { } countText)
                    entries = entries.TakeLast(Count(countText, "--anzahl")).ToList();
                if (o.Has("--json"))
                {
                    context.Output.WriteLine(CliJson.Ascii(JsonSerializer.Serialize(entries, new JsonSerializerOptions(ProductionLog.JsonOptions) { WriteIndented = true })));
                    return CommandLine.ExitOk;
                }
                if (entries.Count == 0) context.Output.WriteLine(ProductionStrings.Production_Cli_LogEmpty);
                foreach (var e in entries)
                    context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_LogLine, e.Sequence,
                        e.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ProductionReport.KindName(e.Kind), e.User,
                        ProductionReport.Describe(e), e.Id));
                return CommandLine.ExitOk;
            }
            case "pruefen" or "prüfen" or "verify":
            {
                var o = Options.Parse(rest, command, ["--erwartet", "--expected"], ["--streng", "--strict"], 0, 0);
                var result = monitor.Log.Verify(o.Value("--erwartet", "--expected"), context.CancellationToken);
                if (result.Valid)
                {
                    context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Verify_Ok, result.Entries, result.Files, result.LastSequence, result.LastHash));
                    if (result.FullyVerified) return CommandLine.ExitOk;
                    // SEC-020: Einträge ohne eigenen Schlüssel sind nur über die Verkettung geprüft
                    var note = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Verify_Unkeyed, result.UnkeyedEntries, result.UnverifiedEntries);
                    context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, note));
                    return o.Has("--streng", "--strict") ? CommandLine.ExitError : CommandLine.ExitOk;
                }
                context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, result.Problem));
                return CommandLine.ExitError;
            }
            case "export":
            {
                var o = Options.Parse(rest, command, ["--format", "--von", "--from", "--bis", "--to"], [], 1, 1);
                var format = (o.Value("--format") ?? Path.GetExtension(o.Positional[0]).TrimStart('.')).ToLowerInvariant() switch
                {
                    "csv" => ReportFormat.Csv,
                    "json" => ReportFormat.Json,
                    "html" or "htm" or "" => ReportFormat.Html,
                    var other => throw new UsageException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_FormatUnknown, other), Help()),
                };
                var verification = monitor.Log.Verify(context.CancellationToken);
                var entries = Range(monitor.Log.Read(ct: context.CancellationToken), o);
                string target = Path.GetFullPath(o.Positional[0]);
                string text = ProductionReport.Write(entries, verification, format, context.Clock.Now, o.Value("--von", "--from"), o.Value("--bis", "--to"));
                Core.Library.ServerFiles.RefuseWrite(target);
                File.WriteAllText(target, text, new UTF8Encoding(format == ReportFormat.Csv));
                string message = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Exported, entries.Count, target);
                monitor.RecordExport(target, message, ProductionSource.CommandLine);
                context.Output.WriteLine(message);
                if (!verification.Valid) context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, verification.Problem));
                return verification.Valid ? CommandLine.ExitOk : CommandLine.ExitError;
            }
            case "nachdrucken" or "reprint":
            {
                var o = Options.Parse(rest, command, ["--grund", "--reason", "--drucker", "--printer"], ["--ohne-status", "--no-status-check"], 1, 1);
                // UX-032: fehlender Grund ist ein Aufruffehler, kein gesperrter Druck im Prüfprotokoll
                if (monitor.Settings.ReprintReasonRequired && string.IsNullOrWhiteSpace(o.Value("--grund", "--reason")))
                    throw new UsageException(ProductionStrings.Production_Check_ReasonMissing, Help());
                // UX-015: Kennung, laufende Nummer aus „protokoll anzeigen“ oder ein eindeutiger Anfang der Kennung
                var original = FindEntry(monitor.Log, o.Positional[0], context.CancellationToken);
                if (original is null) return Fail(context, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_EntryUnknown, o.Positional[0]));
                var settings = SettingsStore.Load(context.SettingsPath, out _);
                string? wanted = o.Value("--drucker", "--printer") ?? original.Printer;
                var printer = settings.Printers.FirstOrDefault(p => p.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    ?? settings.Printers.FirstOrDefault(p => p.Name.Trim().Equals(wanted?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? (o.Value("--drucker", "--printer") is null && original.PrinterKind is { } kind && original.PrinterAddress is { } address
                        ? new PrinterDefinition("log", original.Printer ?? address, Enum.Parse<PrinterKind>(kind, ignoreCase: true), address) : null);
                if (printer is null) return Fail(context, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Job_PrinterUnknown, wanted));
                // UX-007: Zustand des Netzwerkdruckers wie beim Druck (Einstellung, abschaltbar mit --ohne-status)
                bool checkStatus = settings.CheckPrinterStatus && !o.Has("--ohne-status", "--no-status-check");
                var result = Task.Run(() => Reprint.RunAsync(monitor, original, printer, o.Value("--grund", "--reason"), context.Platform, context.CancellationToken, checkStatus)).GetAwaiter().GetResult();
                if (!result.Success) return Fail(context, result.Message);
                context.Output.WriteLine(result.Message);
                return result.PrinterState == Core.Printing.Jobs.PrinterState.Error ? CommandLine.ExitPartial : CommandLine.ExitOk;
            }
            default:
                throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnknownCommand, command + " " + sub), Help());
        }
    }

    /// <summary>
    /// Ein Eintrag des Protokolls nach Kennung, laufender Nummer (wie in „protokoll anzeigen“) oder eindeutigem Anfang der
    /// Kennung (mindestens 4 Zeichen); null = keiner bzw. nicht eindeutig.
    /// </summary>
    private static ProductionEvent? FindEntry(ProductionLog log, string text, CancellationToken ct)
    {
        string key = text.Trim();
        if (log.Find(key) is { } exact) return exact;
        var entries = log.Read(ct: ct);
        // Eine Zahl ist zuerst die laufende Nummer; gibt es sie nicht, kann sie der Anfang einer Kennung sein
        if (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out long sequence)
            && entries.FirstOrDefault(e => e.Sequence == sequence) is { } numbered) return numbered;
        if (key.Length < 4) return null;
        var matches = entries.Where(e => e.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static List<ProductionEvent> Range(IReadOnlyList<ProductionEvent> entries, Options o)
    {
        DateTimeOffset? from = o.Value("--von", "--from") is { } f ? Date(f, "--von", end: false) : null;
        DateTimeOffset? to = o.Value("--bis", "--to") is { } t ? Date(t, "--bis", end: true) : null;
        return entries.Where(e => (from is null || e.Time >= from) && (to is null || e.Time <= to)).ToList();
    }

    private static DateTimeOffset Date(string text, string option, bool end)
    {
        if (DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value)
            || DateTimeOffset.TryParse(text.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out value))
            return end && value.TimeOfDay == TimeSpan.Zero && !text.Contains(':', StringComparison.Ordinal) ? value.AddDays(1).AddTicks(-1) : value;
        throw new UsageException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_DateInvalid, option, text), Help());
    }

    // ================= Freigaben =================

    private static int Approve(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, ["--bestaetigung", "--bestätigung", "--confirm", "--kommentar", "--comment"], [], 1, 1);
        var monitor = Monitor(context);
        string path = Path.GetFullPath(o.Positional[0]);
        var document = LabelFile.Load(path);
        var approval = monitor.Approve(path, document, o.Value("--bestaetigung", "--bestätigung", "--confirm") ?? "",
            o.Value("--kommentar", "--comment") ?? ProductionStrings.Production_Approval_DefaultMeaning, ProductionSource.CommandLine);
        context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Approved, approval.Name, approval.Hash,
            approval.ApprovedBy, approval.ApprovedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)));
        return CommandLine.ExitOk;
    }

    private static int Revoke(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, ["--bestaetigung", "--bestätigung", "--confirm", "--grund", "--reason"], [], 1, 1);
        var monitor = Monitor(context);
        string target = o.Positional[0];
        string hash = ApiToken.IsHash(target) ? target.ToLowerInvariant() : TemplateHash.OfFile(Path.GetFullPath(target));
        var revoked = monitor.Revoke(hash, o.Value("--bestaetigung", "--bestätigung", "--confirm") ?? "", o.Value("--grund", "--reason") ?? "", ProductionSource.CommandLine);
        if (revoked is null) return Fail(context, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_NotApproved, target));
        context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Revoked, revoked.Name, revoked.Hash));
        return CommandLine.ExitOk;
    }

    private static int Approvals(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, [], ["--alle", "--all"], 0, 0);
        var monitor = Monitor(context);
        var list = monitor.Approvals.Load().Where(a => o.Has("--alle", "--all") || a.IsValid).ToList();
        if (list.Count == 0) context.Output.WriteLine(ProductionStrings.Production_Cli_NoApprovals);
        foreach (var a in list)
            context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, a.IsValid ? ProductionStrings.Production_Cli_ApprovalLine : ProductionStrings.Production_Cli_ApprovalLineRevoked,
                a.Name, TemplateHash.Short(a.Hash), a.ApprovedBy, a.ApprovedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), a.Comment, a.RevokedBy ?? "", a.RevokeReason ?? "")
                + "  [" + SignatureText(a, monitor.Approvals.Trust) + "]");
        if (monitor.Approvals.Trust.Problem is { } problem) context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, problem));
        return CommandLine.ExitOk;
    }

    /// <summary>SEC-008: Stand der Signatur einer Freigabe für die Liste.</summary>
    internal static string SignatureText(Approval approval, ApprovalTrust trust)
    {
        if (approval.Signature is null) return ProductionStrings.Production_Approval_Unsigned;
        if (!trust.HasAnchors) return string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Approval_SignedBy, approval.KeyId);
        return trust.Check(approval) switch
        {
            ApprovalState.Trusted => string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Approval_SignedBy, approval.KeyId),
            ApprovalState.UnknownKey => string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Approval_KeyUnknown, approval.KeyId),
            ApprovalState.Unsigned => ProductionStrings.Production_Approval_Unsigned,
            _ => ProductionStrings.Production_Approval_SignatureInvalid,
        };
    }

    // SEC-008: Freigabeschlüssel des Kontos zeigen bzw. anlegen
    private static int ApprovalKey(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, [], ["--ersetzen", "--replace"], 0, 1);
        string sub = o.Positional.Count > 0 ? o.Positional[0].Trim().ToLowerInvariant() : "zeigen";
        var secrets = Core.Settings.Secrets.PlaketteSecrets.Current;
        var existing = ApprovalSigning.PublicKey(secrets);
        switch (sub)
        {
            case "zeigen" or "show":
                context.Output.WriteLine(existing is null ? ProductionStrings.Production_Cli_KeyNone
                    : string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_KeyShow, ApprovalSigning.KeyId(existing), existing));
                return CommandLine.ExitOk;
            case "anlegen" or "create":
                if (existing is not null && !o.Has("--ersetzen", "--replace")) return Fail(context, ProductionStrings.Production_Cli_KeyExists);
                try
                {
                    var key = ApprovalSigning.CreateKey(secrets);
                    context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_KeyCreated, ApprovalSigning.KeyId(key), key));
                    return CommandLine.ExitOk;
                }
                catch (ProductionException ex)
                {
                    return Fail(context, ex.Message);
                }
            default:
                throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnexpectedArgument, o.Positional[0]), Help());
        }
    }

    private static int Changes(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, [], [], 1, 1);
        var monitor = Monitor(context);
        string path = Path.GetFullPath(o.Positional[0]);
        string? hash = File.Exists(path) ? TemplateHash.OfFile(path) : null;
        var history = TemplateHistory.For(monitor.Log.Read(ct: context.CancellationToken), path, hash);
        if (history.Count == 0) context.Output.WriteLine(ProductionStrings.Production_Cli_NoChanges);
        foreach (var e in history)
        {
            context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_LogLine, e.Sequence,
                e.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ProductionReport.KindName(e.Kind), e.User, ProductionReport.Describe(e), e.Id));
            foreach (var change in e.Changes ?? []) context.Output.WriteLine("    " + TemplateDiff.Describe(change));
        }
        if (hash is not null)
        {
            var approval = monitor.Approvals.Find(hash);
            context.Output.WriteLine(approval is null
                ? string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_CurrentNotApproved, TemplateHash.Short(hash))
                : string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_CurrentApproved, TemplateHash.Short(hash), approval.ApprovedBy,
                    approval.ApprovedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        }
        return CommandLine.ExitOk;
    }

    // ================= Automatisierung =================

    private static readonly string[] JobValueOptions =
        ["--vorlage", "--template", "--vorlagenordner", "--template-folder", "--drucker", "--printer", "--format"];

    private static HotfolderDefinition FromOptions(Options o, string folder) => new()
    {
        Name = Path.GetFileName(folder.TrimEnd('/', '\\')),
        Folder = folder,
        TemplateFolder = o.Value("--vorlagenordner", "--template-folder") is { } t ? Path.GetFullPath(t) : "",
        DefaultTemplate = o.Value("--vorlage", "--template") ?? "",
        Printer = o.Value("--drucker", "--printer") ?? "",
        Format = FormatOption(o.Value("--format")),
        Preview = o.Has("--vorschau", "--preview"),
    };

    private static CommandFileFormat FormatOption(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" or "auto" => CommandFileFormat.Auto,
        "csv" or "text" => CommandFileFormat.Csv,
        "json" => CommandFileFormat.Json,
        "xml" => CommandFileFormat.Xml,
        "job" => CommandFileFormat.Job,
        "oracle" => CommandFileFormat.OracleXml,
        "sap" => CommandFileFormat.SapXml,
        "xml-records" or "xml-datensaetze" => CommandFileFormat.XmlRecords,
        "keyvalue" or "name-wert" => CommandFileFormat.KeyValue,
        var other => throw new UsageException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_FormatUnknown, other), Help()),
    };

    private static int Watch(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, JobValueOptions, ["--einmal", "--once", "--vorschau", "--preview"], 0, 1);
        Monitor(context);
        var settings = SettingsStore.Load(context.SettingsPath, out _);
        var definitions = o.Positional.Count == 1
            ? [FromOptions(o, Path.GetFullPath(o.Positional[0]))]
            : settings.Production.Hotfolders.Where(h => h.Enabled && h.Folder.Length > 0).ToList();
        if (definitions.Count == 0) return Fail(context, ProductionStrings.Production_Cli_NoHotfolders);
        var hotfolders = definitions.Select(d => new Hotfolder(d, () => SettingsStore.Load(context.SettingsPath, out _), context.Clock, context.Platform)).ToList();
        if (o.Has("--einmal", "--once"))
        {
            int failed = 0;
            foreach (var hotfolder in hotfolders)
            {
                Task.Run(() => hotfolder.ProcessPendingAsync(waitUntilStable: false, context.CancellationToken)).GetAwaiter().GetResult();
                var status = hotfolder.Status;
                failed += status.Failed;
                context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_WatchOnce, hotfolder.Name, status.Processed, status.Failed));
                if (status.LastMessage is { } message) (status.LastSuccess ? context.Output : context.Error).WriteLine("  " + message);
            }
            return failed == 0 ? CommandLine.ExitOk : CommandLine.ExitError;
        }
        foreach (var hotfolder in hotfolders)
        {
            hotfolder.StatusChanged += s =>
            {
                if (s.LastMessage is { } message) context.Output.WriteLine(s.Name + ": " + message);
            };
            hotfolder.Start();
            if (!hotfolder.Status.Running) return Fail(context, hotfolder.Status.LastMessage ?? "");
            context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Watching, hotfolder.Name, hotfolder.Definition.ResolvedFolder));
        }
        WaitForCancel(context);
        foreach (var hotfolder in hotfolders) hotfolder.StopAsync().GetAwaiter().GetResult();
        return CommandLine.ExitOk;
    }

    private static int Serve(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, ["--port"], [], 0, 0);
        Monitor(context);
        var settings = SettingsStore.Load(context.SettingsPath, out _);
        var api = settings.Production.Api;
        if (o.Value("--port") is { } portText) api = api with { Port = Count(portText, "--port", 65535) };
        var hotfolders = settings.Production.Hotfolders.Where(h => h.Enabled && h.Folder.Length > 0)
            .Select(d => new Hotfolder(d, () => SettingsStore.Load(context.SettingsPath, out _), context.Clock, context.Platform)).ToList();
        PrintApiServer? server = null;
        if (api.Enabled || o.Value("--port") is not null)
        {
            server = new PrintApiServer(new PrintApiOptions { Api = api, Settings = () => SettingsStore.Load(context.SettingsPath, out _), Clock = context.Clock, Platform = context.Platform, Version = AppInfo.Version });
            server.Start();
            context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_Started, server.Port,
                server.Binding == ApiBinding.Lan ? ProductionStrings.Production_Api_BindingLan : ProductionStrings.Production_Api_BindingLocal));
        }
        foreach (var hotfolder in hotfolders)
        {
            hotfolder.StatusChanged += s =>
            {
                if (s.LastMessage is { } message) context.Output.WriteLine(s.Name + ": " + message);
            };
            hotfolder.Start();
            context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Watching, hotfolder.Name, hotfolder.Definition.ResolvedFolder));
        }
        if (server is null && hotfolders.Count == 0) return Fail(context, ProductionStrings.Production_Cli_NothingToServe);
        WaitForCancel(context);
        foreach (var hotfolder in hotfolders) hotfolder.StopAsync().GetAwaiter().GetResult();
        server?.StopAsync().GetAwaiter().GetResult();
        return CommandLine.ExitOk;
    }

    private static int RunFile(string command, IReadOnlyList<string> args, CliContext context)
    {
        var o = Options.Parse(args, command, JobValueOptions, ["--vorschau", "--preview"], 1, 1);
        Monitor(context);
        string file = Path.GetFullPath(o.Positional[0]);
        if (!File.Exists(file)) return Fail(context, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_FileMissing, file));
        if (new FileInfo(file).Length > CommandFiles.MaxBytes)
            return Fail(context, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Command_TooLarge, CommandFiles.MaxBytes / (1024 * 1024)));
        var jobs = CommandFiles.Parse(CommandFiles.Decode(File.ReadAllBytes(file)), file, FormatOption(o.Value("--format")), null, context.CancellationToken);
        string folder = Path.GetDirectoryName(file)!;
        var runner = new JobRunner(new JobRunnerOptions
        {
            TemplateFolder = o.Value("--vorlagenordner", "--template-folder") is { } t ? Path.GetFullPath(t) : folder,
            DefaultTemplate = o.Value("--vorlage", "--template"),
            DefaultPrinter = o.Value("--drucker", "--printer"),
            Settings = SettingsStore.Load(context.SettingsPath, out _),
            OutputFolder = folder,
            Preview = o.Has("--vorschau", "--preview"),
            Source = ProductionSource.CommandLine,
            Trigger = Path.GetFileName(file),
            DataFile = file,
            Clock = context.Clock,
            Platform = context.Platform,
        });
        var outcomes = Task.Run(() => runner.RunAsync(jobs, context.CancellationToken)).GetAwaiter().GetResult();
        foreach (var outcome in outcomes)
        {
            if (outcome.Success) context.Output.WriteLine(outcome.Job.Location.Length > 0 ? outcome.Job.Location + ": " + outcome.Message : outcome.Message);
            else context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, outcome.Message));
        }
        if (outcomes.Count == 0) return Fail(context, ProductionStrings.Production_Hotfolder_NoJobs);
        return outcomes.All(x => x.Success) ? CommandLine.ExitOk : CommandLine.ExitError;
    }

    private static int Token(string command, IReadOnlyList<string> args, CliContext context)
    {
        Options.Parse(args, command, [], [], 0, 0);
        string token = ApiToken.Create();
        var settings = SettingsStore.Load(context.SettingsPath, out var problem);
        if (problem is not null) return Fail(context, problem);
        var changed = settings with { Production = settings.Production with { Api = settings.Production.Api with { TokenHash = ApiToken.Hash(token) } } };
        if (!SettingsStore.TrySave(changed, out var error, context.SettingsPath)) return Fail(context, error ?? "");
        context.Output.WriteLine(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_TokenCreated, token));
        return CommandLine.ExitOk;
    }

    // ================= gemeinsam =================

    /// <summary>Der Monitor dieses Laufs (aus den Einstellungen, von <see cref="ProductionCli.Install"/> gesetzt) bzw. einer nur zum Lesen.</summary>
    private static ProductionMonitor Monitor(CliContext context)
    {
        if (ProductionMonitor.Current is { } current) return current;
        var settings = SettingsStore.Load(context.SettingsPath, out _);
        return new ProductionMonitor(settings.Production.WithPolicyKeys(context.Layers ?? Services.Options.SystemSettings.Layers), context.Clock);
    }

    private static void WaitForCancel(CliContext context)
    {
        try { Task.Delay(Timeout.Infinite, context.CancellationToken).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
    }

    private static int Count(string text, string option, int max = int.MaxValue)
    {
        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= max) return n;
        throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_NumberOutOfRange, option, text, 1, max), Help());
    }

    private static int Fail(CliContext context, string message)
    {
        context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, message));
        return CommandLine.ExitError;
    }

    /// <summary>Optionen eines Befehls: bekannte mit Wert, bekannte Schalter, Zahl der übrigen Argumente.</summary>
    private sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Positional { get; } = [];

        public static Options Parse(IReadOnlyList<string> args, string command, string[] valued, string[] flags, int min, int max)
        {
            var o = new Options();
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i].Trim();
                if (arg.Length == 0) continue;
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    o.Positional.Add(arg);
                    continue;
                }
                string name = arg;
                string? value = null;
                int eq = arg.IndexOf('=', StringComparison.Ordinal);
                if (eq > 2)
                {
                    name = arg[..eq];
                    value = arg[(eq + 1)..];
                }
                if (flags.Contains(name, StringComparer.OrdinalIgnoreCase) && value is null)
                {
                    o._flags.Add(name);
                    continue;
                }
                if (!valued.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnknownOption, name, command), Help());
                if (value is null)
                {
                    if (i + 1 >= args.Count || args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal))
                        throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_MissingValue, name), Help());
                    value = args[++i];
                }
                if (!o._values.TryAdd(name, value)) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_DuplicateOption, name), Help());
            }
            if (o.Positional.Count < min) throw new UsageException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_ArgumentMissing, command), Help());
            if (o.Positional.Count > max) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnexpectedArgument, o.Positional[max]), Help());
            return o;
        }

        public string? Value(params string[] names)
        {
            foreach (var name in names)
                if (_values.TryGetValue(name, out var value)) return value;
            return null;
        }

        public bool Has(params string[] names) => names.Any(_flags.Contains);
    }
}

/// <summary>
/// Produktion für einen Lauf der Befehlszeile: <c>--nur-lesen</c>/<c>--read-only</c> an beliebiger Stelle, Monitor aus den
/// Einstellungen (Protokoll, Freigabesperre), nach dem Lauf der alte Monitor zurück.
/// </summary>
internal static class ProductionCli
{
    /// <summary>Die Schalter für den Nur-lesen-Modus.</summary>
    internal static readonly string[] ReadOnlyWords = ["--nur-lesen", "--read-only"];

    /// <summary>
    /// Nimmt <c>--nur-lesen</c> aus den Argumenten und setzt den Monitor: mit <see cref="CliContext.Production"/> aus den
    /// Einstellungen, sonst nur für den Nur-lesen-Modus (ohne Protokoll).
    /// </summary>
    public static IDisposable Install(ref string[] args, CliContext context)
    {
        bool readOnly = args.Any(a => ReadOnlyWords.Contains(a.Trim(), StringComparer.OrdinalIgnoreCase));
        if (readOnly) args = args.Where(a => !ReadOnlyWords.Contains(a.Trim(), StringComparer.OrdinalIgnoreCase)).ToArray();
        // Zusammenführung B14/B19: die Betriebsart „Nur lesen“ (Einstellung oder Richtlinie) ist derselbe Modus (nur Befehle,
        // die an einen Drucker senden, brauchen ihn)
        if (!readOnly && args.Length > 0 && args[0].Trim().ToLowerInvariant() is "drucken" or "print" or "ablegen" or "store" or "nachdrucken" or "reprint")
            readOnly = Batch.B14Commands.Settings(context).OperatorMode == Core.Library.OperatorMode.ReadOnly;
        ProductionMonitor? monitor = null;
        if (context.Production)
        {
            var production = SettingsStore.Load(context.SettingsPath, out _).Production.WithPolicyKeys(context.Layers ?? Services.Options.SystemSettings.Layers);
            monitor = new ProductionMonitor(readOnly ? production with { ReadOnly = true } : production, context.Clock);
        }
        else if (readOnly)
        {
            monitor = new ProductionMonitor(new ProductionSettings { LogEnabled = false, ReadOnly = true }, context.Clock);
        }
        if (monitor is null) return new Restore(null, false);
        return new Restore(ProductionMonitor.Use(monitor), true);
    }

    private sealed class Restore(ProductionMonitor? previous, bool active) : IDisposable
    {
        public void Dispose()
        {
            if (active) ProductionMonitor.Use(previous);
        }
    }
}
