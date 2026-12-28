using Twin.Brain.Settings;

namespace Twin.Brain.Persona;

/// <summary>
/// The persona lines Twin writes itself (learned from a chat or from corrections), one set per language, in the language the user chose;
/// English until one is chosen. Templates use {0}, {1}, {2} as noted. These are lines for the user's profile, not instructions to the model.
/// </summary>
public sealed class PersonaText
{
    /// <summary>{0} median words ("4.5 words"), {1} share of short messages, {2} the word limit.</summary>
    public required string ShortMessages { get; init; }

    /// <summary>Same fields as <see cref="ShortMessages"/>.</summary>
    public required string LongMessages { get; init; }

    public required string OneWord { get; init; }

    /// <summary>{0} the median, as a plain number.</summary>
    public required string ManyWords { get; init; }

    public required string PeriodNever { get; init; }
    public required string PeriodAlways { get; init; }

    /// <summary>{0} N, for "one message in N" (always 2 or more).</summary>
    public required string PeriodSome { get; init; }

    public required string ExclamationRare { get; init; }

    /// <summary>{0} share.</summary>
    public required string ExclamationOften { get; init; }

    /// <summary>{0} share.</summary>
    public required string Questions { get; init; }

    public required string EmojiRare { get; init; }

    /// <summary>{0} share, {1} the most used emoji.</summary>
    public required string Emoji { get; init; }

    /// <summary>{0} share.</summary>
    public required string LowercaseStart { get; init; }

    /// <summary>{0} the quoted expressions, joined.</summary>
    public required string Habits { get; init; }

    public required string DropPeriod { get; init; }
    public required string DropExclamation { get; init; }
    public required string Shorter { get; init; }
    public required string LowercaseStartKept { get; init; }
    public required string DropEmoji { get; init; }
    public required string AddEmoji { get; init; }

    /// <summary>{0} the word.</summary>
    public required string DropWord { get; init; }

    /// <summary>The set for a language code; English for null or anything unsupported.</summary>
    public static PersonaText For(string? language) => All[LanguageSetting.Normalize(language) ?? "en"];

    public static readonly IReadOnlyDictionary<string, PersonaText> All = new Dictionary<string, PersonaText>
    {
        ["en"] = new()
        {
            ShortMessages = "Writes short chat messages: median of {0}, {1} of messages under {2} words. Prefers several short messages to one paragraph.",
            LongMessages = "Writes chat messages of medium or long length: median of {0}, only {1} under {2} words.",
            OneWord = "{0} word",
            ManyWords = "{0} words",
            PeriodNever = "Almost never ends a message with a full stop.",
            PeriodAlways = "Almost always ends a message with a full stop.",
            PeriodSome = "Ends about one message in {0} with a full stop.",
            ExclamationRare = "The exclamation mark is rare.",
            ExclamationOften = "The exclamation mark is frequent ({0} of messages end with '!').",
            Questions = "Often asks short, direct questions ({0} of messages end with '?').",
            EmojiRare = "Hardly uses emoji.",
            Emoji = "Uses emoji in about {0} of messages, mostly {1}.",
            LowercaseStart = "Often starts a message in lower case ({0}).",
            Habits = "Recurring expressions: {0}.",
            DropPeriod = "Does not end messages with a full stop: removes it from drafts.",
            DropExclamation = "Avoids the exclamation mark: removes it from drafts.",
            Shorter = "Prefers shorter messages: rewrites a long draft in a few words.",
            LowercaseStartKept = "Starts messages in lower case.",
            DropEmoji = "Removes emoji from drafts.",
            AddEmoji = "Adds an emoji to friendly messages.",
            DropWord = "Does not use the word \"{0}\": removes it when it appears in a draft.",
        },
        ["it"] = new()
        {
            ShortMessages = "In chat scrive messaggi brevi: mediana di {0}, {1} dei messaggi sotto le {2} parole. Preferisce più messaggi corti a un paragrafo.",
            LongMessages = "In chat scrive messaggi di lunghezza media o lunga: mediana di {0}, solo {1} sotto le {2} parole.",
            OneWord = "{0} parola",
            ManyWords = "{0} parole",
            PeriodNever = "Quasi mai chiude il messaggio con il punto.",
            PeriodAlways = "Quasi sempre chiude il messaggio con il punto.",
            PeriodSome = "Chiude con il punto circa un messaggio su {0}.",
            ExclamationRare = "Il punto esclamativo è raro.",
            ExclamationOften = "Il punto esclamativo è frequente ({0} dei messaggi finisce con '!').",
            Questions = "Fa spesso domande dirette e brevi ({0} dei messaggi finisce con '?').",
            EmojiRare = "Quasi non usa emoji.",
            Emoji = "Emoji in circa {0} dei messaggi, soprattutto {1}.",
            LowercaseStart = "Spesso comincia il messaggio in minuscolo ({0}).",
            Habits = "Espressioni ricorrenti: {0}.",
            DropPeriod = "Non chiude i messaggi con il punto: lo toglie dalle bozze.",
            DropExclamation = "Evita il punto esclamativo: nelle bozze lo toglie.",
            Shorter = "Preferisce messaggi più corti: quando una bozza è lunga la riscrive in poche parole.",
            LowercaseStartKept = "Comincia i messaggi in minuscolo.",
            DropEmoji = "Toglie le emoji dalle bozze.",
            AddEmoji = "Aggiunge un'emoji ai messaggi amichevoli.",
            DropWord = "Non usa la parola \"{0}\": quando compare in una bozza la toglie.",
        },
        ["es"] = new()
        {
            ShortMessages = "En el chat escribe mensajes cortos: mediana de {0}, {1} de los mensajes con menos de {2} palabras. Prefiere varios mensajes cortos a un párrafo.",
            LongMessages = "En el chat escribe mensajes de longitud media o larga: mediana de {0}, solo {1} con menos de {2} palabras.",
            OneWord = "{0} palabra",
            ManyWords = "{0} palabras",
            PeriodNever = "Casi nunca termina el mensaje con punto.",
            PeriodAlways = "Casi siempre termina el mensaje con punto.",
            PeriodSome = "Termina con punto aproximadamente uno de cada {0} mensajes.",
            ExclamationRare = "El signo de exclamación es poco frecuente.",
            ExclamationOften = "El signo de exclamación es frecuente ({0} de los mensajes terminan en '!').",
            Questions = "Suele hacer preguntas directas y breves ({0} de los mensajes terminan en '?').",
            EmojiRare = "Casi no usa emojis.",
            Emoji = "Usa emojis en aproximadamente {0} de los mensajes, sobre todo {1}.",
            LowercaseStart = "A menudo empieza el mensaje en minúscula ({0}).",
            Habits = "Expresiones recurrentes: {0}.",
            DropPeriod = "No termina los mensajes con punto: lo quita de los borradores.",
            DropExclamation = "Evita el signo de exclamación: lo quita de los borradores.",
            Shorter = "Prefiere mensajes más cortos: cuando un borrador es largo lo reescribe en pocas palabras.",
            LowercaseStartKept = "Empieza los mensajes en minúscula.",
            DropEmoji = "Quita los emojis de los borradores.",
            AddEmoji = "Añade un emoji a los mensajes amistosos.",
            DropWord = "No usa la palabra \"{0}\": cuando aparece en un borrador la quita.",
        },
        ["fr"] = new()
        {
            ShortMessages = "Dans les discussions, écrit des messages courts : médiane de {0}, {1} des messages de moins de {2} mots. Préfère plusieurs messages courts à un paragraphe.",
            LongMessages = "Dans les discussions, écrit des messages de longueur moyenne ou longue : médiane de {0}, seulement {1} de moins de {2} mots.",
            OneWord = "{0} mot",
            ManyWords = "{0} mots",
            PeriodNever = "Ne termine presque jamais un message par un point.",
            PeriodAlways = "Termine presque tous les messages par un point.",
            PeriodSome = "Termine par un point environ un message sur {0}.",
            ExclamationRare = "Le point d'exclamation est rare.",
            ExclamationOften = "Le point d'exclamation est fréquent ({0} des messages se terminent par '!').",
            Questions = "Pose souvent des questions directes et brèves ({0} des messages se terminent par '?').",
            EmojiRare = "N'utilise presque pas d'emojis.",
            Emoji = "Utilise des emojis dans environ {0} des messages, surtout {1}.",
            LowercaseStart = "Commence souvent les messages par une minuscule ({0}).",
            Habits = "Expressions récurrentes : {0}.",
            DropPeriod = "Ne termine pas les messages par un point : le retire des brouillons.",
            DropExclamation = "Évite le point d'exclamation : le retire des brouillons.",
            Shorter = "Préfère les messages plus courts : quand un brouillon est long, le réécrit en quelques mots.",
            LowercaseStartKept = "Commence les messages par une minuscule.",
            DropEmoji = "Retire les emojis des brouillons.",
            AddEmoji = "Ajoute un emoji aux messages amicaux.",
            DropWord = "N'utilise pas le mot \"{0}\" : quand il apparaît dans un brouillon, le retire.",
        },
        ["de"] = new()
        {
            ShortMessages = "Schreibt im Chat kurze Nachrichten: Median von {0}, {1} der Nachrichten mit weniger als {2} Wörtern. Bevorzugt mehrere kurze Nachrichten statt eines Absatzes.",
            LongMessages = "Schreibt im Chat Nachrichten mittlerer oder großer Länge: Median von {0}, nur {1} mit weniger als {2} Wörtern.",
            OneWord = "{0} Wort",
            ManyWords = "{0} Wörter",
            PeriodNever = "Beendet Nachrichten fast nie mit einem Punkt.",
            PeriodAlways = "Beendet Nachrichten fast immer mit einem Punkt.",
            PeriodSome = "Beendet etwa jede {0}. Nachricht mit einem Punkt.",
            ExclamationRare = "Das Ausrufezeichen ist selten.",
            ExclamationOften = "Das Ausrufezeichen ist häufig ({0} der Nachrichten enden mit '!').",
            Questions = "Stellt oft kurze, direkte Fragen ({0} der Nachrichten enden mit '?').",
            EmojiRare = "Verwendet kaum Emojis.",
            Emoji = "Verwendet Emojis in etwa {0} der Nachrichten, vor allem {1}.",
            LowercaseStart = "Beginnt Nachrichten oft kleingeschrieben ({0}).",
            Habits = "Wiederkehrende Ausdrücke: {0}.",
            DropPeriod = "Beendet Nachrichten nicht mit einem Punkt: entfernt ihn aus Entwürfen.",
            DropExclamation = "Vermeidet das Ausrufezeichen: entfernt es aus Entwürfen.",
            Shorter = "Bevorzugt kürzere Nachrichten: schreibt einen langen Entwurf in wenigen Worten um.",
            LowercaseStartKept = "Beginnt Nachrichten kleingeschrieben.",
            DropEmoji = "Entfernt Emojis aus Entwürfen.",
            AddEmoji = "Fügt freundlichen Nachrichten ein Emoji hinzu.",
            DropWord = "Verwendet das Wort \"{0}\" nicht: entfernt es, wenn es in einem Entwurf vorkommt.",
        },
    };
}
