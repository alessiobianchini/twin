using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ChatExportParserTests
{
    [Fact]
    public void Claude_export_keeps_only_human_messages()
    {
        const string json = """
            [{"uuid":"1","name":"x","chat_messages":[
              {"sender":"human","text":"Abito a Torino e lavoro in una banca."},
              {"sender":"assistant","text":"Ottimo, ecco una risposta lunga dell'assistente."},
              {"sender":"human","text":"ok"},
              {"sender":"human","content":[{"type":"text","text":"Mi piace correre la mattina presto."}]}
            ]}]
            """;

        var text = ChatExportParser.ExtractUserText("claude", json, null);

        Assert.Contains("Abito a Torino e lavoro in una banca.", text);
        Assert.Contains("Mi piace correre la mattina presto.", text);
        Assert.DoesNotContain("assistente", text);
        Assert.DoesNotContain("ok", text.Split("\n\n"));
    }

    [Fact]
    public void Chatgpt_export_keeps_only_user_messages_in_time_order()
    {
        const string json = """
            [{"title":"t","mapping":{
              "b":{"message":{"author":{"role":"user"},"create_time":20,"content":{"parts":["Ho un cane che si chiama Briciola."]}}},
              "a":{"message":{"author":{"role":"user"},"create_time":10,"content":{"parts":["Sono nato a Napoli nel 1985."]}}},
              "c":{"message":{"author":{"role":"assistant"},"create_time":15,"content":{"parts":["Risposta dell'assistente molto lunga."]}}},
              "d":{"message":null}
            }}]
            """;

        var text = ChatExportParser.ExtractUserText("chatgpt", json, null);

        Assert.True(text.IndexOf("Napoli", StringComparison.Ordinal) < text.IndexOf("Briciola", StringComparison.Ordinal));
        Assert.DoesNotContain("assistente", text);
    }

    [Fact]
    public void Telegram_export_keeps_only_my_messages_and_joins_formatted_segments()
    {
        const string json = """
            {"name":"Chat","messages":[
              {"from":"Luca","text":"Domani vado dal dentista alle nove."},
              {"from":"Marco","text":"Messaggio di un'altra persona abbastanza lungo."},
              {"from":"Luca","text":["Il mio medico è ",{"type":"bold","text":"la dottoressa Bianchi"},"."]},
              {"from":"Luca","text":"ciao"},
              {"type":"service","actor":"Luca","text":""}
            ]}
            """;

        var text = ChatExportParser.ExtractUserText("telegram", json, "Luca");

        Assert.Contains("Domani vado dal dentista alle nove.", text);
        Assert.Contains("Il mio medico è la dottoressa Bianchi.", text);
        Assert.DoesNotContain("altra persona", text);
    }

    [Fact]
    public void Telegram_needs_to_know_who_the_user_is() =>
        Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractUserText("telegram", """{"messages":[]}""", " "));

    [Fact]
    public void Unknown_kinds_and_invalid_json_are_refused()
    {
        Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractUserText("whatsapp", "[]", null));
        Assert.Throws<ArgumentException>(() => ChatExportParser.ExtractUserText("claude", "not json", null));
    }

    [Fact]
    public void Unexpected_shapes_give_no_text_instead_of_failing() =>
        Assert.Equal("", ChatExportParser.ExtractUserText("claude", """[{"chat_messages":[{"sender":"human"},{"sender":"human","text":5}]},42,"x"]""", null));

    [Fact]
    public void Messages_in_one_export_are_separated_by_a_blank_line()
    {
        const string json = """[{"chat_messages":[{"sender":"human","text":"Prima frase abbastanza lunga."},{"sender":"human","text":"Seconda frase abbastanza lunga."}]}]""";

        Assert.Equal("Prima frase abbastanza lunga.\n\nSeconda frase abbastanza lunga.", ChatExportParser.ExtractUserText("claude", json, null));
    }
}
