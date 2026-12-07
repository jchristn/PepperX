namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Stemming;

    /// <summary>
    /// Snowball stemming as RediSearch 8.12.1 applies it: the Snowball 2.1.0 algorithms at the revision RediSearch
    /// builds (libstemmer, plus RediSearch's own Tagalog), ported to C#. <see cref="Stem"/> returns null when the stem
    /// equals the word (ignoring ASCII case), as <c>__sbstemmer_Stem</c> does; RediSearch then indexes and expands the
    /// stem with a leading <c>+</c> (<see cref="StemPrefix"/>).
    /// <para>Thread-safe: each thread keeps its own stemmer instances.</para>
    /// </summary>
    public static class SnowballStemmer
    {
        #region Public-Members

        /// <summary>
        /// The prefix RediSearch puts on a stem in the index and in an expanded query (<c>STEM_PREFIX</c>).
        /// </summary>
        public static char StemPrefix { get; } = '+';

        /// <summary>
        /// Lower-case names of every language, in <see cref="SearchLanguageEnum"/> order of RediSearch's
        /// <c>__langPairs</c> table (alphabetical), as <c>FT.INFO</c> and the parsers spell them.
        /// </summary>
        public static IReadOnlyList<string> LanguageNames { get; } = new string[]
        {
            "arabic", "armenian", "basque", "catalan", "chinese", "danish", "dutch", "english", "finnish", "french",
            "german", "greek", "hindi", "hungarian", "indonesian", "irish", "italian", "lithuanian", "malay", "nepali",
            "norwegian", "portuguese", "romanian", "russian", "serbian", "spanish", "swedish", "tagalog", "tamil",
            "turkish", "yiddish"
        };

        #endregion

        #region Private-Members

        [ThreadStatic]
        private static SnowballProgram?[]? _Cache;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a language by name, ignoring ASCII case (<c>RSLanguage_Find</c>).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="language">Language.</param>
        /// <returns>True when supported.</returns>
        public static bool TryParseLanguage(string? name, out SearchLanguageEnum language)
        {
            language = SearchLanguageEnum.English;
            if (name == null) return false;
            for (int i = 0; i < LanguageNames.Count; i++)
            {
                if (String.Equals(LanguageNames[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    language = FromName(LanguageNames[i]);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The lower-case name of a language (<c>RSLanguage_ToString</c>).
        /// </summary>
        /// <param name="language">Language.</param>
        /// <returns>Name.</returns>
        public static string LanguageName(SearchLanguageEnum language)
        {
            return language.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Whether a language has a stemmer (all but Chinese).
        /// </summary>
        /// <param name="language">Language.</param>
        /// <returns>True when stemmed.</returns>
        public static bool HasStemmer(SearchLanguageEnum language)
        {
            return language != SearchLanguageEnum.Chinese;
        }

        /// <summary>
        /// The raw Snowball stem of a word (without the <c>+</c> prefix), or null when the language has no stemmer
        /// or the stem equals the word ignoring ASCII case. The word should already be normalized (lower case) as
        /// the tokenizer leaves it.
        /// </summary>
        /// <param name="language">Language.</param>
        /// <param name="word">Word.</param>
        /// <returns>Stem or null.</returns>
        public static string? Stem(SearchLanguageEnum language, string word)
        {
            if (word == null) throw new ArgumentNullException(nameof(word));
            SnowballProgram? program = Get(language);
            if (program == null) return null;
            string stem = program.Stem(word);
            if (stem.Length == word.Length && AsciiEqualsIgnoreCase(stem, word)) return null;
            return stem;
        }

        /// <summary>
        /// The raw Snowball stem of a word, even when it equals the word, or null when the language has no stemmer.
        /// The query expander uses this form (<c>StemmerExpander</c> adds <c>+stem</c> always and the bare stem when it
        /// differs from the word).
        /// </summary>
        /// <param name="language">Language.</param>
        /// <param name="word">Word.</param>
        /// <returns>Stem or null.</returns>
        public static string? StemRaw(SearchLanguageEnum language, string word)
        {
            if (word == null) throw new ArgumentNullException(nameof(word));
            SnowballProgram? program = Get(language);
            if (program == null) return null;
            return program.Stem(word);
        }

        #endregion

        #region Private-Methods

        private static SearchLanguageEnum FromName(string name)
        {
            return (SearchLanguageEnum)Enum.Parse(typeof(SearchLanguageEnum), name, true);
        }

        private static bool AsciiEqualsIgnoreCase(string a, string b)
        {
            for (int i = 0; i < a.Length; i++)
            {
                char x = a[i];
                char y = b[i];
                if (x >= 'A' && x <= 'Z') x = (char)(x + 32);
                if (y >= 'A' && y <= 'Z') y = (char)(y + 32);
                if (x != y) return false;
            }
            return true;
        }

        private static SnowballProgram? Get(SearchLanguageEnum language)
        {
            if (_Cache == null) _Cache = new SnowballProgram?[32];
            int index = (int)language;
            SnowballProgram? program = _Cache[index];
            if (program == null)
            {
                program = Create(language);
                _Cache[index] = program;
            }
            return program;
        }

        private static SnowballProgram? Create(SearchLanguageEnum language)
        {
            switch (language)
            {
                case SearchLanguageEnum.English: return new EnglishSnowballStemmer();
                case SearchLanguageEnum.Arabic: return new ArabicSnowballStemmer();
                case SearchLanguageEnum.Basque: return new BasqueSnowballStemmer();
                case SearchLanguageEnum.Catalan: return new CatalanSnowballStemmer();
                case SearchLanguageEnum.Danish: return new DanishSnowballStemmer();
                case SearchLanguageEnum.Dutch: return new DutchSnowballStemmer();
                case SearchLanguageEnum.Finnish: return new FinnishSnowballStemmer();
                case SearchLanguageEnum.French: return new FrenchSnowballStemmer();
                case SearchLanguageEnum.German: return new GermanSnowballStemmer();
                case SearchLanguageEnum.Greek: return new GreekSnowballStemmer();
                case SearchLanguageEnum.Hindi: return new HindiSnowballStemmer();
                case SearchLanguageEnum.Hungarian: return new HungarianSnowballStemmer();
                case SearchLanguageEnum.Italian: return new ItalianSnowballStemmer();
                case SearchLanguageEnum.Indonesian: return new IndonesianSnowballStemmer();
                case SearchLanguageEnum.Irish: return new IrishSnowballStemmer();
                case SearchLanguageEnum.Lithuanian: return new LithuanianSnowballStemmer();
                case SearchLanguageEnum.Nepali: return new NepaliSnowballStemmer();
                case SearchLanguageEnum.Norwegian: return new NorwegianSnowballStemmer();
                case SearchLanguageEnum.Portuguese: return new PortugueseSnowballStemmer();
                case SearchLanguageEnum.Romanian: return new RomanianSnowballStemmer();
                case SearchLanguageEnum.Russian: return new RussianSnowballStemmer();
                case SearchLanguageEnum.Spanish: return new SpanishSnowballStemmer();
                case SearchLanguageEnum.Swedish: return new SwedishSnowballStemmer();
                case SearchLanguageEnum.Tamil: return new TamilSnowballStemmer();
                case SearchLanguageEnum.Turkish: return new TurkishSnowballStemmer();
                case SearchLanguageEnum.Armenian: return new ArmenianSnowballStemmer();
                case SearchLanguageEnum.Serbian: return new SerbianSnowballStemmer();
                case SearchLanguageEnum.Yiddish: return new YiddishSnowballStemmer();
                case SearchLanguageEnum.Tagalog: return new TagalogSnowballStemmer();
                case SearchLanguageEnum.Malay: return new IndonesianSnowballStemmer();
                default: return null;
            }
        }

        #endregion
    }
}
