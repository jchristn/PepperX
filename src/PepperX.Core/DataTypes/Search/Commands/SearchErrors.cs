namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Globalization;

    /// <summary>
    /// RediSearch 8.12.1's error texts, so the command parser and the engine reply with exactly what Redis sends.
    /// A query error is its code's prefix (for example <c>SEARCH_PARSE_ARGS </c>) followed by the message
    /// (<c>QueryError_SetError</c>, <c>QueryError_SetWithUserDataFmt</c>); some commands reply with plain text and
    /// no prefix (<c>RedisModule_ReplyWithError</c>), which these members return as-is.
    /// </summary>
    public static class SearchErrors
    {
        #region Public-Members

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_GENERIC</c>.
        /// </summary>
        public static string GenericPrefix => "SEARCH_GENERIC ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_SYNTAX</c>.
        /// </summary>
        public static string SyntaxPrefix => "SEARCH_SYNTAX ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_PARSE_ARGS</c>.
        /// </summary>
        public static string ParseArgsPrefix => "SEARCH_PARSE_ARGS ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_ADD_ARGS</c>.
        /// </summary>
        public static string AddArgsPrefix => "SEARCH_ADD_ARGS ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_INVAL</c>.
        /// </summary>
        public static string InvalidPrefix => "SEARCH_QUERY_BAD ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_BAD_ATTR</c>.
        /// </summary>
        public static string BadAttributePrefix => "SEARCH_ATTR_BAD ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_LIMIT</c>.
        /// </summary>
        public static string LimitPrefix => "SEARCH_LIMIT_OVER ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_NO_INDEX</c>.
        /// </summary>
        public static string NoIndexPrefix => "SEARCH_INDEX_NOT_FOUND ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_INDEX_EXISTS</c>.
        /// </summary>
        public static string IndexExistsPrefix => "SEARCH_INDEX_EXISTS ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_BAD_VAL</c>.
        /// </summary>
        public static string BadValuePrefix => "SEARCH_VALUE_BAD ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_ARG_UNRECOGNIZED</c>.
        /// </summary>
        public static string ArgUnrecognizedPrefix => "SEARCH_ARG_UNRECOGNIZED ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_NO_OPTION</c>.
        /// </summary>
        public static string NoOptionPrefix => "SEARCH_OPTION_INVALID ";

        /// <summary>
        /// Prefix of <c>QUERY_ERROR_CODE_BAD_OPTION</c>.
        /// </summary>
        public static string BadOptionPrefix => "SEARCH_OPTION_BAD ";

        /// <summary>
        /// <c>QUERY_ERROR_CODE_ARG_UNRECOGNIZED</c>'s default text, which <c>FT.DROPINDEX</c> and <c>FT._LIST</c>
        /// reply for an unexpected trailing argument.
        /// </summary>
        public static string ArgUnrecognized => "SEARCH_ARG_UNRECOGNIZED Unknown argument";

        /// <summary>
        /// <c>FT.ALIASADD</c> and <c>FT.ALIASUPDATE</c> when the target index does not exist or is itself an alias.
        /// </summary>
        public static string AliasTargetNotFound => "SEARCH_INDEX_NOT_FOUND Unknown index name (or name is an alias itself)";

        /// <summary>
        /// <c>FT.ALIASADD</c> when the alias is the name of an index (<c>QUERY_ERROR_CODE_ALIAS_CONFLICT</c>).
        /// </summary>
        public static string AliasConflict => "SEARCH_ALIAS_CONFLICT Alias conflicts with an existing index name";

        /// <summary>
        /// <c>FT.ALIASADD</c> when the alias already points at an index.
        /// </summary>
        public static string AliasExists => "SEARCH_INDEX_EXISTS Alias already exists";

        /// <summary>
        /// <c>FT.ALIASDEL</c> when the alias does not exist (plain text, no prefix).
        /// </summary>
        public static string AliasDoesNotExist => "Alias does not exist";

        /// <summary>
        /// <c>FT.ALIASDEL</c> when the name is an index rather than one of its aliases.
        /// </summary>
        public static string AliasNotOfSpec => "SEARCH_INDEX_NOT_FOUND Alias does not belong to provided spec";

        /// <summary>
        /// <c>FT.SYNADD</c>, which 8.12.1 still registers but no longer implements.
        /// </summary>
        public static string SynAddUnsupported => "No longer supported, use FT.SYNUPDATE";

        /// <summary>
        /// <c>FT.SYNUPDATE</c> past <c>SYNONYM_MAX_TERMS</c>.
        /// </summary>
        public static string SynonymMaxTerms => "Maximum synonym terms limit reached";

        /// <summary>
        /// <c>FT.SYNUPDATE</c> past the group ids per term limit.
        /// </summary>
        public static string SynonymMaxGroupIds => "Maximum group IDs per term limit reached";

        /// <summary>
        /// <c>FT.TAGVALS</c> for a field the index does not have.
        /// </summary>
        public static string NoSuchField => "SEARCH_ATTR_BAD No such field";

        /// <summary>
        /// <c>FT.TAGVALS</c> for a field that is not a TAG field.
        /// </summary>
        public static string NotATagField => "SEARCH_ATTR_BAD Not a tag field";

        /// <summary>
        /// <c>FT.CURSOR READ</c> and <c>FT.CURSOR DEL</c> when the id is not an integer.
        /// </summary>
        public static string BadCursorId => "Bad cursor ID";

        /// <summary>
        /// <c>FT.CURSOR DEL</c> when no such cursor exists.
        /// </summary>
        public static string CursorDoesNotExist => "Cursor does not exist";

        /// <summary>
        /// <c>FT.PROFILE</c> with <c>WITHCURSOR</c> anywhere after the index name.
        /// </summary>
        public static string ProfileNoCursor => "FT.PROFILE does not support cursor";

        /// <summary>
        /// <c>FT.PROFILE</c> when the query type is not one of the three.
        /// </summary>
        public static string ProfileNoQueryType => "No `SEARCH`, `AGGREGATE`, or `HYBRID` provided";

        /// <summary>
        /// <c>FT.PROFILE</c> without the <c>QUERY</c> keyword.
        /// </summary>
        public static string ProfileNoQueryKeyword => "The QUERY keyword is expected";

        /// <summary>
        /// <c>FT.CREATE</c> on a database other than 0.
        /// </summary>
        public static string CreateNotDbZero => "Cannot create index on db != 0";

        /// <summary>
        /// <c>FT.ALTER</c> without <c>SCHEMA</c>.
        /// </summary>
        public static string AlterNeedsSchema => "ALTER must be followed by SCHEMA";

        /// <summary>
        /// <c>FT.ALTER ... SCHEMA</c> without <c>ADD</c>.
        /// </summary>
        public static string AlterUnknownAction => "Unknown action passed to ALTER SCHEMA";

        /// <summary>
        /// <c>FT.ALTER ... SCHEMA ADD</c> with nothing after it.
        /// </summary>
        public static string AlterNoFields => "No fields provided";

        /// <summary>
        /// <c>FT.SPELLCHECK</c> with <c>DISTANCE</c> last.
        /// </summary>
        public static string SpellCheckDistanceMissing => "DISTANCE arg is given but no DISTANCE comes after";

        /// <summary>
        /// <c>FT.SPELLCHECK</c> with a distance outside 1 to 4.
        /// </summary>
        public static string SpellCheckDistanceBad => "bad distance given, distance must be a natural number between 1 to 4";

        /// <summary>
        /// <c>FT.SPELLCHECK</c> with <c>TERMS</c> not followed by two arguments.
        /// </summary>
        public static string SpellCheckTermsMissing => "TERM arg is given but no TERM params comes after";

        /// <summary>
        /// <c>FT.SPELLCHECK ... TERMS x</c> where x is neither <c>INCLUDE</c> nor <c>EXCLUDE</c>.
        /// </summary>
        public static string SpellCheckTermsBad => "bad format, exclude/include operation was not given";

        /// <summary>
        /// <c>FT.SUGADD</c> and <c>FT.SUGGET</c> on a key of another type.
        /// </summary>
        public static string WrongType => "WRONGTYPE Operation against a key holding the wrong kind of value";

        /// <summary>
        /// <c>FT.SUGADD</c> with a score that is not a number.
        /// </summary>
        public static string SuggestionInvalidScore => "ERR invalid score";

        /// <summary>
        /// <c>FT.SUGGET</c> with a prefix longer than 400 bytes (<c>TRIE_MAX_PREFIX</c> runes).
        /// </summary>
        public static string SuggestionInvalidQueryLength => "Invalid query length";

        /// <summary>
        /// <c>FT.CONFIG SET</c> on an option that cannot change at runtime.
        /// </summary>
        public static string ConfigNotModifiable => "SEARCH_OPTION_BAD Not modifiable at runtime";

        /// <summary>
        /// <c>FT.CONFIG SET</c> on an unknown option.
        /// </summary>
        public static string ConfigNoSuchOption => "SEARCH_OPTION_INVALID Invalid option";

        /// <summary>
        /// <c>FT.SEARCH</c> and <c>FT.AGGREGATE</c> without a query string.
        /// </summary>
        public static string NoQueryString => "SEARCH_PARSE_ARGS No query string provided";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>SEARCH_INDEX_NOT_FOUND Index not found: name</c>, the reply of every command that names a missing index.
        /// </summary>
        /// <param name="indexName">Index name as given.</param>
        /// <returns>Message.</returns>
        public static string IndexNotFound(string indexName)
        {
            return NoIndexPrefix + "Index not found: " + indexName;
        }

        /// <summary>
        /// Redis's arity error for a module command, which keeps the registered upper-case name
        /// (<c>ERR wrong number of arguments for 'FT.SEARCH' command</c>; subcommands as <c>FT.CURSOR|READ</c>).
        /// </summary>
        /// <param name="fullName">Registered full name.</param>
        /// <returns>Message.</returns>
        public static string WrongArity(string fullName)
        {
            return "ERR wrong number of arguments for '" + fullName + "' command";
        }

        /// <summary>
        /// <c>QueryError_FmtUnknownArg</c>: <c>SEARCH_ARG_UNRECOGNIZED Unknown argument `x` at position n for name</c>,
        /// where n is the argument's index in the command (the command name being 0).
        /// </summary>
        /// <param name="argument">The argument.</param>
        /// <param name="position">Its index in the command.</param>
        /// <param name="context">Parser context name, <c>&lt;main&gt;</c> for the query parsers.</param>
        /// <returns>Message.</returns>
        public static string UnknownArgument(string argument, int position, string context)
        {
            return ArgUnrecognizedPrefix + "Unknown argument `" + argument + "` at position " + position.ToString(CultureInfo.InvariantCulture) + " for " + context;
        }

        /// <summary>
        /// <c>QERR_MKBADARGS_AC</c>: <c>SEARCH_PARSE_ARGS Bad arguments for NAME: reason</c>.
        /// </summary>
        /// <param name="name">Argument name.</param>
        /// <param name="reason">The <c>AC_Strerror</c> text.</param>
        /// <returns>Message.</returns>
        public static string BadArguments(string name, string reason)
        {
            return ParseArgsPrefix + "Bad arguments for " + name + ": " + reason;
        }

        /// <summary>
        /// <c>QUERY_ERROR_CODE_PARSE_ARGS</c> with a message.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <returns>Prefixed message.</returns>
        public static string ParseArgs(string message)
        {
            return ParseArgsPrefix + message;
        }

        /// <summary>
        /// <c>FT.CURSOR READ</c> when no such cursor exists.
        /// </summary>
        /// <param name="cursorId">Cursor id.</param>
        /// <returns>Message.</returns>
        public static string CursorNotFound(long cursorId)
        {
            return "Cursor not found, id: " + cursorId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// <c>FT.SPELLCHECK ... TERMS INCLUDE|EXCLUDE dict</c> naming a dictionary that does not exist.
        /// </summary>
        /// <param name="dictionary">Dictionary name.</param>
        /// <returns>Message.</returns>
        public static string DictionaryDoesNotExist(string dictionary)
        {
            if (dictionary == null) throw new ArgumentNullException(nameof(dictionary));
            return "Dict does not exist: " + dictionary;
        }

        /// <summary>
        /// <c>Parameter not found `name`</c> (<c>QUERY_ERROR_CODE_NO_PARAM</c>), when a query names a parameter
        /// <c>PARAMS</c> did not define.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <returns>Message.</returns>
        public static string ParameterNotFound(string name)
        {
            return "SEARCH_PARAM_NOT_FOUND Parameter not found `" + name + "`";
        }

        #endregion
    }
}
