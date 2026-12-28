using Twin.Brain.Persona;

namespace Twin.Brain.Tests;

public class TwinTestPromptsTests
{
    [Fact]
    public void Only_things_the_user_really_wrote_and_could_be_asked_again_are_offered()
    {
        string[] texts =
        [
            "ok",
            "Che ne pensi di spostare la riunione a giovedì?",
            "[Twin] The user CONFIRMED the pending action 123 (remember).",
            "che ne pensi di spostare la riunione a GIOVEDÌ?",
            "La mia password del wifi è hunter2hunter2, ricordala",
            new string('a', 301),
            "Mi scrivi una risposta cortese per il cliente che ritarda?",
        ];

        var prompts = TwinTestPrompts.FromMessages(texts, 5);

        Assert.Equal(["Che ne pensi di spostare la riunione a giovedì?", "Mi scrivi una risposta cortese per il cliente che ritarda?"], prompts);
    }

    [Fact]
    public void No_more_than_asked_for_are_returned_newest_first()
    {
        var texts = Enumerable.Range(1, 10).Select(i => $"Domanda numero {i} da rivedere con calma").ToList();

        Assert.Equal(["Domanda numero 1 da rivedere con calma", "Domanda numero 2 da rivedere con calma"], TwinTestPrompts.FromMessages(texts, 2));
    }
}
