namespace Test.Shared.Suites.Search
{
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// T-FTS parity scripts (run by <see cref="FtsParity"/> against Redis 8.12.1 and PepperX in database 0). Each
    /// entry is id, name, script. Scripts never send <c>FT.CREATE ... TEXT WEIGHT</c> with <c>WEIGHT</c> as the last
    /// argument (a known crash input of the pinned Redis).
    /// </summary>
    internal static class FtsScripts
    {
        #region Internal-Members

        /// <summary>
        /// The hash fixture every text script starts from (index first, then the documents).
        /// </summary>
        internal const string Docs =
            "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT b TEXT n NUMERIC SORTABLE g TAG SORTABLE loc GEO\n" +
            "HSET {p}d:1 t \"hello world\" b \"the quick brown fox jumps\" n 5 g \"red,blue\" loc \"-122.41,37.77\"\n" +
            "HSET {p}d:2 t \"hello there friend\" b \"lazy dogs are sleeping\" n 7 g blue loc \"-122.27,37.80\"\n" +
            "HSET {p}d:3 t \"goodbye world\" b \"running runners run quickly\" n 1 g green loc \"-73.99,40.73\"\n" +
            "HSET {p}d:4 t \"hello hello hello\" b \"foxes and dogs\" n 12.5 g \"Red\" loc \"2.35,48.85\"\n" +
            "HSET {p}d:5 t \"world of wonders\" b \"brown bears\" n -3 g \"\" loc \"-0.12,51.50\"\n";

        /// <summary>
        /// The scripts.
        /// </summary>
        internal static readonly string[][] All = new string[][]
        {
            new string[] { "T-FTS-P01", "terms, unions, intersections, negation, optional", Docs +
                "FT.SEARCH {p}i hello\n" +
                "FT.SEARCH {p}i \"hello world\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"hello|goodbye\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"hello -world\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"world ~hello\" NOCONTENT WITHSCORES\n" +
                "FT.SEARCH {p}i nosuchterm\n" },
            new string[] { "T-FTS-P02", "phrases, SLOP, INORDER", Docs +
                "FT.SEARCH {p}i \"\\\"hello world\\\"\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"\\\"world hello\\\"\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"quick fox\" SLOP 1 NOCONTENT\n" +
                "FT.SEARCH {p}i \"fox quick\" SLOP 3 INORDER NOCONTENT\n" +
                "FT.SEARCH {p}i \"fox quick\" SLOP 3 NOCONTENT\n" },
            new string[] { "T-FTS-P03", "prefix, suffix, infix, wildcard, fuzzy", Docs +
                "FT.SEARCH {p}i hel* NOCONTENT\n" +
                "FT.SEARCH {p}i *orld NOCONTENT\n" +
                "FT.SEARCH {p}i *ell* NOCONTENT\n" +
                "FT.SEARCH {p}i \"w'*ld'\" NOCONTENT DIALECT 2\n" +
                "FT.SEARCH {p}i %helo% NOCONTENT\n" +
                "FT.SEARCH {p}i %%wrld%% NOCONTENT\n" +
                "FT.SEARCH {p}i %%%gdbye%%% NOCONTENT\n" },
            new string[] { "T-FTS-P04", "stemming, stop words, VERBATIM, NOSTOPWORDS", Docs +
                "FT.SEARCH {p}i runs NOCONTENT\n" +
                "FT.SEARCH {p}i runs VERBATIM NOCONTENT\n" +
                "FT.SEARCH {p}i fox NOCONTENT\n" +
                "FT.SEARCH {p}i \"the fox\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"the fox\" NOSTOPWORDS NOCONTENT\n" +
                "FT.SEARCH {p}i dog NOCONTENT\n" },
            new string[] { "T-FTS-P05", "field modifiers and INFIELDS", Docs +
                "FT.SEARCH {p}i \"@t:hello\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@b:fox\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@t|b:(world|brown)\" NOCONTENT\n" +
                "FT.SEARCH {p}i world INFIELDS 1 b NOCONTENT\n" +
                "FT.SEARCH {p}i \"@t:(hello) @b:(fox)\" NOCONTENT\n" },
            new string[] { "T-FTS-P06", "numeric ranges, exclusive and infinite bounds, FILTER", Docs +
                "FT.SEARCH {p}i \"@n:[5 7]\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n:[(5 7]\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n:[-inf 1]\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n:[(1 +inf]\" NOCONTENT\n" +
                "FT.SEARCH {p}i * FILTER n 0 6 NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n>=7\" NOCONTENT DIALECT 2\n" },
            new string[] { "T-FTS-P07", "tags: separators, case, union, empty", Docs +
                "FT.SEARCH {p}i \"@g:{red}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@g:{blue | green}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"-@g:{blue}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@g:{RED}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@g:{bl*}\" NOCONTENT\n" },
            new string[] { "T-FTS-P08", "geo radius and GEOFILTER", Docs +
                "FT.SEARCH {p}i \"@loc:[-122.4 37.7 50 km]\" NOCONTENT\n" +
                "FT.SEARCH {p}i * GEOFILTER loc -122.4 37.7 10 km NOCONTENT\n" +
                "FT.SEARCH {p}i \"@loc:[2.35 48.85 500 km]\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@loc:[0 0 1 m]\" NOCONTENT\n" },
            new string[] { "T-FTS-P09", "WITHSCORES, scorers, EXPLAINSCORE", Docs +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER TFIDF\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER TFIDF.DOCNORM\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER BM25\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER BM25STD.NORM\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER DISMAX\n" +
                "FT.SEARCH {p}i hello WITHSCORES NOCONTENT SCORER DOCSCORE\n" +
                "FT.SEARCH {p}i hello WITHSCORES EXPLAINSCORE NOCONTENT\n" +
                "FT.SEARCH {p}i hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER TFIDF\n" },
            new string[] { "T-FTS-P10", "SORTBY, LIMIT, WITHSORTKEYS, RETURN with AS", Docs +
                "FT.SEARCH {p}i * SORTBY n NOCONTENT\n" +
                "FT.SEARCH {p}i * SORTBY n DESC LIMIT 1 2 WITHSORTKEYS NOCONTENT\n" +
                "FT.SEARCH {p}i * SORTBY g ASC WITHSORTKEYS NOCONTENT\n" +
                "FT.SEARCH {p}i hello RETURN 2 t n\n" +
                "FT.SEARCH {p}i hello RETURN 3 t AS title\n" +
                "FT.SEARCH {p}i hello LIMIT 0 0\n" +
                "FT.SEARCH {p}i * SORTBY nosuch\n" +
                "FT.SEARCH {p}i * LIMIT 0 2\n" },
            new string[] { "T-FTS-P11", "INKEYS, PARAMS, DIALECT differences", Docs +
                "FT.SEARCH {p}i hello INKEYS 2 {p}d:1 {p}d:4 NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n:[$lo $hi]\" PARAMS 4 lo 2 hi 8 NOCONTENT DIALECT 2\n" +
                "FT.SEARCH {p}i \"hello world\" NOCONTENT DIALECT 1\n" +
                "FT.SEARCH {p}i \"hello world\" NOCONTENT DIALECT 2\n" +
                "FT.SEARCH {p}i \"hello | world -goodbye\" NOCONTENT DIALECT 1\n" +
                "FT.SEARCH {p}i \"hello | world -goodbye\" NOCONTENT DIALECT 2\n" +
                "FT.SEARCH {p}i hello DIALECT 3 RETURN 1 t\n" },
            new string[] { "T-FTS-P12", "SUMMARIZE and HIGHLIGHT", Docs +
                "FT.SEARCH {p}i hello HIGHLIGHT RETURN 1 t\n" +
                "FT.SEARCH {p}i fox HIGHLIGHT FIELDS 1 b TAGS [ ] RETURN 1 b\n" },
            new string[] { "T-FTS-P13", "FT.AGGREGATE GROUPBY with reducers", Docs +
                "FT.AGGREGATE {p}i * GROUPBY 1 @g REDUCE COUNT 0 AS c SORTBY 2 @g ASC\n" +
                "FT.AGGREGATE {p}i * GROUPBY 0 REDUCE SUM 1 @n AS s REDUCE AVG 1 @n AS a REDUCE MIN 1 @n AS mn REDUCE MAX 1 @n AS mx\n" +
                "FT.AGGREGATE {p}i * GROUPBY 0 REDUCE COUNT_DISTINCT 1 @g AS cd REDUCE STDDEV 1 @n AS sd\n" +
                "FT.AGGREGATE {p}i * GROUPBY 0 REDUCE QUANTILE 2 @n 0.5 AS q\n" +
                "FT.AGGREGATE {p}i * GROUPBY 0 REDUCE FIRST_VALUE 4 @t BY @n DESC AS f\n" +
                "FT.AGGREGATE {p}i hello GROUPBY 1 @g REDUCE COUNT 0 SORTBY 2 @g DESC\n" },
            new string[] { "T-FTS-P14", "FT.AGGREGATE LOAD, APPLY, FILTER, SORTBY MAX, LIMIT", Docs +
                "FT.AGGREGATE {p}i * LOAD 2 @t @n\n" +
                "FT.AGGREGATE {p}i * LOAD 1 @n APPLY \"@n*2\" AS d FILTER \"@d>5\"\n" +
                "FT.AGGREGATE {p}i * SORTBY 2 @n DESC MAX 2\n" +
                "FT.AGGREGATE {p}i * SORTBY 2 @n ASC LIMIT 1 2\n" +
                "FT.AGGREGATE {p}i * LOAD 1 @t APPLY \"upper(@t)\" AS u APPLY \"strlen(@t)\" AS l\n" +
                "FT.AGGREGATE {p}i * APPLY \"@b\" AS x\n" +
                "FT.AGGREGATE {p}i * LOAD 1 @n LIMIT 0 2\n" +
                "FT.AGGREGATE {p}i hello ADDSCORES SORTBY 2 @__score DESC\n" },
            new string[] { "T-FTS-P15", "FT.EXPLAIN and FT.EXPLAINCLI", Docs +
                "FT.EXPLAIN {p}i \"hello world\"\n" +
                "FT.EXPLAINCLI {p}i \"hello|world @n:[1 5]\"\n" +
                "FT.EXPLAIN {p}i \"@g:{red} -fox\" DIALECT 2\n" },
            new string[] { "T-FTS-P16", "FT.TAGVALS", Docs +
                "@unordered FT.TAGVALS {p}i g\n" +
                "FT.TAGVALS {p}i t\n" +
                "FT.TAGVALS {p}i nosuch\n" },
            new string[] { "T-FTS-P17", "FT.SPELLCHECK with distances and dictionaries", Docs +
                "FT.SPELLCHECK {p}i \"helo wrld\"\n" +
                "FT.SPELLCHECK {p}i \"helo wrld\" FULLSCOREINFO\n" +
                "FT.SPELLCHECK {p}i \"hllo\" DISTANCE 2\n" +
                "FT.DICTADD {p}d1 hullo hallo\n" +
                "FT.SPELLCHECK {p}i \"hxllo\" TERMS INCLUDE {p}d1\n" +
                "FT.SPELLCHECK {p}i \"helo\" TERMS EXCLUDE {p}d1\n" +
                "FT.SPELLCHECK {p}i \"helo\" TERMS INCLUDE {p}nodict\n" +
                "FT.DICTDUMP {p}d1\n" +
                "FT.DICTDEL {p}d1 hullo nope\n" +
                "FT.DICTDUMP {p}d1\n" },
            new string[] { "T-FTS-P18", "synonyms", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT\n" +
                "FT.SYNUPDATE {p}i grp1 car automobile\n" +
                "HSET {p}d:1 t \"red car\"\n" +
                "HSET {p}d:2 t \"blue automobile\"\n" +
                "HSET {p}d:3 t \"green bicycle\"\n" +
                "FT.SEARCH {p}i car NOCONTENT\n" +
                "FT.SEARCH {p}i automobile NOCONTENT\n" +
                "@pairs FT.SYNDUMP {p}i\n" +
                "FT.SYNUPDATE {p}i grp2 bicycle bike\n" +
                "FT.SEARCH {p}i bike NOCONTENT\n" },
            new string[] { "T-FTS-P19", "aliases", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT\n" +
                "FT.CREATE {p}j PREFIX 1 {p}e: SCHEMA t TEXT\n" +
                "HSET {p}d:1 t hello\n" +
                "HSET {p}e:1 t hello\n" +
                "FT.ALIASADD {p}a {p}i\n" +
                "FT.SEARCH {p}a hello NOCONTENT\n" +
                "FT.ALIASADD {p}a {p}j\n" +
                "FT.ALIASUPDATE {p}a {p}j\n" +
                "FT.SEARCH {p}a hello NOCONTENT\n" +
                "FT.ALIASDEL {p}a\n" +
                "FT.ALIASDEL {p}a\n" +
                "FT.SEARCH {p}a hello NOCONTENT\n" +
                "FT.ALIASADD {p}i {p}j\n" +
                "FT.ALIASADD {p}b {p}nosuch\n" },
            new string[] { "T-FTS-P20", "FT.ALTER reindexes and FT.DROPINDEX with and without DD", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT\n" +
                "HSET {p}d:1 t hello n 3\n" +
                "HSET {p}d:2 t world n 9\n" +
                "FT.SEARCH {p}i \"@n:[1 5]\" NOCONTENT\n" +
                "FT.ALTER {p}i SCHEMA ADD n NUMERIC\n" +
                "FT.SEARCH {p}i \"@n:[1 5]\" NOCONTENT\n" +
                "FT.SEARCH {p}i hello NOCONTENT\n" +
                "FT.ALTER {p}i SCHEMA ADD t TEXT\n" +
                "FT.DROPINDEX {p}i\n" +
                "EXISTS {p}d:1\n" +
                "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT\n" +
                "FT.DROPINDEX {p}i DD\n" +
                "EXISTS {p}d:1 {p}d:2\n" +
                "FT.DROPINDEX {p}i\n" },
            new string[] { "T-FTS-P21", "write path: update, partial update, delete, rename, type change", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT n NUMERIC\n" +
                "HSET {p}d:1 t hello n 1\n" +
                "HSET {p}d:2 t hello n 2\n" +
                "HSET {p}d:1 t goodbye\n" +
                "FT.SEARCH {p}i hello NOCONTENT\n" +
                "FT.SEARCH {p}i goodbye\n" +
                "HDEL {p}d:2 t\n" +
                "FT.SEARCH {p}i hello NOCONTENT\n" +
                "FT.SEARCH {p}i \"@n:[2 2]\"\n" +
                "RENAME {p}d:2 {p}d:9\n" +
                "FT.SEARCH {p}i \"@n:[2 2]\" NOCONTENT\n" +
                "RENAME {p}d:9 {p}x:9\n" +
                "FT.SEARCH {p}i \"@n:[2 2]\" NOCONTENT\n" +
                "DEL {p}d:1\n" +
                "FT.SEARCH {p}i goodbye NOCONTENT\n" +
                "HSET {p}d:3 t hello\n" +
                "SET {p}d:3 notahash\n" +
                "FT.SEARCH {p}i hello NOCONTENT\n" },
            new string[] { "T-FTS-P22", "JSON documents: attributes, RETURN paths, dialect 3", "FT.CREATE {p}j ON JSON PREFIX 1 {p}j: SCHEMA $.name AS name TEXT $.age AS age NUMERIC SORTABLE $.tags[*] AS tags TAG\n" +
                "JSON.SET {p}j:1 $ \"{\\\"name\\\":\\\"alice smith\\\",\\\"age\\\":30,\\\"tags\\\":[\\\"a\\\",\\\"b\\\"]}\"\n" +
                "JSON.SET {p}j:2 $ \"{\\\"name\\\":\\\"bob smith\\\",\\\"age\\\":25,\\\"tags\\\":[\\\"b\\\"]}\"\n" +
                "FT.SEARCH {p}j smith\n" +
                "FT.SEARCH {p}j \"@tags:{a}\" NOCONTENT\n" +
                "FT.SEARCH {p}j \"@age:[26 40]\" RETURN 1 name\n" +
                "FT.SEARCH {p}j smith RETURN 1 $.tags\n" +
                "FT.SEARCH {p}j smith RETURN 1 tags\n" +
                "FT.SEARCH {p}j smith DIALECT 3\n" +
                "FT.SEARCH {p}j smith SORTBY age RETURN 2 name age\n" +
                "JSON.SET {p}j:1 $.name \"\\\"carol\\\"\"\n" +
                "FT.SEARCH {p}j smith NOCONTENT\n" +
                "FT.AGGREGATE {p}j * GROUPBY 1 @tags REDUCE COUNT 0 AS c SORTBY 2 @tags ASC\n" },
            new string[] { "T-FTS-P23", "errors: missing index, deferred argument errors, schema errors", Docs +
                "FT.SEARCH {p}nosuch hello\n" +
                "FT.SEARCH {p}nosuch hello LIMIT x y\n" +
                "FT.SEARCH {p}i hello LIMIT x y\n" +
                "FT.CREATE {p}i SCHEMA t TEXT\n" +
                "FT.INFO {p}nosuch\n" +
                "FT.DROPINDEX {p}nosuch\n" +
                "FT.AGGREGATE {p}nosuch *\n" +
                "FT.AGGREGATE {p}i * SORTBY 2 @nosuch DESC\n" +
                "FT.EXPLAIN {p}nosuch hello\n" +
                "FT.SEARCH {p}i \"@nosuch:hello\"\n" +
                "FT.SEARCH {p}i \"(hello\"\n" +
                "FT.CREATE {p}k SCHEMA\n" },
            new string[] { "T-FTS-P24", "FT.CREATE options: FILTER, SCORE, LANGUAGE, STOPWORDS, NOFREQS, payload", "FT.CREATE {p}i PREFIX 1 {p}d: FILTER \"@n>2\" SCORE 0.5 STOPWORDS 1 hello SCHEMA t TEXT n NUMERIC\n" +
                "HSET {p}d:1 t \"hello world\" n 1\n" +
                "HSET {p}d:2 t \"hello world\" n 5\n" +
                "HSET {p}d:3 t \"world peace\" n 9\n" +
                "FT.SEARCH {p}i world NOCONTENT WITHSCORES\n" +
                "FT.SEARCH {p}i hello NOCONTENT\n" +
                "FT.CREATE {p}f PREFIX 1 {p}f: LANGUAGE french SCHEMA t TEXT\n" +
                "HSET {p}f:1 t \"les chevaux mangent\"\n" +
                "FT.SEARCH {p}f cheval NOCONTENT\n" +
                "FT.CREATE {p}g PREFIX 1 {p}g: SCORE_FIELD s PAYLOAD_FIELD pl SCHEMA t TEXT\n" +
                "HSET {p}g:1 t hello s 0.2 pl abc\n" +
                "HSET {p}g:2 t hello s 0.9 pl xyz\n" +
                "FT.SEARCH {p}g hello WITHSCORES WITHPAYLOADS NOCONTENT SCORER DOCSCORE\n" },
            new string[] { "T-FTS-P25", "field options: weights, NOSTEM, NOINDEX, SORTABLE UNF, CASESENSITIVE, SEPARATOR, INDEXEMPTY, INDEXMISSING", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA a TEXT WEIGHT 5.0 NOSTEM b TEXT c TEXT NOINDEX s TEXT SORTABLE UNF g TAG CASESENSITIVE SEPARATOR ; e TAG INDEXEMPTY m TEXT INDEXMISSING\n" +
                "HSET {p}d:1 a running b \"cats\" c hidden s \"Zebra\" g \"Foo;bar\" e \"\"\n" +
                "HSET {p}d:2 a run b running c hidden s \"apple\" g \"foo\" e x m present\n" +
                "FT.SEARCH {p}i running WITHSCORES NOCONTENT\n" +
                "FT.SEARCH {p}i run NOCONTENT\n" +
                "FT.SEARCH {p}i hidden NOCONTENT\n" +
                "FT.SEARCH {p}i * SORTBY s WITHSORTKEYS NOCONTENT\n" +
                "FT.SEARCH {p}i \"@g:{Foo}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@g:{foo}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"@e:{\\\"\\\"}\" NOCONTENT DIALECT 2\n" +
                "FT.SEARCH {p}i \"ismissing(@m)\" NOCONTENT DIALECT 2\n" },
            new string[] { "T-FTS-P26", "cursors: WITHCURSOR, FT.CURSOR READ and DEL", Docs +
                "@len FT.AGGREGATE {p}i * LOAD 1 @n SORTBY 2 @n ASC WITHCURSOR COUNT 2\n" +
                "FT.CURSOR DEL {p}i 12345\n" +
                "FT.CURSOR READ {p}i 12345\n" },
            new string[] { "T-FTS-P27", "FT.CONFIG GET and SET", "FT.CONFIG GET TIMEOUT\n" +
                "FT.CONFIG GET MINPREFIX\n" +
                "FT.CONFIG GET NOSUCHOPTION\n" +
                "FT.CONFIG SET NOSUCHOPTION 1\n" +
                "FT.CONFIG SET NOGC 1\n" },
            new string[] { "T-FTS-P28", "vector KNN and range queries with PARAMS", "" },
            new string[] { "T-FTS-P29", "FT.SEARCH content: HGETALL order and missing fields", "FT.CREATE {p}i PREFIX 1 {p}d: SCHEMA t TEXT\n" +
                "HSET {p}d:1 z 1 t hello a 2\n" +
                "HSET {p}d:2 t hello\n" +
                "FT.SEARCH {p}i hello\n" +
                "FT.SEARCH {p}i hello RETURN 2 a z\n" +
                "FT.SEARCH {p}i hello RETURN 0\n" },
            new string[] { "T-FTS-P30", "attributes in queries", Docs +
                "FT.SEARCH {p}i \"(hello)=>{$weight:5.0} | world\" WITHSCORES NOCONTENT\n" +
                "FT.SEARCH {p}i \"(quick fox)=>{$slop:1; $inorder:true}\" NOCONTENT\n" +
                "FT.SEARCH {p}i \"(fox quick)=>{$slop:3; $inorder:true}\" NOCONTENT\n" },
            new string[] { "T-FTS-P31", "LIMIT pages over tied scores (PF6): one and several terms, counts, INFIELDS, then an update and a delete", "FT.CREATE {p}k PREFIX 1 {p}k: SCHEMA t TEXT u TEXT\n" +
                "HSET {p}k:01 t \"alpha beta\"\n" +
                "HSET {p}k:02 t \"alpha beta\"\n" +
                "HSET {p}k:03 t \"alpha alpha beta\"\n" +
                "HSET {p}k:04 t \"alpha gamma\"\n" +
                "HSET {p}k:05 t \"beta gamma\" u alpha\n" +
                "HSET {p}k:06 t \"alpha beta\"\n" +
                "HSET {p}k:07 t \"alpha alpha beta\"\n" +
                "HSET {p}k:08 t \"gamma delta\"\n" +
                "HSET {p}k:09 t \"alpha beta\" u alpha\n" +
                "HSET {p}k:10 t \"alpha delta\"\n" +
                "HSET {p}k:11 t \"alpha beta gamma delta\"\n" +
                "HSET {p}k:12 t \"alpha beta\"\n" +
                "FT.SEARCH {p}k alpha NOCONTENT WITHSCORES LIMIT 0 3\n" +
                "FT.SEARCH {p}k alpha NOCONTENT LIMIT 3 4\n" +
                "FT.SEARCH {p}k alpha NOCONTENT\n" +
                "FT.SEARCH {p}k alpha NOCONTENT WITHSCORES LIMIT 0 100\n" +
                "FT.SEARCH {p}k alpha LIMIT 0 0\n" +
                "FT.SEARCH {p}k alpha NOCONTENT LIMIT 50 5\n" +
                "FT.SEARCH {p}k alpha RETURN 1 t LIMIT 1 2\n" +
                "FT.SEARCH {p}k \"alpha beta\" NOCONTENT WITHSCORES LIMIT 1 4\n" +
                "FT.SEARCH {p}k \"alpha|delta\" NOCONTENT LIMIT 2 5\n" +
                "FT.SEARCH {p}k \"alpha|delta\" LIMIT 0 0\n" +
                "FT.SEARCH {p}k \"@u:alpha\" NOCONTENT WITHSCORES\n" +
                "FT.SEARCH {p}k alpha INFIELDS 1 u NOCONTENT LIMIT 0 1\n" +
                "HSET {p}k:02 t \"alpha delta\"\n" +
                "FT.SEARCH {p}k alpha NOCONTENT LIMIT 0 6\n" +
                "DEL {p}k:01\n" +
                "FT.SEARCH {p}k alpha NOCONTENT LIMIT 0 6\n" +
                "FT.SEARCH {p}k alpha NOCONTENT LIMIT 6 6\n" +
                "FT.SEARCH {p}k alpha LIMIT 0 0\n" },
            new string[] { "T-FTS-P32", "tags with punctuation: escaped hyphens, spaces, other punctuation, CASESENSITIVE, affixes, PARAMS", TagPunctuation() }
        };

        #endregion

        #region Private-Methods

        private static string TagPunctuation()
        {
            // Tag values are split only on the separator, so "cold-chain" is one tag; the query escapes the hyphen
            // only so the parser reads it as part of the tag. Index i lower-cases, index j is CASESENSITIVE.
            StringBuilder sb = new StringBuilder();
            sb.Append("FT.CREATE {p}i PREFIX 1 {p}i: SCHEMA c TAG\n");
            sb.Append("FT.CREATE {p}j PREFIX 1 {p}j: SCHEMA c TAG CASESENSITIVE\n");

            // Before the first document the field has no tag index, and Redis prints the values as parsed.
            sb.Append("FT.EXPLAIN {p}i '@c:{Cold\\-Chain | Dry\\ Goods | Co\\-ld*}'\n");
            sb.Append("FT.EXPLAIN {p}i '@c:{$v}' PARAMS 2 v Pa\\-x DIALECT 2\n");
            foreach (string p in new string[] { "i", "j" })
            {
                sb.Append("HSET {p}" + p + ":1 c \"cold-chain,Dry Goods\"\n");
                sb.Append("HSET {p}" + p + ":2 c \"a.b@c:d,x/y+z\"\n");
                sb.Append("HSET {p}" + p + ":3 c \"Cold-Chain\"\n");
                sb.Append("HSET {p}" + p + ":4 c cold\n");
            }
            string[] queries = new string[]
            {
                "@c:{cold\\-chain}", "@c:{Cold\\-Chain}", "@c:{dry\\ goods}", "@c:{Dry\\ Goods}", "@c:{a\\.b\\@c\\:d}",
                "@c:{x\\/y\\+z}", "@c:{cold\\-*}", "@c:{*\\-chain}", "@c:{*old\\-ch*}", "@c:{cold\\-chain | cold}",
                "-@c:{cold\\-chain}", "@c:{cold-chain}"
            };
            foreach (string index in new string[] { "i", "j" })
            {
                foreach (string q in queries)
                {
                    sb.Append("FT.SEARCH {p}" + index + " '" + q + "' NOCONTENT\n");
                    sb.Append("FT.SEARCH {p}" + index + " '" + q + "' NOCONTENT DIALECT 2\n");
                }
                sb.Append("FT.SEARCH {p}" + index + " '@c:{\"cold-chain\"}' NOCONTENT DIALECT 2\n");
                sb.Append("FT.SEARCH {p}" + index + " '@c:{$v}' NOCONTENT PARAMS 2 v cold-chain DIALECT 2\n");
                sb.Append("FT.EXPLAIN {p}" + index + " '@c:{Cold\\-Chain | Dry\\ Goods | Co\\-ld* | a\\\\b}'\n");
                sb.Append("FT.EXPLAIN {p}" + index + " '@c:{$v}' PARAMS 2 v Pa\\-x DIALECT 2\n");
            }

            // The tag index outlives the documents that created it.
            sb.Append("DEL {p}i:1 {p}i:2 {p}i:3 {p}i:4\n");
            sb.Append("FT.EXPLAIN {p}i '@c:{Cold\\-Chain}'\n");
            sb.Append("FT.SEARCH {p}i '@c:{cold\\-chain}' NOCONTENT\n");
            return sb.ToString();
        }

        #endregion
    }
}
