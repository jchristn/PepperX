namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search;
    using Touchstone.Core;

    /// <summary>
    /// M11E: the text pipeline's language pieces. Snowball stems for every RediSearch language (vectors captured
    /// from the reference Redis 8.12.1 with <c>FT.EXPLAIN ... LANGUAGE l</c>, the <c>+stem(expanded)</c> term),
    /// Double Metaphone codes (vectors produced by RediSearch's own <c>deps/phonetics/double_metaphone.c</c>), and the
    /// default stop-word list.
    /// </summary>
    public static class SearchStemmerSuite
    {
        #region Private-Members

        private const string _Suite = "SearchStemmer";

        /// <summary>
        /// Language, word, Redis's stem (null: no stemmer).
        /// </summary>
        private static readonly string?[][] _Stems = new string?[][]
        {
            new string?[] { "english", "running", "run" },
            new string?[] { "english", "dogs", "dog" },
            new string?[] { "english", "happiness", "happi" },
            new string?[] { "english", "generalization", "general" },
            new string?[] { "english", "connected", "connect" },
            new string?[] { "english", "agreed", "agre" },
            new string?[] { "english", "ponies", "poni" },
            new string?[] { "english", "caresses", "caress" },
            new string?[] { "english", "relational", "relat" },
            new string?[] { "english", "hopefully", "hope" },
            new string?[] { "english", "national", "nation" },
            new string?[] { "english", "skies", "sky" },
            new string?[] { "english", "dying", "die" },
            new string?[] { "english", "news", "news" },
            new string?[] { "english", "cats", "cat" },
            new string?[] { "arabic", "الكتاب", "كتاب" },
            new string?[] { "arabic", "مكتبات", "مكتبا" },
            new string?[] { "arabic", "يكتبون", "يكتب" },
            new string?[] { "arabic", "المدرسة", "مدرس" },
            new string?[] { "armenian", "գրքերը", "գրքերը" },
            new string?[] { "armenian", "մարդկանց", "մարդկ" },
            new string?[] { "armenian", "քաղաքներում", "քաղ" },
            new string?[] { "basque", "etxeetan", "etxe" },
            new string?[] { "basque", "mendiaren", "mendiaren" },
            new string?[] { "basque", "gizonarekin", "gizo" },
            new string?[] { "basque", "liburuak", "liburu" },
            new string?[] { "catalan", "cases", "case" },
            new string?[] { "catalan", "cantaven", "cant" },
            new string?[] { "catalan", "llibres", "llibr" },
            new string?[] { "catalan", "nacionalitat", "nacional" },
            new string?[] { "chinese", "running", null },
            new string?[] { "danish", "hundene", "hund" },
            new string?[] { "danish", "bøgerne", "bøg" },
            new string?[] { "danish", "kvinderne", "kvind" },
            new string?[] { "danish", "spillede", "spilled" },
            new string?[] { "dutch", "lopen", "lop" },
            new string?[] { "dutch", "huizen", "huiz" },
            new string?[] { "dutch", "gelukkig", "gelukk" },
            new string?[] { "dutch", "fietsen", "fiets" },
            new string?[] { "dutch", "vriendelijkheid", "vriendelijk" },
            new string?[] { "finnish", "taloissa", "talo" },
            new string?[] { "finnish", "kirjoittamassa", "kirjoittam" },
            new string?[] { "finnish", "kauniimpi", "kauniimp" },
            new string?[] { "finnish", "koirien", "koir" },
            new string?[] { "french", "continuation", "continu" },
            new string?[] { "french", "mangeaient", "mang" },
            new string?[] { "french", "nationales", "national" },
            new string?[] { "french", "heureusement", "heureux" },
            new string?[] { "french", "châteaux", "château" },
            new string?[] { "german", "häuser", "haus" },
            new string?[] { "german", "laufenden", "laufend" },
            new string?[] { "german", "freundschaften", "freundschaft" },
            new string?[] { "german", "gegangen", "gegang" },
            new string?[] { "german", "straßen", "strass" },
            new string?[] { "greek", "ανθρώπους", "ανθρωπ" },
            new string?[] { "greek", "σπίτια", "σπιτ" },
            new string?[] { "greek", "γράφουν", "γραφ" },
            new string?[] { "hindi", "लड़कों", "लड़क" },
            new string?[] { "hindi", "किताबें", "किताब" },
            new string?[] { "hindi", "जाता", "ज" },
            new string?[] { "hungarian", "házakban", "ház" },
            new string?[] { "hungarian", "emberekkel", "ember" },
            new string?[] { "hungarian", "kutyaknak", "kuty" },
            new string?[] { "indonesian", "membacakan", "baca" },
            new string?[] { "indonesian", "pembangunan", "bangun" },
            new string?[] { "indonesian", "perjalanan", "jalan" },
            new string?[] { "indonesian", "kebersihan", "bersih" },
            new string?[] { "irish", "bhfuinneog", "fuinneog" },
            new string?[] { "irish", "gcathracha", "cathracha" },
            new string?[] { "irish", "leabhair", "leabhair" },
            new string?[] { "irish", "tsláinte", "sláinte" },
            new string?[] { "italian", "abbandonata", "abbandon" },
            new string?[] { "italian", "correvano", "corr" },
            new string?[] { "italian", "nazionali", "nazional" },
            new string?[] { "italian", "felicità", "felic" },
            new string?[] { "lithuanian", "namuose", "nam" },
            new string?[] { "lithuanian", "žmonėms", "žmon" },
            new string?[] { "lithuanian", "knygomis", "knyg" },
            new string?[] { "malay", "membacakan", "baca" },
            new string?[] { "malay", "kebersihan", "bersih" },
            new string?[] { "malay", "perjalanan", "jalan" },
            new string?[] { "nepali", "किताबहरू", "किताब" },
            new string?[] { "nepali", "घरमा", "घर" },
            new string?[] { "nepali", "गर्दैछ", "गर्" },
            new string?[] { "norwegian", "hundene", "hund" },
            new string?[] { "norwegian", "bilene", "bil" },
            new string?[] { "norwegian", "kvinnene", "kvinn" },
            new string?[] { "norwegian", "spilte", "spilt" },
            new string?[] { "portuguese", "meninos", "menin" },
            new string?[] { "portuguese", "cantavam", "cant" },
            new string?[] { "portuguese", "nacionalidade", "nacional" },
            new string?[] { "portuguese", "corações", "coraçõ" },
            new string?[] { "romanian", "copiilor", "cop" },
            new string?[] { "romanian", "frumoasele", "frumoas" },
            new string?[] { "romanian", "cartea", "cart" },
            new string?[] { "romanian", "naționale", "național" },
            new string?[] { "russian", "бегающий", "бега" },
            new string?[] { "russian", "книгами", "книг" },
            new string?[] { "russian", "счастливые", "счастлив" },
            new string?[] { "russian", "города", "город" },
            new string?[] { "serbian", "kucama", "kuc" },
            new string?[] { "serbian", "градовима", "gradov" },
            new string?[] { "serbian", "prijateljima", "prijatelj" },
            new string?[] { "spanish", "corriendo", "corr" },
            new string?[] { "spanish", "naciones", "nacion" },
            new string?[] { "spanish", "felicidades", "felic" },
            new string?[] { "spanish", "canciones", "cancion" },
            new string?[] { "swedish", "hundarna", "hund" },
            new string?[] { "swedish", "böckerna", "böck" },
            new string?[] { "swedish", "springande", "spring" },
            new string?[] { "swedish", "vänligheten", "vän" },
            new string?[] { "tagalog", "kumakain", "kain" },
            new string?[] { "tagalog", "pinakamaganda", "ganda" },
            new string?[] { "tagalog", "naglalaro", "laro" },
            new string?[] { "tagalog", "mabuti", "buti" },
            new string?[] { "tamil", "புத்தகங்கள்", "புத்தகம்" },
            new string?[] { "tamil", "வீடுகளில்", "வீடு" },
            new string?[] { "tamil", "படித்தான்", "படி" },
            new string?[] { "turkish", "kitapları", "kitap" },
            new string?[] { "turkish", "evlerden", "ev" },
            new string?[] { "turkish", "çocukların", "çocuk" },
            new string?[] { "turkish", "gidiyorum", "gidiyor" },
            new string?[] { "yiddish", "ביכער", "ביכ" },
            new string?[] { "yiddish", "קינדער", "קינד" },
            new string?[] { "yiddish", "געשריבן", "שרײב" }
        };

        /// <summary>
        /// Word, primary code, secondary code (empty: none).
        /// </summary>
        private static readonly string[][] _Metaphone = new string[][]
        {
            new string[] { "Thompson", "TMPS", "TMPS" },
            new string[] { "Smith", "SM0", "XMT" },
            new string[] { "Schmidt", "XMT", "SMT" },
            new string[] { "Jose", "HS", "HS" },
            new string[] { "San Jacinto", "SNHS", "SNHS" },
            new string[] { "Xavier", "SF", "SFR" },
            new string[] { "Caesar", "SSR", "SSR" },
            new string[] { "Chianti", "KNT", "KNT" },
            new string[] { "Michael", "MKL", "MXL" },
            new string[] { "Chemistry", "KMST", "KMST" },
            new string[] { "Chorus", "KRS", "KRS" },
            new string[] { "Chore", "XR", "XR" },
            new string[] { "Architect", "ARKT", "ARKT" },
            new string[] { "Orchestra", "ARKS", "ARKS" },
            new string[] { "Orchid", "ARKT", "ARKT" },
            new string[] { "McHugh", "MK", "MK" },
            new string[] { "Czerny", "SRN", "XRN" },
            new string[] { "Focaccia", "FKX", "FKX" },
            new string[] { "McClellan", "MKLL", "MKLL" },
            new string[] { "Bellocchio", "PLX", "PLX" },
            new string[] { "Bacchus", "PKS", "PKS" },
            new string[] { "Accident", "AKST", "AKST" },
            new string[] { "Accede", "AKST", "AKST" },
            new string[] { "Succeed", "SKST", "SKST" },
            new string[] { "Mac Caffrey", "MKFR", "MKFR" },
            new string[] { "Mac Gregor", "MKRK", "MKRK" },
            new string[] { "Edge", "AJ", "AJ" },
            new string[] { "Edgar", "ATKR", "ATKR" },
            new string[] { "Ghislane", "JLN", "JLN" },
            new string[] { "Ghiradelli", "JRTL", "JRTL" },
            new string[] { "Hugh", "H", "H" },
            new string[] { "Bough", "P", "P" },
            new string[] { "Broughton", "PRTN", "PRTN" },
            new string[] { "Laugh", "LF", "LF" },
            new string[] { "McLaughlin", "MKLF", "MKLF" },
            new string[] { "Cough", "KF", "KF" },
            new string[] { "Gough", "KF", "KF" },
            new string[] { "Rough", "RF", "RF" },
            new string[] { "Tough", "TF", "TF" },
            new string[] { "Cagney", "KKN", "KKN" },
            new string[] { "Tagliaro", "TKLR", "TLR" },
            new string[] { "Biaggi", "PJ", "PK" },
            new string[] { "Danger", "TNJR", "TNKR" },
            new string[] { "Ranger", "RNJR", "RNKR" },
            new string[] { "Manger", "MNJR", "MNKR" },
            new string[] { "Gerald", "KRLT", "JRLT" },
            new string[] { "Gypsy", "KPS", "JPS" },
            new string[] { "Rogier", "RJ", "RJR" },
            new string[] { "Hochmeier", "HKMR", "HKMR" },
            new string[] { "Island", "ALNT", "ALNT" },
            new string[] { "Isle", "AL", "AL" },
            new string[] { "Carlisle", "KRLL", "KRLL" },
            new string[] { "Carlysle", "KRLL", "KRLL" },
            new string[] { "Sugar", "XKR", "SKR" },
            new string[] { "Sheim", "SM", "SM" },
            new string[] { "Holzheim", "HLJM", "HLJM" },
            new string[] { "School", "SKL", "SKL" },
            new string[] { "Schooner", "SKNR", "SKNR" },
            new string[] { "Schermerhorn", "XRMR", "SKRM" },
            new string[] { "Schenker", "XNKR", "SKNK" },
            new string[] { "Resnais", "RSN", "RSNS" },
            new string[] { "Artois", "ART", "ARTS" },
            new string[] { "Thomas", "TMS", "TMS" },
            new string[] { "Thames", "TMS", "TMS" },
            new string[] { "Wasserman", "ASRM", "FSRM" },
            new string[] { "Vasserman", "FSRM", "FSRM" },
            new string[] { "Uomo", "AM", "AM" },
            new string[] { "Womo", "AM", "FM" },
            new string[] { "Arnow", "ARN", "ARNF" },
            new string[] { "Arnoff", "ARNF", "ARNF" },
            new string[] { "Filipowicz", "FLPT", "FLPF" },
            new string[] { "Breaux", "PR", "PR" },
            new string[] { "Zhao", "J", "J" },
            new string[] { "Cabrillo", "KPRL", "KPR" },
            new string[] { "Gallegos", "KLKS", "KKS" },
            new string[] { "Dumb", "TM", "TM" },
            new string[] { "Thumb", "0M", "TM" },
            new string[] { "Campbell", "KMPL", "KMPL" },
            new string[] { "Raspberry", "RSPR", "RSPR" },
            new string[] { "Yankelovich", "ANKL", "ANKL" },
            new string[] { "Jankelowicz", "JNKL", "ANKL" },
            new string[] { "Bajador", "PJTR", "PHTR" },
            new string[] { "Knight", "NT", "NT" },
            new string[] { "Gnome", "NM", "NM" },
            new string[] { "Pneumatic", "NMTK", "NMTK" },
            new string[] { "Wright", "RT", "RT" },
            new string[] { "Psychology", "SXLJ", "SKLK" },
            new string[] { "aubrey", "APR", "APR" },
            new string[] { "maurice", "MRS", "MRS" },
            new string[] { "philips", "FLPS", "FLPS" },
            new string[] { "kevin", "KFN", "KFN" },
            new string[] { "atkinson", "ATKN", "ATKN" },
            new string[] { "hello", "HL", "HL" },
            new string[] { "world", "ARLT", "FRLT" },
            new string[] { "running", "RNNK", "RNNK" },
            new string[] { "phonetic", "FNTK", "FNTK" },
            new string[] { "fusion", "FSN", "FXN" },
            new string[] { "nation", "NXN", "NXN" },
            new string[] { "watch", "AX", "FX" },
            new string[] { "judge", "JJ", "AJ" },
            new string[] { "quick", "KK", "KK" },
            new string[] { "brown", "PRN", "PRN" },
            new string[] { "fox", "FKS", "FKS" },
            new string[] { "jumps", "JMPS", "AMPS" },
            new string[] { "lazy", "LS", "LS" },
            new string[] { "dog", "TK", "TK" },
            new string[] { "a", "A", "A" },
            new string[] { "e", "A", "A" },
            new string[] { "i", "A", "A" },
            new string[] { "y", "A", "A" },
            new string[] { "h", "", "" },
            new string[] { "w", "", "" },
            new string[] { "wh", "A", "A" },
            new string[] { "x", "S", "S" },
            new string[] { "xx", "SKS", "SKS" },
            new string[] { "ll", "L", "L" },
            new string[] { "gh", "K", "K" },
            new string[] { "abc", "APK", "APK" },
            new string[] { "123", "", "" },
            new string[] { "hello123", "HL", "HL" },
            new string[] { "café", "KF", "KF" },
            new string[] { "naïve", "NF", "NF" },
            new string[] { "müller", "MLR", "MLR" },
            new string[] { "Ñandú", "NT", "NT" },
            new string[] { "garçon", "KRN", "KRN" },
            new string[] { "jalapeño", "JLP", "ALP" },
            new string[] { "supercalifragilisticexpialidocious", "SPRK", "SPRK" },
            new string[] { "tichner", "TXNR", "TKNR" },
            new string[] { "wachtler", "AKTL", "FKTL" },
            new string[] { "wechsler", "AKSL", "FKSL" },
            new string[] { "ghost", "KST", "KST" },
            new string[] { "aggi", "AJ", "AK" },
            new string[] { "oggi", "AJ", "AK" },
            new string[] { "tagliatelle", "TKLT", "TLTL" },
            new string[] { "hochzeit", "HXST", "HKST" },
            new string[] { "mcclure", "MKLR", "MKLR" },
            new string[] { "cia", "S", "X" },
            new string[] { "ciao", "S", "X" },
            new string[] { "ccia", "X", "X" },
            new string[] { "science", "SNS", "SNS" },
            new string[] { "schwartz", "XRTS", "XFRT" },
            new string[] { "schlesinger", "XLSN", "SLSN" },
            new string[] { "snider", "SNTR", "XNTR" },
            new string[] { "schneider", "XNTR", "SNTR" },
            new string[] { "smart", "SMRT", "XMRT" },
            new string[] { "zola", "SL", "SL" },
            new string[] { "zia", "S", "S" },
            new string[] { "pizza", "PS", "PTS" },
            new string[] { "mozart", "MSRT", "MSRT" },
            new string[] { "witz", "ATS", "FFX" },
            new string[] { "ewski", "ASK", "AFSK" },
            new string[] { "kowalski", "KLSK", "KLSK" },
            new string[] { "jodi", "JT", "AT" },
            new string[] { "jajajaja", "JJJJ", "AHHH" },
            new string[] { "raj", "RJ", "R" },
            new string[] { "stanley", "STNL", "STNL" },
            new string[] { "sz", "S", "X" },
            new string[] { "szabo", "SP", "XP" },
            new string[] { "ach", "AK", "AK" },
            new string[] { "bacher", "PKR", "PKR" },
            new string[] { "macher", "MKR", "MKR" },
            new string[] { "gnocchi", "NX", "NX" },
            new string[] { "the", "0", "T" },
            new string[] { "a b", "AP", "AP" },
            new string[] { "van gogh", "FNKK", "FNKK" },
            new string[] { "von neumann", "FNNM", "FNNM" },
            new string[] { "sanjose", "SNJS", "SNHS" },
            new string[] { "josef", "JSF", "HSF" },
            new string[] { "jose maria", "HSMR", "HSMR" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Fixed("STM-001", "Snowball stems match the reference Redis for every language", () =>
            {
                int checkedCount = 0;
                for (int i = 0; i < _Stems.Length; i++)
                {
                    string?[] v = _Stems[i];
                    SearchLanguageEnum lang;
                    Check.True(SnowballStemmer.TryParseLanguage(v[0], out lang), "language " + v[0]);
                    string? stem = SnowballStemmer.StemRaw(lang, v[1]!);
                    Check.Equal(v[2], stem, v[0] + " " + v[1]);
                    checkedCount++;
                }
                Check.Equal(_Stems.Length, checkedCount, "vectors");
            }));

            cases.Add(Fixed("STM-002", "every language has vectors; Malay stems as Indonesian; Chinese has no stemmer", () =>
            {
                HashSet<string> seen = new HashSet<string>();
                for (int i = 0; i < _Stems.Length; i++) seen.Add(_Stems[i][0]!);
                for (int i = 0; i < SnowballStemmer.LanguageNames.Count; i++)
                {
                    Check.True(seen.Contains(SnowballStemmer.LanguageNames[i]), "vectors for " + SnowballStemmer.LanguageNames[i]);
                }
                Check.Equal(SnowballStemmer.StemRaw(SearchLanguageEnum.Indonesian, "membacakan"),
                    SnowballStemmer.StemRaw(SearchLanguageEnum.Malay, "membacakan"), "malay");
                Check.False(SnowballStemmer.HasStemmer(SearchLanguageEnum.Chinese), "chinese");
                Check.True(SnowballStemmer.StemRaw(SearchLanguageEnum.Chinese, "running") == null, "chinese stem");
            }));

            cases.Add(Fixed("STM-003", "Stem returns null when the stem equals the word; StemRaw always returns it", () =>
            {
                Check.True(SnowballStemmer.Stem(SearchLanguageEnum.English, "news") == null, "news");
                Check.Equal("news", SnowballStemmer.StemRaw(SearchLanguageEnum.English, "news"), "news raw");
                Check.Equal("run", SnowballStemmer.Stem(SearchLanguageEnum.English, "running"), "running");
            }));

            cases.Add(Fixed("STM-004", "language names: case-insensitive lookup, lower-case names", () =>
            {
                SearchLanguageEnum lang;
                Check.True(SnowballStemmer.TryParseLanguage("GeRmAn", out lang) && lang == SearchLanguageEnum.German, "german");
                Check.False(SnowballStemmer.TryParseLanguage("klingon", out lang), "klingon");
                Check.Equal("portuguese", SnowballStemmer.LanguageName(SearchLanguageEnum.Portuguese), "name");
                Check.Equal(31, SnowballStemmer.LanguageNames.Count, "31 languages");
            }));

            cases.Add(Fixed("STM-010", "Double Metaphone codes match RediSearch's C implementation", () =>
            {
                for (int i = 0; i < _Metaphone.Length; i++)
                {
                    string[] v = _Metaphone[i];
                    string primary;
                    string secondary;
                    DoubleMetaphone.Encode(v[0], out primary, out secondary);
                    Check.Equal(v[1], primary, "primary " + v[0]);
                    Check.Equal(v[2], secondary, "secondary " + v[0]);
                }
            }));

            cases.Add(Fixed("STM-011", "phonetic terms: '<' plus the code, null when there is none", () =>
            {
                Check.Equal("<TMPS", DoubleMetaphone.PrimaryTerm("Thompson"), "primary term");
                Check.Equal("<SM0", DoubleMetaphone.PrimaryTerm("smith"), "lower case input");
                Check.Equal("<XMT", DoubleMetaphone.SecondaryTerm("smith"), "secondary term");
                Check.True(DoubleMetaphone.PrimaryTerm("h") == null, "no code for h");
                Check.True(DoubleMetaphone.PrimaryTerm("123") == null, "no code for digits");
                Check.True(DoubleMetaphone.PrimaryTerm(String.Empty) == null, "no code for empty");
                Check.Equal('<', DoubleMetaphone.PhoneticPrefix, "prefix");
            }));

            cases.Add(Fixed("STM-020", "default stop words: RediSearch's list, in order", () =>
            {
                string expected = "a,is,the,an,and,are,as,at,be,but,by,for,if,in,into,it,no,not,of,on,or,such,that,their,then,"
                    + "there,these,they,this,to,was,will,with";
                Check.Equal(expected, String.Join(",", StopWords.DefaultWords), "list");
                Check.Equal(33, StopWords.Default.Count, "count");
            }));

            cases.Add(Fixed("STM-021", "stop words are case-insensitive; custom lists are lower-cased and capped at 1024", () =>
            {
                Check.True(StopWords.Default.Contains("THE"), "THE");
                Check.True(StopWords.Default.Contains("The"), "The");
                Check.False(StopWords.Default.Contains("thee"), "thee");
                Check.False(StopWords.Empty.Contains("the"), "empty list");
                StopWords custom = StopWords.For(new List<string> { "Foo", "BAR" });
                Check.True(custom.Contains("foo") && custom.Contains("bar") && custom.Contains("FOO"), "custom");
                Check.False(custom.Contains("the"), "custom replaces default");
                Check.True(StopWords.For(null) == StopWords.Default, "null means default");
                List<string> many = new List<string>();
                for (int i = 0; i < 1100; i++) many.Add("w" + i);
                StopWords capped = new StopWords(many);
                Check.Equal(1024, capped.Count, "capped");
                Check.False(capped.Contains("w1024"), "word past the cap ignored");
            }));

            return new TestSuiteDescriptor(_Suite, "RediSearch stemming, phonetics and stop words (M11E)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(_Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        #endregion
    }
}
