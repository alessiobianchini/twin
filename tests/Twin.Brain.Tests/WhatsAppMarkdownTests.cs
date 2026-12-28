using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

/// <summary>The Markdown form some WhatsApp export tools write: "[2:03 PM] **Name:** text" under "## date" headings.</summary>
public class WhatsAppMarkdownTests
{
    private const string Export = """
        # WhatsApp Chat Export: Marco Rossi
        Export date: December 22, 2026 at 4:46 PM

        ---

        ## January 8, 2025

        [2:03 PM] __[Call]__

        ---

        ## April 29, 2026

        [7:52 PM] **You:** [Voice message]

        [8:02 PM] **Marco Rossi:** Io abito a Milano e lavoro in banca

        [8:03 PM] **You:** Va bene grazie!

        [8:04 PM] **You:** [Image] Questa è la mia nuova scrivania
        seconda riga dello stesso messaggio

        [8:05 PM] **You:** _You deleted this message_

        [8:06 PM] **You:**
        > _Marco Rossi: Io abito a Milano e lavoro in banca_
        Tu invece sei di Torino?

        [8:07 PM] **Marco Rossi:** [Forwarded] https://example.org/x
        """;

    [Fact]
    public void My_messages_are_found_without_saying_who_i_am_because_the_export_calls_me_You()
    {
        var mine = ChatExportParser.WhatsAppMessages(Export, me: null);

        Assert.Equal(
            ["Va bene grazie!", "Questa è la mia nuova scrivania seconda riga dello stesso messaggio", "Tu invece sei di Torino?"],
            mine);
    }

    [Fact]
    public void Voice_messages_deleted_messages_calls_and_the_quoted_text_are_not_mine()
    {
        var mine = string.Join("\n", ChatExportParser.WhatsAppMessages(Export, "You"));

        Assert.DoesNotContain("Voice", mine);
        Assert.DoesNotContain("deleted", mine);
        Assert.DoesNotContain("Call", mine);
        Assert.DoesNotContain("Milano", mine);
        Assert.DoesNotContain("banca", mine);
    }

    [Fact]
    public void The_other_person_can_be_named_and_is_then_the_one_kept()
    {
        var theirs = ChatExportParser.WhatsAppMessages(Export, "Marco Rossi");

        Assert.Contains("Io abito a Milano e lavoro in banca", theirs);
        Assert.DoesNotContain("Va bene grazie!", theirs);
    }

    [Fact]
    public void The_text_extraction_for_import_keeps_only_long_enough_messages_of_mine()
    {
        var text = ChatExportParser.ExtractWhatsApp(Export, null);

        Assert.Contains("Questa è la mia nuova scrivania", text);
        Assert.DoesNotContain("Va bene grazie!", text);
        Assert.DoesNotContain("Milano", text);
    }

    [Fact]
    public void The_classic_text_export_still_works_through_the_new_method()
    {
        var mine = ChatExportParser.WhatsAppMessages("12/03/2026, 21:14 - Luca: Domani ho il dentista\n12/03/2026, 21:15 - Marco: ciao", "Luca");

        Assert.Equal(["Domani ho il dentista"], mine);
    }
}
