using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class MailQuoteStripperTests
{
    [Theory]
    [InlineData("On Mon, Mar 2, 2026 at 10:00 AM Jane Doe <jane@example.com> wrote:")]
    [InlineData("Il giorno lun 2 mar 2026 alle ore 10:00 Mario Rossi <mario@example.com> ha scritto:")]
    [InlineData("Il 02/03/2026 10:00 Mario Rossi ha scritto:")]
    [InlineData("El lun, 2 mar 2026 a las 10:00, Ana Pérez <ana@example.com> escribió:")]
    [InlineData("Le 2 mars 2026 à 10:00, Luc Martin <luc@example.com> a écrit :")]
    [InlineData("Am 02.03.2026 um 10:00 schrieb Max Muster <max@example.com>:")]
    public void A_quoted_reply_after_the_attribution_line_is_removed(string attribution)
    {
        var body = $"Va bene, porto io le slide.\n\n{attribution}\n> Puoi portare le slide?\n> Grazie\n";

        Assert.Equal("Va bene, porto io le slide.", MailQuoteStripper.Clean(body));
    }

    [Fact]
    public void An_attribution_wrapped_over_two_lines_is_removed()
    {
        var body = "Sounds good.\n\nOn Mon, Mar 2, 2026 at 10:00 AM Jane Doe <jane.doe@example.com>\nwrote:\n> Are you in?\n";

        Assert.Equal("Sounds good.", MailQuoteStripper.Clean(body));
    }

    [Theory]
    [InlineData("-----Original Message-----")]
    [InlineData("----- Original Message -----")]
    [InlineData("-----Messaggio originale-----")]
    [InlineData("-----Mensaje original-----")]
    [InlineData("-----Message d'origine-----")]
    [InlineData("-----Ursprüngliche Nachricht-----")]
    [InlineData("---------- Forwarded message ---------")]
    [InlineData("---------- Messaggio inoltrato ----------")]
    [InlineData("Begin forwarded message:")]
    public void Original_and_forwarded_message_markers_cut_everything_after_them(string marker)
    {
        var body = $"Ecco la mia risposta.\n\n{marker}\nFrom: Jane <jane@example.com>\nTesto che non ho scritto io.";

        Assert.Equal("Ecco la mia risposta.", MailQuoteStripper.Clean(body));
    }

    [Theory]
    [InlineData("From: Jane Doe <jane@example.com>\nSent: Monday, March 2, 2026 10:00 AM\nTo: Me <me@example.com>\nSubject: Slides")]
    [InlineData("Da: Mario Rossi <mario@example.com>\nInviato: lunedì 2 marzo 2026 10:00\nA: Io\nOggetto: Slide")]
    [InlineData("De: Ana <ana@example.com>\nEnviado: lunes, 2 de marzo de 2026 10:00\nPara: Yo\nAsunto: Diapositivas")]
    [InlineData("De : Luc <luc@example.com>\nEnvoyé : lundi 2 mars 2026 10:00\nÀ : Moi\nObjet : Diapositives")]
    [InlineData("Von: Max <max@example.com>\nGesendet: Montag, 2. März 2026 10:00\nAn: Ich\nBetreff: Folien")]
    [InlineData("*From:* Jane Doe <jane@example.com>\n*Sent:* Monday, March 2, 2026 10:00 AM\n*To:* Me <me@example.com>")]
    public void An_outlook_style_header_block_cuts_everything_after_it(string header)
    {
        var body = $"Confermo.\n\n{header}\n\nTesto citato di un altro.";

        Assert.Equal("Confermo.", MailQuoteStripper.Clean(body));
    }

    [Theory]
    [InlineData("-- ")]
    [InlineData("--")]
    public void The_signature_delimiter_cuts_the_signature(string delimiter)
    {
        var body = $"Ci vediamo domani.\n{delimiter}\nMario Rossi\nVia Roma 1, Milano\n+39 000 0000000";

        Assert.Equal("Ci vediamo domani.", MailQuoteStripper.Clean(body));
    }

    [Fact]
    public void Quoted_lines_in_the_middle_are_dropped_and_the_inline_answers_stay()
    {
        var body = "> Quanti siete?\nSiamo in quattro.\n> E il giorno?\n>> vecchio testo\nVenerdì.";

        Assert.Equal("Siamo in quattro.\nVenerdì.", MailQuoteStripper.Clean(body));
    }

    [Fact]
    public void A_mail_that_is_only_a_quote_leaves_nothing()
    {
        Assert.Equal("", MailQuoteStripper.Clean("> Ciao, come stai?\n> Tutto bene?\n"));
        Assert.Equal("", MailQuoteStripper.Clean("On Mon, Mar 2, 2026 at 10:00 AM Jane <jane@example.com> wrote:\n> Hello\n"));
        Assert.Equal("", MailQuoteStripper.Clean("-----Original Message-----\nFrom: Jane\nSent: Monday\n\nHello"));
    }

    [Fact]
    public void Mobile_signature_lines_are_removed()
    {
        Assert.Equal("Arrivo tra dieci minuti.", MailQuoteStripper.Clean("Arrivo tra dieci minuti.\n\nInviato da iPhone"));
        Assert.Equal("On my way.", MailQuoteStripper.Clean("On my way.\n\nSent from my iPhone"));
    }

    [Fact]
    public void Windows_line_endings_are_handled()
    {
        var body = "Va bene.\r\n\r\nOn Mon, Mar 2, 2026 Jane <jane@example.com> wrote:\r\n> ok\r\n";

        Assert.Equal("Va bene.", MailQuoteStripper.Clean(body));
    }

    [Theory]
    [InlineData("On Friday I wrote to Jane about the budget.")]
    [InlineData("Ho letto cosa ha scritto Mario: non mi convince.")]
    [InlineData("From the start I wanted to move to Lisbon.")]
    [InlineData("Lavoro in banca -- ma non mi piace.")]
    public void Ordinary_sentences_are_not_mistaken_for_quotes(string text) =>
        Assert.Equal(text, MailQuoteStripper.Clean(text));

    [Fact]
    public void Blank_runs_are_collapsed_and_the_text_is_trimmed()
    {
        Assert.Equal("Uno.\n\nDue.", MailQuoteStripper.Clean("\n\n  Uno.\n\n\n\n\nDue.  \n\n"));
    }
}
