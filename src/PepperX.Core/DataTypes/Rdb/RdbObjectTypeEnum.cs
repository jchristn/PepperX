namespace PepperX.Core.DataTypes.Rdb
{
    /// <summary>
    /// RDB object type bytes (<c>rdb.h</c>, Redis 8.12.1, RDB version 17): the first byte of a <c>DUMP</c> payload,
    /// naming the value's type and encoding.
    /// </summary>
    public enum RdbObjectTypeEnum : byte
    {
        /// <summary>String (any length, integer or LZF forms).</summary>
        String = 0,

        /// <summary>List of plain strings (before quicklists).</summary>
        List = 1,

        /// <summary>Set of plain strings (hashtable).</summary>
        Set = 2,

        /// <summary>Sorted set with scores as text (before RDB version 8).</summary>
        SortedSet = 3,

        /// <summary>Hash of plain field, value strings (hashtable).</summary>
        Hash = 4,

        /// <summary>Sorted set with binary double scores (skiplist or B+ tree encoding).</summary>
        SortedSet2 = 5,

        /// <summary>Module value from Redis 4.0 release candidates (refused).</summary>
        ModulePreGa = 6,

        /// <summary>Module value with opcode annotations.</summary>
        Module2 = 7,

        /// <summary>Hash as a zipmap (Redis 2.4 and older).</summary>
        HashZipmap = 9,

        /// <summary>List as a ziplist.</summary>
        ListZiplist = 10,

        /// <summary>Set as an intset.</summary>
        SetIntset = 11,

        /// <summary>Sorted set as a ziplist.</summary>
        SortedSetZiplist = 12,

        /// <summary>Hash as a ziplist.</summary>
        HashZiplist = 13,

        /// <summary>List as a quicklist of ziplists.</summary>
        ListQuicklist = 14,

        /// <summary>Stream, version 1.</summary>
        StreamListpacks = 15,

        /// <summary>Hash as a listpack.</summary>
        HashListpack = 16,

        /// <summary>Sorted set as a listpack.</summary>
        SortedSetListpack = 17,

        /// <summary>List as a quicklist of listpack or plain nodes (what Redis 7 and later write).</summary>
        ListQuicklist2 = 18,

        /// <summary>Stream, version 2 (first id, greatest deleted id, entries added, group entries read).</summary>
        StreamListpacks2 = 19,

        /// <summary>Set as a listpack.</summary>
        SetListpack = 20,

        /// <summary>Stream, version 3 (consumer active time).</summary>
        StreamListpacks3 = 21,

        /// <summary>Hash with field expiry, hashtable, absolute TTLs (7.4 release candidates).</summary>
        HashMetadataPreGa = 22,

        /// <summary>Hash with field expiry, listpack, no minimum expiry header (7.4 release candidates).</summary>
        HashListpackExPreGa = 23,

        /// <summary>Hash with field expiry, hashtable.</summary>
        HashMetadata = 24,

        /// <summary>Hash with field expiry, listpack of field, value, TTL triples.</summary>
        HashListpackEx = 25,

        /// <summary>Stream, version 4 (idempotent producer state).</summary>
        StreamListpacks4 = 26,

        /// <summary>Stream, version 5 (negatively acknowledged entries); what Redis 8.12 writes.</summary>
        StreamListpacks5 = 27,

        /// <summary>Array value (the excluded <c>AR*</c> type; refused).</summary>
        Array = 28,

        /// <summary>Hash on a field template, values as a listpack (self-contained form).</summary>
        HashTemplateListpack = 29,

        /// <summary>Hash on a field template by reference (RDB files only; refused in a payload).</summary>
        HashTemplateListpackRef = 30,

        /// <summary>Hash on a field template, values as strings (self-contained form).</summary>
        HashTemplateArray = 31,

        /// <summary>Hash on a field template by reference (RDB files only; refused in a payload).</summary>
        HashTemplateArrayRef = 32,

        /// <summary>Bitmap string as a 64-bit Roaring bitmap (<c>bitmap-default-roaring</c>).</summary>
        Bitmap = 33,

        /// <summary>Set with member expiry, listpack of member, TTL pairs.</summary>
        SetListpackEx = 34,

        /// <summary>Set with member expiry, hashtable.</summary>
        SetMetadata = 35,

        /// <summary>GCRA rate limiter (not built into Redis 8.12.1 by default; refused).</summary>
        Gcra = 36
    }
}
