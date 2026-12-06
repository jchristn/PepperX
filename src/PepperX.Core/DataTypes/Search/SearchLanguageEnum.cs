namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The languages the Query Engine accepts for <c>LANGUAGE</c> and <c>LANGUAGE_FIELD</c>, in RediSearch 8.12.1's
    /// order (<c>RSLanguage</c>). Every language except Chinese has a Snowball stemmer (Malay uses the Indonesian
    /// one, as RediSearch does); Chinese uses a dictionary segmenter in Redis.
    /// </summary>
    public enum SearchLanguageEnum
    {
        /// <summary>English (the default).</summary>
        English = 0,
        /// <summary>Arabic.</summary>
        Arabic,
        /// <summary>Basque.</summary>
        Basque,
        /// <summary>Catalan.</summary>
        Catalan,
        /// <summary>Chinese.</summary>
        Chinese,
        /// <summary>Danish.</summary>
        Danish,
        /// <summary>Dutch.</summary>
        Dutch,
        /// <summary>Finnish.</summary>
        Finnish,
        /// <summary>French.</summary>
        French,
        /// <summary>German.</summary>
        German,
        /// <summary>Greek.</summary>
        Greek,
        /// <summary>Hindi.</summary>
        Hindi,
        /// <summary>Hungarian.</summary>
        Hungarian,
        /// <summary>Italian.</summary>
        Italian,
        /// <summary>Indonesian.</summary>
        Indonesian,
        /// <summary>Irish.</summary>
        Irish,
        /// <summary>Lithuanian.</summary>
        Lithuanian,
        /// <summary>Nepali.</summary>
        Nepali,
        /// <summary>Norwegian.</summary>
        Norwegian,
        /// <summary>Portuguese.</summary>
        Portuguese,
        /// <summary>Romanian.</summary>
        Romanian,
        /// <summary>Russian.</summary>
        Russian,
        /// <summary>Spanish.</summary>
        Spanish,
        /// <summary>Swedish.</summary>
        Swedish,
        /// <summary>Tamil.</summary>
        Tamil,
        /// <summary>Turkish.</summary>
        Turkish,
        /// <summary>Armenian.</summary>
        Armenian,
        /// <summary>Serbian.</summary>
        Serbian,
        /// <summary>Yiddish.</summary>
        Yiddish,
        /// <summary>Tagalog.</summary>
        Tagalog,
        /// <summary>Malay (stemmed with the Indonesian algorithm).</summary>
        Malay
    }
}
