// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing.Languages.BrotherPt;

/// <summary>
/// Spezifikation 0.3 §7 C17 („P-touch direkt über USB, am Spooler vorbei“): Wann der direkte Weg gilt, Statusabfrage
/// <c>ESC i S</c> mit der 32-Byte-Antwort aus dem Handbuch (§4, Tabellen (1)–(9)), Bandprüfung vor dem Senden, Seite für
/// Seite mit „Printing completed“ (§5.1), Fehler während des Drucks (§5.2), klare Meldungen ohne Rückfall auf die
/// Warteschlange. Alles über das Test-Doppel <see cref="FakeUsbPrinter"/> – nie an ein echtes Gerät.
/// </summary>
public sealed class BrotherPtUsbTests
{
    private static readonly IClock Clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(1)));

    private static readonly BrotherPtUsb.Timeouts Short = new(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(300));

    private static PrinterDefinition Queue(string name = "Brother PT-P710BT") =>
        new("pt", name, PrinterKind.System, name) { Language = PrinterLanguage.BrotherPt, ProfileId = "brother-pt-p710bt" };

    private static byte[] Bytes(string name) => PrinterLanguages.WriteJob(C14Documents.Get(name).Job(), Clock, PrinterLanguage.BrotherPt);

    private static Task<PrintResult> PrintAsync(FakeUsbPlatform platform, string name = "tape12", PrinterDefinition? printer = null) =>
        new PrintService(Clock, () => platform).PrintAsync(C14Documents.Get(name).Job(), printer ?? Queue(), CancellationToken.None);

    // ================= Statusmeldung (Handbuch §4) =================

    [Fact]
    public void Statusmeldung_wird_nach_dem_Handbuch_gelesen()
    {
        // Von Hand nach §4: Kopf 80h 20h „B“ „0“, Byte 10 = 12 (mm), Byte 11 = 01h (laminiert), Byte 18 = 00h (Antwort),
        // Byte 24 = 01h (weiß), Byte 25 = 08h (schwarz)
        var status = BrotherPtStatus.TryParse(FakeUsbPrinter.Status(0x00, 12, 0x01, tapeColor: 0x01, textColor: 0x08));
        Assert.NotNull(status);
        Assert.Equal(BrotherPtStatusType.Reply, status.StatusType);
        Assert.Equal(12, status.MediaWidthMm);
        Assert.Equal("12-mm-Band", status.TapeName);
        Assert.Equal("laminiert", status.MediaTypeName);
        Assert.Equal("weiß", status.TapeColorName);
        Assert.Equal("schwarz", status.TextColorName);
        Assert.Empty(status.Problems);
        Assert.Equal(PrinterState.Ready, status.ToPrinterStatus().State);
        Assert.StartsWith("80204230", status.ToPrinterStatus().Raw, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x01, 0x00, "kein Band eingelegt")]
    [InlineData(0x04, 0x00, "Schneidwerk blockiert")]
    [InlineData(0x08, 0x00, "Akku bzw. Batterien schwach")]
    [InlineData(0x40, 0x00, "falsches Netzteil (Spannung zu hoch)")]
    [InlineData(0x00, 0x01, "falsches Band – Band wechseln")]
    [InlineData(0x00, 0x10, "Deckel offen")]
    [InlineData(0x00, 0x20, "überhitzt")]
    [InlineData(0x02, 0x80, "Fehlercode 02h 80h")]
    public void Fehlerbits_der_Tabellen_1_und_2_werden_Befunde(byte error1, byte error2, string expected)
    {
        var status = BrotherPtStatus.TryParse(FakeUsbPrinter.Status(0x00, 12, error1: error1, error2: error2))!;
        Assert.Contains(expected, status.Problems);
        Assert.Equal(PrinterState.Error, status.ToPrinterStatus().State);
        Assert.Contains(expected, status.ToPrinterStatus().Summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x00, 0, "kein Band eingelegt")]
    [InlineData(0xFF, 12, "Band nicht unterstützt")]
    public void Kein_oder_unpassendes_Band_ist_ein_Befund(byte media, int width, string expected)
    {
        var status = BrotherPtStatus.TryParse(FakeUsbPrinter.Status(0x00, width, media))!;
        Assert.Contains(expected, status.Problems);
    }

    [Theory]
    [InlineData(0x01, "weiß")]
    [InlineData(0x03, "transparent")]
    [InlineData(0x09, "transparent (weiße Schrift)")]
    [InlineData(0x20, "weiß, matt")]
    [InlineData(0x24, "silber, satiniert")]
    [InlineData(0x40, "orange, fluoreszierend")]
    [InlineData(0x30, "blau")]
    [InlineData(0x70, "weiß (Schrumpfschlauch)")]
    [InlineData(0x91, "gelb (Flexi-Band)")]
    [InlineData(0xF1, "Schablonenband")]
    [InlineData(0x77, "unbekannt (77h)")]
    public void Bandfarben_aus_Tabelle_8(byte id, string expected) =>
        Assert.Equal(expected, BrotherPtStatus.TryParse(FakeUsbPrinter.Status(0x00, tapeColor: id))!.TapeColorName);

    [Fact]
    public void Nur_32_Bytes_mit_dem_Kopf_des_Handbuchs_sind_eine_Statusmeldung()
    {
        var good = FakeUsbPrinter.Status(0x00);
        Assert.NotNull(BrotherPtStatus.TryParse(good));
        Assert.Null(BrotherPtStatus.TryParse(good.AsSpan(0, 31)));
        var bad = (byte[])good.Clone();
        bad[2] = (byte)'C';
        Assert.Null(BrotherPtStatus.TryParse(bad));
        // Anfrage: 100 × 00h, ESC @, ESC i S (§2.1 (1), §4)
        Assert.Equal([.. new byte[100], 0x1B, 0x40, 0x1B, 0x69, 0x53], BrotherPtStatus.Request());
    }

    [Theory]
    [InlineData(0x02, 0x00, 0x00, "Fehler beim Drucken")]
    [InlineData(0x02, 0x04, 0x00, "Schneidwerk blockiert")]
    [InlineData(0x04, 0x00, 0x00, "Drucker wurde ausgeschaltet")]
    public void Meldungen_waehrend_des_Drucks(byte type, byte error1, byte error2, string expected)
    {
        var status = BrotherPtStatus.TryParse(FakeUsbPrinter.Status(type, error1: error1, error2: error2))!;
        Assert.Equal(expected, Assert.Single(status.Problems));
    }

    // ================= Auftrag zerlegen =================

    [Theory]
    [MemberData(nameof(C14Documents.Names), MemberType = typeof(C14Documents))]
    public void Auftrag_wird_in_die_Seiten_des_Erzeugers_zerlegt(string name)
    {
        var bytes = Bytes(name);
        var job = BrotherPtUsb.JobScan.Scan(bytes);
        var reader = BrotherPtReferenceReader.Read(bytes);
        Assert.Equal(reader.Pages.Count, job.Pages.Count);
        Assert.Equal(bytes.Length, job.Pages.Sum(p => p.Length));
        Assert.Equal(0, job.Pages[0].Start);
        Assert.All(job.Pages, p => Assert.Contains(bytes[p.Start + p.Length - 1], new byte[] { 0x0C, 0x1A }));
        Assert.Equal(BrotherPtMedia.All.Single(t => t.NominalMm == C14Documents.Get(name).Document.Labels[0].Setup.HeightMm).WidthCode, job.WidthCode);
    }

    [Fact]
    public void Fremde_Daten_gehen_als_eine_Seite_ohne_Bandbreite()
    {
        var job = BrotherPtUsb.JobScan.Scan("^XA^XZ"u8.ToArray());
        Assert.Equal(new BrotherPtUsb.JobScan.Page(0, 6), Assert.Single(job.Pages));
        Assert.Null(job.WidthCode);
    }

    // ================= Wann der direkte Weg gilt =================

    [Theory]
    [InlineData("USB001", "USB001")]
    [InlineData("usb002", "USB002")]
    [InlineData("COM3:,USB004", "USB004")]
    [InlineData("COM3:", null)]
    [InlineData("WSD-1234", null)]
    [InlineData("USB", null)]
    [InlineData(null, null)]
    public void USB_Anschluss_der_Warteschlange(string? ports, string? expected) => Assert.Equal(expected, BrotherPtUsb.UsbPort(ports));

    [Fact]
    public void Direkter_Weg_nur_fuer_P_touch_an_einer_Warteschlange_auf_USB()
    {
        var platform = new FakeUsbPlatform();
        Assert.NotNull(BrotherPtUsb.Find(Queue(), null, platform));
        Assert.NotNull(BrotherPtUsb.Find(Queue(), PrinterLanguage.BrotherPt, platform));
        Assert.Equal("USB001", BrotherPtUsb.Find(Queue(), null, platform)!.Port);
        // Schalter aus, andere Sprache, andere Art, Anschluss kein USB, Plattform ohne direkten Zugang
        Assert.Null(BrotherPtUsb.Find(Queue() with { DirectUsb = false }, null, platform));
        Assert.Null(BrotherPtUsb.Find(Queue() with { Language = PrinterLanguage.Zpl }, PrinterLanguage.BrotherPt, platform));
        Assert.Null(BrotherPtUsb.Find(Queue(), PrinterLanguage.Zpl, platform));
        Assert.Null(BrotherPtUsb.Find(Queue() with { Kind = PrinterKind.Network, Address = "127.0.0.1" }, null, platform));
        platform.Ports["Brother PT-P710BT"] = "COM4:";
        Assert.Null(BrotherPtUsb.Find(Queue(), null, platform));
        Assert.Null(BrotherPtUsb.Find(Queue(), null, new UnsupportedPlatform("Test")));
        // Standard an: nicht gespeichert (null), aus = false
        Assert.True(BrotherPtUsb.Enabled(Queue()));
        Assert.False(BrotherPtUsb.Enabled(Queue() with { DirectUsb = false }));
        Assert.NotEqual(Queue(), Queue() with { DirectUsb = false });
    }

    // ================= Drucken über den Druckdienst von Plakette =================

    [Fact]
    public async Task Druck_geht_direkt_an_das_Geraet_mit_genau_den_Bytes_des_Erzeugers()
    {
        var platform = new FakeUsbPlatform();
        var result = await PrintAsync(platform, "several");
        Assert.True(result.Success, result.Message);
        Assert.Equal(PrinterState.Ready, result.PrinterState);
        Assert.Equal(3, result.LabelCount);
        Assert.Equal(0, platform.RawCalls);
        Assert.Equal(FakeUsbPlatform.DevicePath, Assert.Single(platform.Opened).Path);
        Assert.Equal(0, platform.Printer.OpenConnections);
        // Erst die Statusabfrage, dann genau die Bytes des Erzeugers; Seite für Seite erst nach „Printing completed“
        var request = BrotherPtStatus.Request();
        Assert.Equal([.. request, .. Bytes("several")], platform.Printer.Written);
        Assert.Equal(1, platform.Printer.Requests);
        Assert.Equal(3, platform.Printer.Pages);
        Assert.False(platform.Printer.WroteBeforeCompletionRead);
    }

    [Fact]
    public async Task Falsches_Band_sendet_nichts_und_nennt_beide_Breiten()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.WidthMm = 24;
        var result = await PrintAsync(platform);
        Assert.False(result.Success);
        Assert.Contains("liegt ein 24-mm-Band, das Etikett braucht aber ein 12-mm-Band", result.Message, StringComparison.Ordinal);
        Assert.Equal(BrotherPtStatus.Request(), platform.Printer.Written);
        Assert.Equal(0, platform.Printer.Pages);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Fehler_vor_dem_Druck_sendet_nichts()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.Error2 = 0x10;
        var result = await PrintAsync(platform);
        Assert.False(result.Success);
        Assert.Contains("„Brother PT-P710BT“ meldet: Deckel offen. Es wurde nichts gedruckt.", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.Printer.Pages);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Fehler_waehrend_des_Drucks_beendet_den_Auftrag_und_wird_gemeldet()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.PageReply = FakePageReply.Error;
        platform.Printer.PageError1 = 0x04;
        var result = await PrintAsync(platform, "several");
        // Gesendet, aber nicht gedruckt: Zustand Fehler mit dem Grund; keine weitere Seite (§5.2)
        Assert.True(result.Success, result.Message);
        Assert.Equal(PrinterState.Error, result.PrinterState);
        Assert.Contains("Schneidwerk blockiert", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, platform.Printer.Pages);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Ohne_Abschlussmeldung_ist_der_Druck_nicht_bestaetigt()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.PageReply = FakePageReply.Silent;
        var target = BrotherPtUsb.Find(Queue(), null, platform)!;
        var status = await BrotherPtUsb.SendAsync(target, Queue(), Bytes("several"), Short, CancellationToken.None);
        Assert.Equal(PrinterState.Unknown, status.State);
        // Wie eine Warteschlange: die übrigen Seiten gehen trotzdem
        Assert.Equal(3, platform.Printer.Pages);
        var shown = PrintGate.WithStatus(new PrintResult(true, "Gesendet.", 3, 1), status);
        Assert.Contains(PrintStrings.Print_Service_StatusUnknown, shown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keine_Antwort_auf_die_Statusabfrage_sendet_nichts()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.Answers = false;
        var target = BrotherPtUsb.Find(Queue(), null, platform)!;
        var ex = await Assert.ThrowsAsync<IOException>(() => BrotherPtUsb.SendAsync(target, Queue(), Bytes("tape12"), Short, CancellationToken.None));
        Assert.Equal("Der P-touch-Drucker „Brother PT-P710BT“ hat auf die Statusabfrage über USB nicht geantwortet. Ist er eingeschaltet? Es wurde nichts gedruckt.", ex.Message);
        Assert.Equal(0, platform.Printer.Pages);
        Assert.Equal(0, platform.Printer.OpenConnections);
    }

    [Fact]
    public async Task Unlesbare_Antwort_wird_mit_den_Bytes_gemeldet()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.Garbage = [0x41, 0x42, 0x43, 0x44, 0x45];
        var target = BrotherPtUsb.Find(Queue(), null, platform)!;
        var ex = await Assert.ThrowsAsync<IOException>(() => BrotherPtUsb.SendAsync(target, Queue(), Bytes("tape12"), Short, CancellationToken.None));
        Assert.Contains("nicht lesen kann (41", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.Printer.Pages);
    }

    [Fact]
    public async Task Antwort_hinter_alten_Meldungen_wird_gefunden()
    {
        // Eine liegengebliebene Meldung (Phasenwechsel) und Bytes davor stören die Abfrage nicht
        var platform = new FakeUsbPlatform();
        using (var connection = platform.Printer.Connect())
            await connection.WriteAsync(new byte[] { 0x0C }, CancellationToken.None);
        var result = await PrintAsync(platform);
        Assert.True(result.Success, result.Message);
        Assert.Equal(PrinterState.Ready, result.PrinterState);
    }

    [Fact]
    public async Task Geraet_fehlt_am_Anschluss_kein_Rueckfall_auf_die_Warteschlange()
    {
        var platform = new FakeUsbPlatform();
        platform.Devices.Clear();
        var result = await PrintAsync(platform);
        Assert.False(result.Success);
        Assert.Contains("wurde am USB-Anschluss USB001 nicht gefunden", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Unbekanntes_Geraet_am_Anschluss_wird_nicht_geoeffnet()
    {
        var platform = new FakeUsbPlatform();
        platform.Devices[0] = platform.Devices[0] with { ProductId = 0x2062 };
        var result = await PrintAsync(platform);
        Assert.False(result.Success);
        Assert.Contains("(Hersteller 04F9, Produkt 2062)", result.Message, StringComparison.Ordinal);
        Assert.Empty(platform.Opened);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Belegtes_Geraet_meldet_klar()
    {
        var platform = new FakeUsbPlatform { OpenFailure = new IOException("Zugriff verweigert (5)") };
        var result = await PrintAsync(platform);
        Assert.False(result.Success);
        Assert.Contains("am USB-Anschluss USB001 lässt sich nicht öffnen: Zugriff verweigert (5)", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.RawCalls);
    }

    [Fact]
    public async Task Schalter_aus_druckt_ueber_die_Warteschlange()
    {
        var platform = new FakeUsbPlatform();
        var result = await PrintAsync(platform, printer: Queue() with { DirectUsb = false });
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, platform.RawCalls);
        Assert.Empty(platform.Opened);
    }

    [Fact]
    public async Task Abbruch_mitten_im_Auftrag_setzt_den_Drucker_zurueck()
    {
        var platform = new FakeUsbPlatform();
        using var cancel = new CancellationTokenSource();
        platform.Printer.BeforePage = page =>
        {
            if (page == 2) cancel.Cancel();
        };
        var target = BrotherPtUsb.Find(Queue(), null, platform)!;
        // Eine Seite ist gedruckt: Der Abbruch ist „nach Sendebeginn“
        await Assert.ThrowsAsync<SendCanceledException>(() => BrotherPtUsb.SendAsync(target, Queue(), Bytes("several"), Short, cancel.Token));
        // Seite 2 brach mitten im Schreiben ab: Invalidate und Initialize verwerfen sie (Handbuch §4 „NULL“)
        Assert.Equal(1, platform.Printer.Pages);
        Assert.Equal(1, platform.Printer.Resets);
        Assert.Equal(0, platform.Printer.OpenConnections);
    }

    [Fact]
    public async Task Abbruch_nach_einer_ganzen_Seite_sendet_nichts_mehr()
    {
        // Seite 1 ist vollständig gesendet und wird gedruckt; während des Wartens auf ihre Meldung kommt der Abbruch –
        // keine weitere Seite und kein Befehl, solange der Drucker druckt (Handbuch §1 (3), Hinweis)
        var platform = new FakeUsbPlatform();
        using var cancel = new CancellationTokenSource();
        platform.Printer.AfterPage = page =>
        {
            if (page == 1) cancel.Cancel();
        };
        var target = BrotherPtUsb.Find(Queue(), null, platform)!;
        // Eine Seite ist gedruckt: Der Abbruch ist „nach Sendebeginn“
        await Assert.ThrowsAsync<SendCanceledException>(() => BrotherPtUsb.SendAsync(target, Queue(), Bytes("several"), Short, cancel.Token));
        Assert.Equal(1, platform.Printer.Pages);
        Assert.Equal(0, platform.Printer.Resets);
        Assert.Equal(0, platform.Printer.OpenConnections);
    }

    // ================= Drucker abfragen =================

    [Fact]
    public async Task Abfrage_meldet_Band_Farben_und_Zustand()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.WidthMm = 24;
        platform.Printer.TapeColor = 0x06;
        var report = await BrotherPtUsb.QueryAsync(Queue(), platform, CancellationToken.None);
        Assert.False(report.HasProblems);
        Assert.Equal(24, report.TapeMm);
        Assert.Equal("Direkt über USB (USB001, PT-P710BT)" + Environment.NewLine + "Band: 24-mm-Band, laminiert; Bandfarbe gelb, Schriftfarbe schwarz"
            + Environment.NewLine + "Bereit", report.Text);
        // Nur die Abfrage, nichts gedruckt
        Assert.Equal(BrotherPtStatus.Request(), platform.Printer.Written);
    }

    [Fact]
    public async Task Abfrage_mit_Fehler_zeigt_ihn()
    {
        var platform = new FakeUsbPlatform();
        platform.Printer.Error1 = 0x01;
        platform.Printer.WidthMm = 0;
        platform.Printer.MediaType = 0x00;
        var report = await BrotherPtUsb.QueryAsync(Queue(), platform, CancellationToken.None);
        Assert.True(report.HasProblems);
        Assert.Null(report.TapeMm);
        Assert.EndsWith("kein Band eingelegt", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Abfrage_ohne_direkten_Weg_sagt_warum()
    {
        var platform = new FakeUsbPlatform();
        var ex = await Assert.ThrowsAsync<IOException>(() => BrotherPtUsb.QueryAsync(Queue() with { DirectUsb = false }, platform, CancellationToken.None));
        Assert.Contains("„Direkt über USB senden“ ausgeschaltet", ex.Message, StringComparison.Ordinal);
        ex = await Assert.ThrowsAsync<IOException>(() => BrotherPtUsb.QueryAsync(Queue(), new UnsupportedPlatform("Test"), CancellationToken.None));
        Assert.Contains("nur unter Windows", ex.Message, StringComparison.Ordinal);
        platform.Ports["Brother PT-P710BT"] = "BTH:";
        ex = await Assert.ThrowsAsync<IOException>(() => BrotherPtUsb.QueryAsync(Queue(), platform, CancellationToken.None));
        Assert.Contains("hängt an keinem USB-Anschluss (Anschluss: BTH:)", ex.Message, StringComparison.Ordinal);
        Assert.Empty(platform.Opened);
    }

    [Fact]
    public void Texte_der_neuen_Meldungen_gibt_es_in_allen_Sprachen()
    {
        // LocalizationTests prüft Schlüssel und Platzhalter je Familie; hier nur, dass die Meldung zum falschen Band beide Breiten nennt
        foreach (var culture in new[] { "en", "de", "es", "fr", "zh-Hans" })
        {
            var text = PtRasterStrings.ResourceManager.GetString(nameof(PtRasterStrings.PtRaster_Usb_WrongTape), System.Globalization.CultureInfo.GetCultureInfo(culture));
            Assert.NotNull(text);
            Assert.Contains("{1}", text, StringComparison.Ordinal);
            Assert.Contains("{2}", text, StringComparison.Ordinal);
        }
    }
}
