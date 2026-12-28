using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class WhatsAppExportTests
{
    private const string Android = """
        12/03/2026, 21:10 - I messaggi e le chiamate sono protetti con la crittografia end-to-end.
        12/03/2026, 21:14 - Luca: Domani ho il dentista a Torino alle nove
        12/03/2026, 21:15 - Marco: Io abito a Milano e lavoro in banca da dieci anni
        12/03/2026, 21:16 - Luca: Ricordati che sono vegetariano
        e preferisco il caffè senza zucchero
        12/03/2026, 21:17 - Luca: <Media omessi>
        12/03/2026, 21:18 - Luca: ok
        """;

    private const string Ios = "\u200e[12/03/26, 21:14:05] Luca: Sto lavorando al progetto Twin da qualche mese\n[12/03/26, 21:15:00] Marco: Bravo, io invece cambio lavoro\n\u200e[12/03/26, 21:15:30] Luca: \u200eimmagine omessa\n[12/03/26, 9:16:00 PM] Luca: Tifo il Torino da quando ero bambino";

    [Fact]
    public void Only_my_messages_are_kept_and_the_other_persons_are_not()
    {
        var text = ChatExportParser.ExtractWhatsApp(Android, "Luca");

        Assert.Contains("Domani ho il dentista a Torino alle nove", text);
        Assert.DoesNotContain("Milano", text);
        Assert.DoesNotContain("banca", text);
    }

    [Fact]
    public void A_message_on_several_lines_stays_together()
    {
        var text = ChatExportParser.ExtractWhatsApp(Android, "Luca");

        Assert.Contains("Ricordati che sono vegetariano e preferisco il caffè senza zucchero", text);
    }

    [Fact]
    public void System_lines_media_placeholders_and_very_short_messages_are_dropped()
    {
        var text = ChatExportParser.ExtractWhatsApp(Android, "Luca");

        Assert.DoesNotContain("crittografia", text);
        Assert.DoesNotContain("Media", text);
        Assert.DoesNotContain("ok", text.Split("\n\n"));
    }

    [Fact]
    public void The_iphone_format_with_brackets_seconds_and_invisible_marks_works()
    {
        var text = ChatExportParser.ExtractWhatsApp(Ios, "luca");

        Assert.Contains("Sto lavorando al progetto Twin", text);
        Assert.Contains("Tifo il Torino", text);
        Assert.DoesNotContain("cambio lavoro", text);
        Assert.DoesNotContain("immagine", text);
    }

    [Fact]
    public void A_wrong_name_is_refused_and_the_names_found_are_listed()
    {
        var ex = Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractWhatsApp(Android, "Giovanni"));

        Assert.Contains("Luca", ex.Message);
        Assert.Contains("Marco", ex.Message);
    }

    [Fact]
    public void No_name_given_lists_the_names_found()
    {
        var ex = Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractWhatsApp(Android, null));

        Assert.Contains("Luca", ex.Message);
    }

    [Fact]
    public void Text_that_is_not_a_whatsapp_export_is_refused()
    {
        var ex = Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractWhatsApp("Just a markdown note.\n\nNothing else.", "Luca"));

        Assert.Contains("WhatsApp", ex.Message);
    }

    [Fact]
    public void The_kind_is_known_to_the_generic_entry_point_without_needing_json()
    {
        var text = ChatExportParser.ExtractUserText("whatsapp", Android, "Luca");

        Assert.Contains("dentista", text);
    }

    [Fact]
    public void A_colon_in_the_message_does_not_confuse_the_name()
    {
        var text = ChatExportParser.ExtractWhatsApp("12/03/2026, 21:14 - Luca: Appuntamento alle 9:30, ricordati: portare i documenti", "Luca");

        Assert.Contains("Appuntamento alle 9:30, ricordati: portare i documenti", text);
    }
}
