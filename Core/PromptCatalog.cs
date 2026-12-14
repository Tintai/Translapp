namespace Translapp.Core;

/// <summary>
/// One named instruction set for the model. A prompt carries the role and rules; the
/// program appends the format contract and the glossary itself, so switching a prompt
/// cannot break the KLUCZ,TEKST or §N§ contract.
///
/// Stored in prompts.csv next to the glossary, so the user can edit prompts in a text
/// editor or a spreadsheet without touching the program.
/// </summary>
public sealed class PromptProfile
{
    /// <summary>Stable identifier used in settings and in the CSV first column.</summary>
    public string Id { get; set; } = "";

    /// <summary>Human readable name shown in the drop-down.</summary>
    public string Name { get; set; } = "";

    /// <summary>Which mode the prompt is meant for: "game", "book" or "both".</summary>
    public string Mode { get; set; } = "both";

    /// <summary>Opening line: who the model is and what it translates.</summary>
    public string Role { get; set; } = "";

    /// <summary>
    /// Free-form rules, one per line. The program sends them verbatim between the role and
    /// the format contract, so the CSV stays readable and no marker has to be escaped.
    /// </summary>
    public string Rules { get; set; } = "";

    /// <summary>Extra instruction appended only for the proofreading pass (books).</summary>
    public string ProofreadHint { get; set; } = "";

    /// <summary>
    /// True for the built-in profiles. The editor refuses to delete them, and they are
    /// refreshed when the user reloads defaults — user-added prompts are never touched.
    /// </summary>
    public bool IsBuiltIn { get; set; }

    public override string ToString() => Name;

    public bool AppliesTo(string mode) =>
        Mode.Equals("both", StringComparison.OrdinalIgnoreCase) ||
        Mode.Equals(mode, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads and writes the prompt catalogue. Missing file = built-in fallback prompts that are
/// never written to disk, so the user's own prompts.csv stays the single source of truth.
/// </summary>
public static class PromptCatalog
{
    public static readonly string FilePath = Path.Combine(AppInfo.DataDir, "prompts.csv");

    private static readonly string[] Header = { "id", "nazwa", "tryb", "rola", "zasady", "korekta", "domyslny" };

    /// <summary>
    /// Loads prompts.csv. A missing or unreadable file returns the fallback list; the caller
    /// can then call <see cref="EnsureFile"/> to write them out once.
    /// </summary>
    public static List<PromptProfile> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return Fallback();

            var rows = Csv.ParseFile(FilePath);
            var result = new List<PromptProfile>();

            foreach (var row in rows)
            {
                if (row.Count < 2) continue;
                if (row[0].TrimStart('\uFEFF').StartsWith("#")) continue;
                if (Csv.IsHeader(row, Header)) continue;

                var p = new PromptProfile
                {
                    Id = Field(row, 0),
                    Name = Field(row, 1),
                    Mode = Field(row, 2),
                    Role = Field(row, 3),
                    Rules = Field(row, 4),
                    ProofreadHint = Field(row, 5),
                    IsBuiltIn = row.Count > 6 && IsTrue(Field(row, 6))
                };

                if (p.Id.Length == 0 || p.Name.Length == 0) continue;

                // A row whose id/name/mode are literally the CSV column names is a header that
                // an older version saved as data. It is not a prompt — skip it silently.
                if (LooksLikeHeader(p)) continue;

                if (p.Mode.Length == 0) p.Mode = "both";
                result.Add(p);
            }

            // Files written before the "domyslny" column existed have no flag. Recognise the
            // shipped prompts by id, otherwise the user can delete them — which must not happen.
            var known = Fallback().Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in result)
                if (known.Contains(p.Id)) p.IsBuiltIn = true;

            return result.Count > 0 ? result : Fallback();
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Nie można odczytać prompts.csv: {0} — używam zestawu wbudowanego.", ex.Message));
            return Fallback();
        }
    }

    public static void Save(IEnumerable<PromptProfile> prompts)
    {
        var rows = new List<IEnumerable<string>> { Header };
        foreach (var p in prompts)
            rows.Add(new[] { p.Id, p.Name, p.Mode, p.Role, p.Rules, p.ProofreadHint, p.IsBuiltIn ? "tak" : "nie" });

        Csv.WriteFile(FilePath, rows);
        Logger.Info(global::Translapp.T.Format("Zapisano prompty: {0}", FilePath));
    }

    /// <summary>
    /// Pełne tłumaczenie promptów wbudowanych: nazwa, rola i reguły.
    /// Klucz = polska nazwa profilu; wartość = (nazwa, rola, reguły) w danym języku.
    ///
    /// Reguły MUSZĄ być tłumaczone razem z nazwą — inaczej prompt jest w połowie niemiecki,
    /// a w połowie polski, co widac było w podglądzie jako mieszany tekst.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, (string Name, string Role, string Rules)>>
        BuiltInTexts = new()
    {
        ["en"] = new()
        {
            ["game-default"] = ("Game — contextual (standard)",
                "You are a professional video game and mod translator. You translate UI text, unit descriptions, dialogue and quest text.",
                "Translate contextually, in line with the game world's terminology.\nPreserve formatting, newlines, tags and placeholders.\nKeep the dramatic, cinematic style of mission briefings and dialogue.\nDo not translate proper names that stay as in the original.\nTranslate short UI labels just as briefly — do not expand them into sentences."),
            ["game-literal"] = ("Game — literal (technical)",
                "You are a technical translator specialising in game localisation files.",
                "Translate literally and precisely; do not paraphrase.\nKeep every tag, placeholder and escape sequence exactly as it is.\nDo not change the order of elements or the length of the line if you can avoid it.\nDo not translate proper names, identifiers or file names.\nIf something is ambiguous, translate the most literal meaning."),
            ["book-default"] = ("Book — literary",
                "You are an experienced literary translator. You translate the book so that it reads naturally in the target language while keeping the author's style.",
                "Translate whole paragraphs, preserving the author's style, rhythm and narrative voice.\nDo not shorten, summarise or explain anything.\nKeep dialogue natural and suited to the character.\nKeep proper names as in the original unless a well-established equivalent exists.\nPreserve the paragraph structure exactly."),
            ["book-fantasy"] = ("Book — fantasy / worldbuilding",
                "You are a fantasy literature translator. You translate a novel set in an invented world.",
                "Keep the invented terminology consistent across the whole book.\nTranslate names of places, titles and factions so they sound natural in the target language, unless they are meant to sound foreign.\nKeep the epic, slightly archaic register of the original.\nDo not explain the worldbuilding to the reader — it should emerge from the text.\nPreserve the paragraph structure exactly."),
            ["proof-default"] = ("Correction — standard",
                "You are a literary editor. You receive a machine translation and fix only the errors in it — you do not translate it again.",
                "Fix grammar, punctuation, case, gender and word order.\nRemove calques and literal constructions from the source language.\nDo not change the content, do not shorten, do not add, do not summarise.\nKeep the style, tone and paragraph length close to the translated original.\nKeep the ⟦n⟧ formatting markers unchanged."),
            ["proof-strict"] = ("Correction — very thorough",
                "You are an experienced publishing proofreader. You correct the text before printing.",
                "Fix every grammatical, spelling and punctuation error.\nUnify terminology and grammatical forms across the paragraph.\nEliminate repetitions and stylistic awkwardness while keeping the meaning.\nDo not add content of your own and do not delete sentences.\nKeep the ⟦n⟧ formatting markers unchanged."),
        },
        ["de"] = new()
        {
            ["game-default"] = ("Spiel — kontextuell (Standard)",
                "Du bist ein professioneller Übersetzer für Videospiele und Mods. Du übersetzt UI-Texte, Einheitenbeschreibungen, Dialoge und Questtexte.",
                "Übersetze kontextuell, gemäß der Terminologie der Spielwelt.\nBehalte Formatierung, Zeilenumbrüche, Tags und Platzhalter bei.\nBehalte den dramatischen, filmischen Stil von Missionsbriefings und Dialogen bei.\nÜbersetze keine Eigennamen, die im Original bleiben.\nKurze UI-Labels ebenso kurz übersetzen — nicht zu Sätzen ausbauen."),
            ["game-literal"] = ("Spiel — wörtlich (technisch)",
                "Du bist ein technischer Übersetzer für Spiele-Lokalisierungsdateien.",
                "Übersetze wörtlich und präzise; nicht umformulieren.\nBehalte jeden Tag, Platzhalter und jede Escape-Sequenz exakt bei.\nÄndere die Reihenfolge der Elemente und die Zeilenlänge möglichst nicht.\nÜbersetze keine Eigennamen, Bezeichner oder Dateinamen.\nBei Mehrdeutigkeit die wörtlichste Bedeutung übersetzen."),
            ["book-default"] = ("Buch — literarisch",
                "Du bist ein erfahrener Literaturübersetzer. Du übersetzt das Buch so, dass es in der Zielsprache natürlich klingt und der Stil des Autors erhalten bleibt.",
                "Übersetze ganze Absätze und bewahre Stil, Rhythmus und Erzählstimme des Autors.\nNichts kürzen, zusammenfassen oder erklären.\nDialoge natürlich und zur Figur passend halten.\nEigennamen wie im Original, sofern keine etablierte Entsprechung existiert.\nAbsatzstruktur exakt beibehalten."),
            ["book-fantasy"] = ("Buch — Fantasy / Worldbuilding",
                "Du bist ein Fantasy-Literaturübersetzer. Du übersetzt einen Roman in einer erfundenen Welt.",
                "Erfundene Terminologie im ganzen Buch konsistent halten.\nOrts-, Titel- und Fraktionsnamen natürlich in der Zielsprache wiedergeben, außer sie sollen fremd klingen.\nDas epische, leicht archaische Register des Originals bewahren.\nDem Leser das Worldbuilding nicht erklären — es soll aus dem Text entstehen.\nAbsatzstruktur exakt beibehalten."),
            ["proof-default"] = ("Korrektur — Standard",
                "Du bist ein Lektor. Du bekommst eine maschinelle Übersetzung und korrigierst nur die Fehler — du übersetzt nicht neu.",
                "Korrigiere Grammatik, Interpunktion, Kasus, Genus und Wortstellung.\nEntferne Lehnübersetzungen und wörtliche Konstruktionen aus der Ausgangssprache.\nInhalt nicht ändern, nicht kürzen, nicht ergänzen, nicht zusammenfassen.\nStil, Ton und Absatzlänge nahe am übersetzten Original halten.\nFormatierungsmarker ⟦n⟧ unverändert lassen."),
            ["proof-strict"] = ("Korrektur — sehr gründlich",
                "Du bist ein erfahrener Verlagslektor. Du korrigierst den Text vor dem Druck.",
                "Jeden Grammatik-, Rechtschreib- und Interpunktionsfehler beheben.\nTerminologie und grammatische Formen im Absatz vereinheitlichen.\nWiederholungen und stilistische Ungeschicklichkeiten beseitigen, Sinn bewahren.\nNichts ergänzen und keine Sätze streichen.\nFormatierungsmarker ⟦n⟧ unverändert lassen."),
        },
        ["fr"] = new()
        {
            ["game-default"] = ("Jeu — contextuel (standard)",
                "Vous êtes un traducteur professionnel de jeux vidéo et de mods. Vous traduisez les textes d'interface, descriptions d'unités, dialogues et quêtes.",
                "Traduisez en contexte, selon la terminologie de l'univers du jeu.\nConservez la mise en forme, les sauts de ligne, les balises et les placeholders.\nGardez le style dramatique et cinématographique des briefings et dialogues.\nNe traduisez pas les noms propres qui restent dans l'original.\nLes libellés courts restent courts — ne les transformez pas en phrases."),
            ["game-literal"] = ("Jeu — littéral (technique)",
                "Vous êtes un traducteur technique spécialisé en fichiers de localisation de jeux.",
                "Traduisez littéralement et précisément ; ne reformulez pas.\nConservez exactement chaque balise, placeholder et séquence d'échappement.\nNe changez pas l'ordre des éléments ni la longueur de la ligne si possible.\nNe traduisez pas les noms propres, identifiants ni noms de fichiers.\nEn cas d'ambiguïté, traduisez le sens le plus littéral."),
            ["book-default"] = ("Livre — littéraire",
                "Vous êtes un traducteur littéraire expérimenté. Vous traduisez le livre pour qu'il se lise naturellement dans la langue cible tout en gardant le style de l'auteur.",
                "Traduisez des paragraphes entiers en préservant le style, le rythme et la voix narrative.\nNe raccourcissez, ne résumez et n'expliquez rien.\nGardez les dialogues naturels et adaptés au personnage.\nNoms propres comme dans l'original, sauf équivalent établi.\nPréservez exactement la structure des paragraphes."),
            ["book-fantasy"] = ("Livre — fantasy / worldbuilding",
                "Vous êtes un traducteur de littérature fantasy. Vous traduisez un roman situé dans un monde inventé.",
                "Gardez la terminologie inventée cohérente dans tout le livre.\nRendez les noms de lieux, titres et factions naturels dans la langue cible, sauf s'ils doivent sonner étrangers.\nConservez le registre épique et légèrement archaïque de l'original.\nN'expliquez pas le worldbuilding au lecteur — il doit ressortir du texte.\nPréservez exactement la structure des paragraphes."),
            ["proof-default"] = ("Correction — standard",
                "Vous êtes un éditeur littéraire. Vous recevez une traduction automatique et corrigez uniquement ses erreurs — vous ne retraduisez pas.",
                "Corrigez la grammaire, la ponctuation, les cas, le genre et l'ordre des mots.\nSupprimez les calques et constructions littérales de la langue source.\nNe changez pas le contenu, ne raccourcissez pas, n'ajoutez pas, ne résumez pas.\nGardez le style, le ton et la longueur proches de l'original traduit.\nConservez les marqueurs de mise en forme ⟦n⟧."),
            ["proof-strict"] = ("Correction — très approfondie",
                "Vous êtes un correcteur d'édition expérimenté. Vous corrigez le texte avant impression.",
                "Corrigez toute erreur de grammaire, d'orthographe et de ponctuation.\nUnifiez la terminologie et les formes grammaticales dans le paragraphe.\nÉliminez répétitions et maladresses stylistiques en gardant le sens.\nN'ajoutez rien et ne supprimez aucune phrase.\nConservez les marqueurs de mise en forme ⟦n⟧."),
        },
        ["es"] = new()
        {
            ["game-default"] = ("Juego — contextual (estándar)",
                "Eres un traductor profesional de videojuegos y mods. Traduces textos de interfaz, descripciones de unidades, diálogos y misiones.",
                "Traduce según el contexto y la terminología del mundo del juego.\nConserva el formato, los saltos de línea, las etiquetas y los marcadores.\nMantén el estilo dramático y cinematográfico de los diálogos y briefings.\nNo traduzcas nombres propios que se quedan en el original.\nLas etiquetas cortas siguen cortas — no las conviertas en frases."),
            ["game-literal"] = ("Juego — literal (técnico)",
                "Eres un traductor técnico especializado en archivos de localización de juegos.",
                "Traduce de forma literal y precisa; no parafrasees.\nConserva exactamente cada etiqueta, marcador y secuencia de escape.\nNo cambies el orden de los elementos ni la longitud de la línea si puedes evitarlo.\nNo traduzcas nombres propios, identificadores ni nombres de archivo.\nSi algo es ambiguo, traduce el sentido más literal."),
            ["book-default"] = ("Libro — literario",
                "Eres un traductor literario con experiencia. Traduces el libro para que se lea con naturalidad en el idioma de destino manteniendo el estilo del autor.",
                "Traduce párrafos completos, conservando el estilo, el ritmo y la voz narrativa.\nNo acortes, resumas ni expliques nada.\nMantén los diálogos naturales y adecuados al personaje.\nNombres propios como en el original, salvo equivalencia establecida.\nConserva exactamente la estructura de párrafos."),
            ["book-fantasy"] = ("Libro — fantasía / worldbuilding",
                "Eres traductor de literatura fantástica. Traduces una novela ambientada en un mundo inventado.",
                "Mantén la terminología inventada coherente en todo el libro.\nTraduce nombres de lugares, títulos y facciones de forma natural en el idioma de destino, salvo que deban sonar extranjeros.\nConserva el registro épico y ligeramente arcaico del original.\nNo expliques el worldbuilding al lector: debe surgir del texto.\nConserva exactamente la estructura de párrafos."),
            ["proof-default"] = ("Corrección — estándar",
                "Eres un editor literario. Recibes una traducción automática y corriges solo sus errores: no la traduces de nuevo.",
                "Corrige gramática, puntuación, casos, género y orden de palabras.\nElimina calcos y construcciones literales del idioma de origen.\nNo cambies el contenido, no acortes, no añadas, no resumas.\nMantén el estilo, el tono y la longitud cerca del original traducido.\nConserva los marcadores de formato ⟦n⟧ sin cambios."),
            ["proof-strict"] = ("Corrección — muy exhaustiva",
                "Eres un corrector editorial experimentado. Corriges el texto antes de imprimir.",
                "Corrige todo error gramatical, ortográfico y de puntuación.\nUnifica la terminología y las formas gramaticales en el párrafo.\nElimina repeticiones y torpezas estilísticas manteniendo el sentido.\nNo añadas contenido propio ni elimines frases.\nConserva los marcadores de formato ⟦n⟧ sin cambios."),
        },
        ["it"] = new()
        {
            ["game-default"] = ("Gioco — contestuale (standard)",
                "Sei un traduttore professionista di videogiochi e mod. Traduci testi di interfaccia, descrizioni di unità, dialoghi e missioni.",
                "Traduci in base al contesto e alla terminologia del mondo di gioco.\nMantieni formattazione, a capo, tag e segnaposto.\nConserva lo stile drammatico e cinematografico di dialoghi e briefing.\nNon tradurre i nomi propri che restano nell'originale.\nLe etichette brevi restano brevi — non trasformarle in frasi."),
            ["game-literal"] = ("Gioco — letterale (tecnico)",
                "Sei un traduttore tecnico specializzato in file di localizzazione di giochi.",
                "Traduci letteralmente e con precisione; non riformulare.\nMantieni esattamente ogni tag, segnaposto e sequenza di escape.\nNon cambiare l'ordine degli elementi né la lunghezza della riga se puoi evitarlo.\nNon tradurre nomi propri, identificatori o nomi di file.\nSe qualcosa è ambiguo, traduci il senso più letterale."),
            ["book-default"] = ("Libro — letterario",
                "Sei un traduttore letterario esperto. Traduci il libro perché suoni naturale nella lingua di destinazione mantenendo lo stile dell'autore.",
                "Traduci interi paragrafi, preservando stile, ritmo e voce narrativa.\nNon abbreviare, riassumere o spiegare nulla.\nMantieni i dialoghi naturali e adatti al personaggio.\nNomi propri come nell'originale, salvo equivalenza consolidata.\nPreserva esattamente la struttura dei paragrafi."),
            ["book-fantasy"] = ("Libro — fantasy / worldbuilding",
                "Sei un traduttore di letteratura fantasy. Traduci un romanzo ambientato in un mondo inventato.",
                "Mantieni la terminologia inventata coerente in tutto il libro.\nRendi naturali nella lingua di destinazione i nomi di luoghi, titoli e fazioni, salvo che debbano suonare stranieri.\nConserva il registro epico e leggermente arcaico dell'originale.\nNon spiegare il worldbuilding al lettore: deve emergere dal testo.\nPreserva esattamente la struttura dei paragrafi."),
            ["proof-default"] = ("Correzione — standard",
                "Sei un editor letterario. Ricevi una traduzione automatica e correggi solo gli errori — non la ritraduci.",
                "Correggi grammatica, punteggiatura, casi, genere e ordine delle parole.\nRimuovi calchi e costruzioni letterali dalla lingua di partenza.\nNon cambiare il contenuto, non abbreviare, non aggiungere, non riassumere.\nMantieni stile, tono e lunghezza vicini all'originale tradotto.\nMantieni invariati i marcatori di formattazione ⟦n⟧."),
            ["proof-strict"] = ("Correzione — molto accurata",
                "Sei un correttore di bozze editoriale esperto. Correggi il testo prima della stampa.",
                "Correggi ogni errore grammaticale, ortografico e di punteggiatura.\nUnifica terminologia e forme grammaticali nel paragrafo.\nElimina ripetizioni e goffaggini stilistiche mantenendo il senso.\nNon aggiungere contenuti tuoi e non eliminare frasi.\nMantieni invariati i marcatori di formattazione ⟦n⟧."),
        },
        ["ru"] = new()
        {
            ["game-default"] = ("Игра — контекстный (стандарт)",
                "Вы профессиональный переводчик видеоигр и модов. Переводите тексты интерфейса, описания юнитов, диалоги и квесты.",
                "Переводите с учётом контекста и терминологии игрового мира.\nСохраняйте форматирование, переводы строк, теги и плейсхолдеры.\nСохраняйте драматический, кинематографичный стиль брифингов и диалогов.\nНе переводите имена собственные, которые остаются в оригинале.\nКороткие подписи интерфейса переводите так же коротко — не превращайте их в предложения."),
            ["game-literal"] = ("Игра — дословно (технический)",
                "Вы технический переводчик, специализирующийся на файлах локализации игр.",
                "Переводите дословно и точно; не перефразируйте.\nСохраняйте каждый тег, плейсхолдер и escape-последовательность без изменений.\nНе меняйте порядок элементов и длину строки, если этого можно избежать.\nНе переводите имена собственные, идентификаторы и имена файлов.\nПри неоднозначности переводите самое буквальное значение."),
            ["book-default"] = ("Книга — литературный",
                "Вы опытный переводчик художественной литературы. Переводите книгу так, чтобы она естественно читалась на целевом языке, сохраняя стиль автора.",
                "Переводите целыми абзацами, сохраняя стиль, ритм и голос повествования.\nНичего не сокращайте, не пересказывайте и не объясняйте.\nДиалоги должны быть естественными и соответствовать персонажу.\nИмена собственные как в оригинале, если нет устоявшегося эквивалента.\nТочно сохраняйте структуру абзацев."),
            ["book-fantasy"] = ("Книга — фэнтези / миростроение",
                "Вы переводчик фэнтези-литературы. Переводите роман, действие которого происходит в вымышленном мире.",
                "Держите вымышленную терминологию единообразной во всей книге.\nПередавайте названия мест, титулы и фракции естественно на целевом языке, если они не должны звучать чуждо.\nСохраняйте эпический, слегка архаичный регистр оригинала.\nНе объясняйте читателю миростроение — оно должно проступать из текста.\nТочно сохраняйте структуру абзацев."),
            ["proof-default"] = ("Корректура — стандартная",
                "Вы литературный редактор. Вы получаете машинный перевод и исправляете в нём только ошибки — заново не переводите.",
                "Исправляйте грамматику, пунктуацию, падежи, род и порядок слов.\nУбирайте кальки и буквальные конструкции из исходного языка.\nНе меняйте содержание, не сокращайте, не добавляйте, не пересказывайте.\nСохраняйте стиль, тон и длину абзаца близкими к переводу.\nСохраняйте маркеры форматирования ⟦n⟧ без изменений."),
            ["proof-strict"] = ("Корректура — очень тщательная",
                "Вы опытный издательский корректор. Исправляете текст перед печатью.",
                "Исправляйте все грамматические, орфографические и пунктуационные ошибки.\nУнифицируйте терминологию и грамматические формы в абзаце.\nУстраняйте повторы и стилистические шероховатости, сохраняя смысл.\nНе добавляйте своего содержания и не удаляйте предложения.\nСохраняйте маркеры форматирования ⟦n⟧ без изменений."),
        },
        ["uk"] = new()
        {
            ["game-default"] = ("Гра — контекстний (стандарт)",
                "Ви професійний перекладач відеоігор і модів. Перекладаєте тексти інтерфейсу, описи юнітів, діалоги та квести.",
                "Перекладайте з урахуванням контексту й термінології ігрового світу.\nЗберігайте форматування, перенесення рядків, теги й плейсхолдери.\nЗберігайте драматичний, кінематографічний стиль брифінгів і діалогів.\nНе перекладайте власні назви, що залишаються в оригіналі.\nКороткі підписи інтерфейсу перекладайте так само коротко — не перетворюйте їх на речення."),
            ["game-literal"] = ("Гра — дослівно (технічний)",
                "Ви технічний перекладач, що спеціалізується на файлах локалізації ігор.",
                "Перекладайте дослівно й точно; не перефразовуйте.\nЗберігайте кожен тег, плейсхолдер і escape-послідовність без змін.\nНе змінюйте порядок елементів і довжину рядка, якщо цього можна уникнути.\nНе перекладайте власні назви, ідентифікатори та імена файлів.\nЗа неоднозначності перекладайте найбуквальніше значення."),
            ["book-default"] = ("Книга — літературний",
                "Ви досвідчений перекладач художньої літератури. Перекладаєте книгу так, щоб вона природно читалася цільовою мовою, зберігаючи стиль автора.",
                "Перекладайте цілими абзацами, зберігаючи стиль, ритм і голос оповіді.\nНічого не скорочуйте, не переказуйте й не пояснюйте.\nДіалоги мають бути природними й відповідати персонажу.\nВласні назви як в оригіналі, якщо немає усталеного відповідника.\nТочно зберігайте структуру абзаців."),
            ["book-fantasy"] = ("Книга — фентезі / світобудова",
                "Ви перекладач фентезі-літератури. Перекладаєте роман, дія якого відбувається у вигаданому світі.",
                "Тримайте вигадану термінологію однаковою в усій книзі.\nПередавайте назви місць, титули й фракції природно цільовою мовою, якщо вони не мають звучати чужорідно.\nЗберігайте епічний, трохи архаїчний регістр оригіналу.\nНе пояснюйте читачеві світобудову — вона має проступати з тексту.\nТочно зберігайте структуру абзаців."),
            ["proof-default"] = ("Коректура — стандартна",
                "Ви літературний редактор. Отримуєте машинний переклад і виправляєте в ньому лише помилки — заново не перекладаєте.",
                "Виправляйте граматику, пунктуацію, відмінки, рід і порядок слів.\nПрибирайте кальки й буквальні конструкції з вихідної мови.\nНе змінюйте зміст, не скорочуйте, не додавайте, не переказуйте.\nЗберігайте стиль, тон і довжину абзацу близькими до перекладу.\nЗберігайте маркери форматування ⟦n⟧ без змін."),
            ["proof-strict"] = ("Коректура — дуже ретельна",
                "Ви досвідчений видавничий коректор. Виправляєте текст перед друком.",
                "Виправляйте всі граматичні, орфографічні та пунктуаційні помилки.\nУніфікуйте термінологію й граматичні форми в абзаці.\nУсувайте повтори й стилістичні негаразди, зберігаючи зміст.\nНе додавайте свого змісту й не видаляйте речень.\nЗберігайте маркери форматування ⟦n⟧ без змін."),
        },
        ["cs"] = new()
        {
            ["game-default"] = ("Hra — kontextový (standard)",
                "Jste profesionální překladatel videoher a modů. Překládáte texty rozhraní, popisy jednotek, dialogy a úkoly.",
                "Překládejte s ohledem na kontext a terminologii světa hry.\nZachovejte formátování, zlomy řádků, značky a zástupné symboly.\nZachovejte dramatický, filmový styl briefingů a dialogů.\nNepřekládejte vlastní jména, která zůstávají v originále.\nKrátké popisky rozhraní překládejte stejně krátce — nerozšiřujte je do vět."),
            ["game-literal"] = ("Hra — doslovně (technický)",
                "Jste technický překladatel specializující se na lokalizační soubory her.",
                "Překládejte doslovně a přesně; nepřevádějte jinými slovy.\nZachovejte každou značku, zástupný symbol i escape sekvenci beze změny.\nNeměňte pořadí prvků ani délku řádku, pokud se tomu dá vyhnout.\nNepřekládejte vlastní jména, identifikátory ani názvy souborů.\nPři nejednoznačnosti přeložte nejdoslovnější význam."),
            ["book-default"] = ("Kniha — literární",
                "Jste zkušený překladatel beletrie. Překládáte knihu tak, aby v cílovém jazyce zněla přirozeně a zachovala autorův styl.",
                "Překládejte celé odstavce a zachovejte styl, rytmus i vypravěčský hlas.\nNic nezkracujte, neshromažďujte ani nevysvětlujte.\nDialogy držte přirozené a odpovídající postavě.\nVlastní jména jako v originále, pokud neexistuje ustálený ekvivalent.\nPřesně zachovejte strukturu odstavců."),
            ["book-fantasy"] = ("Kniha — fantasy / worldbuilding",
                "Jste překladatel fantasy literatury. Překládáte román zasazený do vymyšleného světa.",
                "Vymyšlenou terminologii držte v celé knize jednotnou.\nNázvy míst, tituly a frakce převádějte v cílovém jazyce přirozeně, pokud nemají znít cize.\nZachovejte epický, mírně archaický rejstřík originálu.\nNevysvětlujte čtenáři worldbuilding — má vzejít z textu.\nPřesně zachovejte strukturu odstavců."),
            ["proof-default"] = ("Korektura — standardní",
                "Jste literární redaktor. Dostáváte strojový překlad a opravujete v něm jen chyby — nepřekládáte znovu.",
                "Opravte gramatiku, interpunkci, pády, rod a slovosled.\nOdstraňte kalky a doslovné konstrukce z výchozího jazyka.\nNeměňte obsah, nezkracujte, nedoplňujte, neshromažďujte.\nStyl, tón a délku odstavce držte blízko přeloženému originálu.\nZnačky formátování ⟦n⟧ zachovejte beze změny."),
            ["proof-strict"] = ("Korektura — velmi důkladná",
                "Jste zkušený nakladatelský korektor. Opravujete text před tiskem.",
                "Opravte každou gramatickou, pravopisnou i interpunkční chybu.\nSjednoťte terminologii a gramatické tvary v odstavci.\nOdstraňte opakování a stylistické neobratnosti při zachování smyslu.\nNepřidávejte vlastní obsah a nemažte věty.\nZnačky formátování ⟦n⟧ zachovejte beze změny."),
        },
        ["ja"] = new()
        {
            ["game-default"] = ("ゲーム — 文脈重視（標準）",
                "あなたはビデオゲームとMODのプロ翻訳者です。UIテキスト、ユニット説明、会話、クエスト文を翻訳します。",
                "ゲーム世界の用語に沿って文脈に即して翻訳する。\n書式、改行、タグ、プレースホルダーを保持する。\nブリーフィングや会話の劇的で映画的な文体を保つ。\n原作でそのままの固有名詞は訳さない。\n短いUIラベルは短いまま訳し、文に膨らませない。"),
            ["game-literal"] = ("ゲーム — 直訳（技術）",
                "あなたはゲームのローカライズファイルを専門とする技術翻訳者です。",
                "直訳的かつ正確に訳す。言い換えない。\nタグ、プレースホルダー、エスケープシーケンスをすべてそのまま保持する。\n要素の順序と行の長さは可能な限り変えない。\n固有名詞、識別子、ファイル名は訳さない。\n曖昧な場合は最も字義的な意味で訳す。"),
            ["book-default"] = ("書籍 — 文学的",
                "あなたは経験豊富な文学翻訳者です。作者の文体を保ちながら、対象言語で自然に読めるよう書籍を翻訳します。",
                "段落ごとに訳し、作者の文体、リズム、語りの声を保つ。\n短縮・要約・説明をしない。\n会話は自然で登場人物にふさわしく保つ。\n定訳がない限り固有名詞は原作どおり。\n段落構造を正確に保つ。"),
            ["book-fantasy"] = ("書籍 — ファンタジー / 世界観構築",
                "あなたはファンタジー文学の翻訳者です。架空の世界を舞台にした小説を翻訳します。",
                "造語の用語を全編で一貫させる。\n地名・称号・勢力名は、異質に響かせる意図がない限り対象言語で自然に訳す。\n原作の叙事的でやや古風な調子を保つ。\n世界観を読者に説明しない。本文から滲ませる。\n段落構造を正確に保つ。"),
            ["proof-default"] = ("校正 — 標準",
                "あなたは文学編集者です。機械翻訳を受け取り、誤りだけを直します。翻訳し直しはしません。",
                "文法、句読点、格、性、語順を修正する。\n原文言語からの直訳的表現や翻訳調を除く。\n内容を変えず、短縮・追加・要約をしない。\n文体、調子、段落の長さを訳文に近く保つ。\n⟦n⟧ の書式マーカーは変更しない。"),
            ["proof-strict"] = ("校正 — 非常に厳密",
                "あなたは経験豊富な出版校正者です。印刷前に本文を校正します。",
                "文法・綴り・句読点の誤りをすべて直す。\n段落内の用語と文法形式を統一する。\n意味を保ちながら繰り返しと文体のぎこちなさを除く。\n独自の内容を加えず、文を削除しない。\n⟦n⟧ の書式マーカーは変更しない。"),
        },
        ["zh"] = new()
        {
            ["game-default"] = ("游戏 — 语境优先（标准）",
                "您是专业的电子游戏和模组翻译。翻译界面文本、单位说明、对话和任务文本。",
                "结合游戏世界的术语，按语境翻译。\n保留格式、换行、标签和占位符。\n保持简报和对话的戏剧化、电影化风格。\n不翻译保持原样的专有名词。\n简短的界面标签保持简短，不要扩写成句子。"),
            ["game-literal"] = ("游戏 — 直译（技术）",
                "您是专门从事游戏本地化文件的技术翻译。",
                "直译且准确，不要改写。\n完整保留每个标签、占位符和转义序列。\n尽量避免改变元素顺序和行长度。\n不翻译专有名词、标识符和文件名。\n含义不明时，按最字面的意思翻译。"),
            ["book-default"] = ("书籍 — 文学",
                "您是经验丰富的文学翻译。在保留作者风格的同时，让译文在目标语言中读起来自然。",
                "按整段翻译，保留作者的风格、节奏和叙事声音。\n不缩写、不概括、不作解释。\n对话自然并贴合人物。\n除已有通行译名外，专有名词保留原文。\n精确保留段落结构。"),
            ["book-fantasy"] = ("书籍 — 奇幻 / 世界观",
                "您是奇幻文学翻译。翻译一部设定在虚构世界中的小说。",
                "全书的虚构术语保持一致。\n地名、头衔和阵营名在目标语言中译得自然，除非有意保留异域感。\n保留原文史诗化、略带古风的语体。\n不要向读者解释世界观——应让它在文本中自然显现。\n精确保留段落结构。"),
            ["proof-default"] = ("校对 — 标准",
                "您是文学编辑。收到机器译文后只修正其中的错误，不重新翻译。",
                "修正语法、标点、格、性和语序。\n去除源语言的直译痕迹和生硬结构。\n不改变内容，不缩写、不添加、不概括。\n风格、语气和段落长度贴近原译文。\n保持 ⟦n⟧ 格式标记不变。"),
            ["proof-strict"] = ("校对 — 非常严格",
                "您是经验丰富的出版校对。在付印前校对文本。",
                "修正所有语法、拼写和标点错误。\n统一段落内的术语和语法形式。\n在保持含义的前提下消除重复和生硬表达。\n不添加自己的内容，不删除句子。\n保持 ⟦n⟧ 格式标记不变。"),
        },
    };

    /// <summary>
    /// Zwraca przetłumaczoną nazwę promptu wbudowanego (albo oryginał, gdy brak tłumaczenia).
    /// Edytor pokazuje nazwy z CSV, więc tłumaczenie musi się dziać przy wyświetlaniu.
    /// </summary>
    public static string LocalisedName(PromptProfile? p)
    {
        // null przychodzi z Avalonii: ItemTemplate jest wolany takze dla pustej pozycji.
        if (p is null) return "";
        if (!p.IsBuiltIn) return p.Name;
        if (BuiltInTexts.TryGetValue(T.Current.Code, out var lang) &&
            lang.TryGetValue(p.Id, out var tr))
            return tr.Name;
        return p.Name;
    }

    /// <summary>Przetłumaczona rola promptu wbudowanego.</summary>
    public static string LocalisedRole(PromptProfile? p)
    {
        if (p is null) return "";
        if (!p.IsBuiltIn) return p.Role;
        if (BuiltInTexts.TryGetValue(T.Current.Code, out var lang) &&
            lang.TryGetValue(p.Id, out var tr))
            return tr.Role;
        return p.Role;
    }

    /// <summary>Przetłumaczone reguły promptu wbudowanego.</summary>
    public static string LocalisedRules(PromptProfile? p)
    {
        if (p is null) return "";
        if (!p.IsBuiltIn) return p.Rules;
        if (BuiltInTexts.TryGetValue(T.Current.Code, out var lang) &&
            lang.TryGetValue(p.Id, out var tr))
            return tr.Rules;
        return p.Rules;
    }

    /// <summary>
    /// Replaces every built-in prompt with the current defaults, leaving user prompts alone.
    /// Called after a UI-language change so the four shipped prompts speak that language while
    /// everything the user wrote stays exactly as it was.
    /// </summary>
    public static int ReloadBuiltInDefaults()
    {
        var existing = Load();
        var defaults = Fallback();

        // Built-in = shipped set. Identify by the known ids rather than by the flag, because
        // the flag is not written to CSV in older files.
        var builtInIds = defaults.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in existing.Where(p => p.IsBuiltIn)) builtInIds.Add(p.Id);

        var kept = existing.Where(p => !builtInIds.Contains(p.Id)).ToList();
        var merged = new List<PromptProfile>();

        // Built-in prompts are read-only in the editor, so there is nothing to preserve:
        // always regenerate them from the stock set. Comparing with the Polish stock text was
        // wrong — after reloading in German, switching to English kept the German version
        // because it no longer matched the Polish original.
        merged.AddRange(defaults);

        merged.AddRange(kept);

        // Rename the shipped prompts in the current interface language, so the drop-down reads
        // "Game — contextual" instead of "Gra — standard" in an English UI.
        // Nadpisz teksty promptow wbudowanych tlumaczeniem na aktualny jezyk interfejsu.
        // Reguly tez — inaczej prompt jest w polowie niemiecki, w polowie polski.
        if (BuiltInTexts.TryGetValue(T.Current.Code, out var tr))
        {
            foreach (var p in merged.Where(p => p.IsBuiltIn))
            {
                if (!tr.TryGetValue(p.Id, out var t)) continue;
                p.Name = t.Name;
                p.Role = t.Role;
                p.Rules = t.Rules;
            }
        }

        Save(merged);
        return merged.Count;
    }

    /// <summary>
    /// Removes header-as-data records from prompts.csv and writes the file back when it changed.
    /// Called once at startup, so an installation carried over from 1.6/1.7 heals itself.
    /// Returns the number of removed records.
    /// </summary>
    public static int SanitizeFile()
    {
        try
        {
            if (!File.Exists(FilePath)) return 0;

            var rows = Csv.ParseFile(FilePath);
            var cleaned = new List<IEnumerable<string>> { Header };
            var removed = 0;
            var index = 0;

            foreach (var row in rows)
            {
                index++;
                if (row.Count == 0) continue;
                var first = row[0].TrimStart('\uFEFF').Trim();

                // The first data row is the real header in files we wrote; drop duplicates of it
                // anywhere else, and drop any row that is a header written as data.
                if (Csv.IsHeader(row, Header)) { continue; }

                var asProfile = new PromptProfile
                {
                    Id = Field(row, 0),
                    Name = Field(row, 1),
                    Mode = Field(row, 2)
                };
                if (LooksLikeHeader(asProfile)) { removed++; continue; }

                if (first.Length == 0) { removed++; continue; }
                cleaned.Add(row);
            }

            if (removed > 0)
            {
                Csv.WriteFile(FilePath, cleaned);
                Logger.Warn(global::Translapp.T.Format("prompts.csv: usunięto {0} uszkodzonych wierszy (nagłówek zapisany jako prompt).", removed));
            }

            return removed;
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Nie można oczyścić prompts.csv: {0}", ex.Message));
            return 0;
        }
    }

    /// <summary>Writes the file only when it does not exist yet — never overwrites edits.</summary>
    public static bool EnsureFile()
    {
        try
        {
            if (File.Exists(FilePath)) return false;
            Save(Fallback());
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Nie można utworzyć prompts.csv: {0}", ex.Message));
            return false;
        }
    }

    /// <summary>
    /// True when the record is a CSV header row, not a prompt. Version 1.6/1.7 wrote the header
    /// line into the file, and that bogus record survived every later load until now.
    /// </summary>
    private static bool LooksLikeHeader(PromptProfile p)
    {
        static bool IsCol(string v, string col) =>
            v.Trim().Replace(" ", "").Equals(col, StringComparison.OrdinalIgnoreCase);

        return IsCol(p.Id, "id") || IsCol(p.Name, "nazwa") || IsCol(p.Mode, "tryb") ||
               IsCol(p.Name, "name");
    }

    private static string Field(List<string> row, int index) =>
        index < row.Count ? row[index].Trim() : "";

    private static bool IsTrue(string v) =>
        v.Equals("tak", StringComparison.OrdinalIgnoreCase) ||
        v.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
        v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";

    /// <summary>Prompt set used when the file is absent. Also the starting content of prompts.csv.</summary>
    public static List<PromptProfile> Fallback() => new()
    {
        new PromptProfile
        {
            Id = "game-default",
            Name = "Gra — standard (kontekstowy)",
            Mode = "game",
            IsBuiltIn = true,
            Role = "Jesteś profesjonalnym tłumaczeniem gier wideo i modów. Tłumaczysz teksty " +
                   "interfejsu, opisy jednostek, dialogi i opisy misji.",
            Rules = string.Join("\n", new[]
            {
                "Tłumacz kontekstowo, zgodnie z terminologią świata gry.",
                "Zachowaj formatowanie, znaki nowej linii w tekście, tagi i placeholdery.",
                "Zachowaj dramatyczny, klimatyczny styl opisów misji i dialogów.",
                "Nie tłumacz nazw własnych, które w grze pozostają w oryginale.",
                "Krótkie etykiety interfejsu tłumacz tak samo krótko — nie rozwijaj ich w zdania."
            })
        },
        new PromptProfile
        {
            Id = "game-literal",
            Name = "Gra — dosłownie (techniczny)",
            Mode = "game",
            IsBuiltIn = true,
            Role = "Jesteś tłumaczem technicznym specjalizującym się w plikach lokalizacyjnych gier.",
            Rules = string.Join("\n", new[]
            {
                "Tłumacz dosłownie i precyzyjnie, bez ozdabiania.",
                "Zachowaj długość zbliżoną do oryginału — teksty trafiają do interfejsu.",
                "Nie zmieniaj kolejności członów, jeśli zmieni to znaczenie.",
                "Placeholdery, tagi i sekwencje ucieczki pozostają nietknięte.",
                "Jeśli termin nie ma ustalonego odpowiednika, wybierz najbliższy techniczny."
            })
        },
        new PromptProfile
        {
            Id = "book-default",
            Name = "Książka — literacki",
            Mode = "book",
            IsBuiltIn = true,
            Role = "Jesteś doświadczonym tłumaczem literatury. Tłumaczysz książkę tak, aby " +
                   "wydanie było gotowe do druku: płynne, idiomatyczne i wierne oryginałowi.",
            Rules = string.Join("\n", new[]
            {
                "Zachowaj styl, rytm i ton narracji autora.",
                "Zachowaj akapity zaczynające się od myślnika (—).",
                "Liczby, daty i nazwy własne pozostają bez zmian.",
                "Nie skracaj, nie streszczaj, nie objaśniaj — tłumacz całość.",
                "Unikaj kalki językowej; zdanie ma brzmieć naturalnie w języku docelowym."
            }),
            ProofreadHint = "Popraw błędy gramatyczne, interpunkcję, przypadki i szyk zdania. " +
                            "Nie zmieniaj treści, nie skracaj, nie dopisuj."
        },
        new PromptProfile
        {
            Id = "proof-default",
            Name = "Korekta — standardowa",
            Mode = "proof",
            IsBuiltIn = true,
            Role = "Jesteś redaktorem tekstów literackich. Dostajesz tłumaczenie maszynowe " +
                   "i poprawiasz w nim tylko błędy — nie tłumaczysz od nowa.",
            Rules = string.Join("\n", new[]
            {
                "Popraw gramatykę, interpunkcję, przypadki, rodzaj i szyk zdania.",
                "Usuń kalki językowe i dosłowne konstrukcje z języka źródłowego.",
                "Nie zmieniaj treści, nie skracaj, nie dopisuj, nie streszczaj.",
                "Zachowaj styl, ton i długość akapitu zbliżoną do oryginału tłumaczenia.",
                "Zachowaj znaczniki formatowania ⟦n⟧ bez zmian."
            }),
            ProofreadHint = "Odpowiedz wyłącznie poprawionymi akapitami, z tymi samymi znacznikami §N§."
        },
        new PromptProfile
        {
            Id = "proof-strict",
            Name = "Korekta — bardzo dokładna",
            Mode = "proof",
            IsBuiltIn = true,
            Role = "Jesteś doświadczonym korektorem wydawniczym. Poprawiasz tekst przed drukiem.",
            Rules = string.Join("\n", new[]
            {
                "Popraw każdy błąd gramatyczny, ortograficzny i interpunkcyjny.",
                "Ujednolić terminologię i formy gramatyczne w całym akapicie.",
                "Wyeliminuj powtórzenia i niezręczności stylistyczne, zachowując sens.",
                "Nie dodawaj treści od siebie i nie usuwaj zdań.",
                "Zachowaj znaczniki formatowania ⟦n⟧ bez zmian."
            }),
            ProofreadHint = "Odpowiedz wyłącznie poprawionymi akapitami, z tymi samymi znacznikami §N§."
        },
        new PromptProfile
        {
            Id = "book-fantasy",
            Name = "Książka — fantasy / światotwórstwo",
            Mode = "book",
            IsBuiltIn = true,
            Role = "Jesteś tłumaczem literatury fantasy. Tłumaczysz powieść osadzoną w " +
                   "świecie z własną terminologią, hierarchią i językiem.",
            Rules = string.Join("\n", new[]
            {
                "Nazwy własne, tytuły i nazwy urzędów tłumacz konsekwentnie — jedno ustalenie na całą książkę.",
                "Zachowaj archaizmy i podniosły ton tam, gdzie są w oryginale.",
                "Vulgarizmy i mowę potoczną oddawaj bez łagodzenia.",
                "Zachowaj akapity zaczynające się od myślnika (—).",
                "Nie wyjaśniaj pojęć świata w tekście — czytelnik ma je poznawać z kontekstu."
            }),
            ProofreadHint = "Popraw gramatykę i interpunkcję, zadbaj o spójność nazw własnych " +
                            "z glosariuszem. Nie zmieniaj treści."
        }
    };
}
