namespace Twin.Brain.Agent;

/// <summary>
/// The fixed sentences Twin itself puts in a reply (not the model), in the user's chosen language
/// (<see cref="Settings.LanguageSetting"/>); English when none is chosen.
/// </summary>
/// <param name="Confirmed">When the model is gone right after a confirmed action; {0} is what the tool returned.</param>
/// <param name="Rejected">The same after a rejected one.</param>
public sealed record TurnText(string Refusal, string Truncated, string NoAnswer, string Confirmed, string Rejected)
{
    private static readonly Dictionary<string, TurnText> All = new()
    {
        ["en"] = new("I can't help with this request.",
            "The reply was cut off before an action could be completed: try again with a simpler request.",
            "I have no answer to give you.",
            "You confirmed and the action was run, but the model is not answering now. Result: {0}",
            "The action was not done, as you asked. The model is not answering now."),
        ["it"] = new("Non posso aiutarti con questa richiesta.",
            "La risposta è stata troncata prima di completare un'azione: riprova con una richiesta più semplice.",
            "Non ho una risposta da darti.",
            "Hai confermato e l'azione è stata eseguita, ma ora il modello non risponde. Risultato: {0}",
            "L'azione non è stata eseguita, come hai chiesto. Ora il modello non risponde."),
        ["es"] = new("No puedo ayudarte con esta solicitud.",
            "La respuesta se cortó antes de completar una acción: inténtalo de nuevo con una solicitud más sencilla.",
            "No tengo ninguna respuesta que darte.",
            "Has confirmado y la acción se ha ejecutado, pero ahora el modelo no responde. Resultado: {0}",
            "La acción no se ha ejecutado, como pediste. Ahora el modelo no responde."),
        ["fr"] = new("Je ne peux pas vous aider pour cette demande.",
            "La réponse a été coupée avant la fin d'une action : réessayez avec une demande plus simple.",
            "Je n'ai pas de réponse à vous donner.",
            "Vous avez confirmé et l'action a été exécutée, mais le modèle ne répond plus. Résultat : {0}",
            "L'action n'a pas été exécutée, comme demandé. Le modèle ne répond plus."),
        ["de"] = new("Dabei kann ich dir nicht helfen.",
            "Die Antwort wurde abgeschnitten, bevor eine Aktion abgeschlossen war: Versuche es mit einer einfacheren Anfrage noch einmal.",
            "Ich habe keine Antwort für dich.",
            "Du hast bestätigt und die Aktion wurde ausgeführt, aber das Modell antwortet gerade nicht. Ergebnis: {0}",
            "Die Aktion wurde wie gewünscht nicht ausgeführt. Das Modell antwortet gerade nicht."),
    };

    public static TurnText For(string? language) => language is not null && All.TryGetValue(language, out var text) ? text : All["en"];
}
