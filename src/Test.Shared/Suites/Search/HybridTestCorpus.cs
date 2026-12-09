namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// The index of the hybrid pre-filter cases (PF8): a text field, a tag field (some documents with two tags), a
    /// case-sensitive tag field, a numeric field (some documents with two values, some with none), and a 4-dimension
    /// FLOAT32 L2 vector whose coordinates come from a small grid, so many documents share a distance. A few
    /// documents have no vector. The corpus remembers each key's vector for the ground truth.
    /// </summary>
    internal sealed class HybridTestCorpus
    {
        #region Internal-Members

        /// <summary>
        /// The index.
        /// </summary>
        internal MemorySearchIndex Index { get; }

        /// <summary>
        /// Each indexed key's vector blob (keys without a vector are absent).
        /// </summary>
        internal Dictionary<string, byte[]> Vectors { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        private static readonly string[] _Words = new string[] { "alpha", "beta", "gamma", "delta" };

        private readonly bool _MultiValued;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Build a corpus of random documents.
        /// </summary>
        /// <param name="count">Documents.</param>
        /// <param name="seed">Random seed.</param>
        internal HybridTestCorpus(int count, int seed) : this(count, seed, true)
        {
        }

        /// <summary>
        /// Build a corpus of random documents.
        /// </summary>
        /// <param name="count">Documents.</param>
        /// <param name="seed">Random seed.</param>
        /// <param name="multiValued">Whether some documents get two numeric values (otherwise each has at most one,
        /// so an intersection evaluates its numeric range against its other children's documents).</param>
        internal HybridTestCorpus(int count, int seed, bool multiValued)
        {
            _MultiValued = multiValued;
            Index = new MemorySearchIndex(Definition());
            Random random = new Random(seed);
            for (int i = 0; i < count; i++) Put(i, random);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The key of document <paramref name="i"/>.
        /// </summary>
        /// <param name="i">Number.</param>
        /// <returns>Key.</returns>
        internal static string Key(int i)
        {
            return "pf8:" + i.ToString("D4", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Index (or re-index) document <paramref name="i"/> with random values.
        /// </summary>
        /// <param name="i">Number.</param>
        /// <param name="random">Random source.</param>
        internal void Put(int i, Random random)
        {
            string key = Key(i);
            HybridTestDocument doc = new HybridTestDocument(key);
            List<string> words = new List<string>();
            int n = 1 + random.Next(3);
            for (int w = 0; w < n; w++) words.Add(_Words[random.Next(_Words.Length)]);
            doc.Add("t", SearchFieldValue.FromString(String.Join(" ", words)));
            int tags = random.Next(20);
            if (tags > 0)
            {
                string c = "c" + random.Next(10).ToString(CultureInfo.InvariantCulture);
                if (tags < 5) c += ",c" + random.Next(10).ToString(CultureInfo.InvariantCulture);
                if (tags == 19) c = "cx";
                doc.Add("c", SearchFieldValue.FromString(c));
            }
            if (random.Next(2) == 0) doc.Add("g", SearchFieldValue.FromString("G" + random.Next(3).ToString(CultureInfo.InvariantCulture)));
            int nums = random.Next(20);
            if (nums > 0) doc.Add("p", SearchFieldValue.FromString(random.Next(100).ToString(CultureInfo.InvariantCulture)));
            if (_MultiValued && nums > 0 && nums < 3) doc.Add("p", SearchFieldValue.FromString(random.Next(100).ToString(CultureInfo.InvariantCulture)));
            float[]? vector = null;
            if (random.Next(25) > 0)
            {
                vector = new float[4];
                for (int d = 0; d < 4; d++) vector[d] = random.Next(3);
            }
            Upsert(doc, vector);
        }

        /// <summary>
        /// Index (or re-index) document <paramref name="i"/> with the given values.
        /// </summary>
        /// <param name="i">Number.</param>
        /// <param name="text">Text.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="number">Number.</param>
        /// <param name="vector">Vector.</param>
        internal void PutFixed(int i, string text, string tag, string number, float[] vector)
        {
            HybridTestDocument doc = new HybridTestDocument(Key(i));
            doc.Add("t", SearchFieldValue.FromString(text));
            doc.Add("c", SearchFieldValue.FromString(tag));
            doc.Add("p", SearchFieldValue.FromString(number));
            Upsert(doc, vector);
        }

        /// <summary>
        /// Remove document <paramref name="i"/>.
        /// </summary>
        /// <param name="i">Number.</param>
        internal void Remove(int i)
        {
            Index.Remove(Key(i));
            Vectors.Remove(Key(i));
        }

        /// <summary>
        /// A FLOAT32 vector blob.
        /// </summary>
        /// <param name="values">Values.</param>
        /// <returns>Blob.</returns>
        internal static byte[] Blob(float[] values)
        {
            byte[] blob = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++) BitConverter.TryWriteBytes(new Span<byte>(blob, i * 4, 4), values[i]);
            return blob;
        }

        #endregion

        #region Private-Methods

        private void Upsert(HybridTestDocument doc, float[]? vector)
        {
            Vectors.Remove(doc.Key);
            if (vector != null)
            {
                byte[] blob = Blob(vector);
                doc.Add("v", SearchFieldValue.FromBytes(blob));
                Vectors[doc.Key] = blob;
            }
            string? error;
            long id = Index.Upsert(doc, out error);
            if (id == 0) throw new InvalidOperationException("indexing " + doc.Key + " failed: " + error);
        }

        private static SearchIndexDefinition Definition()
        {
            SearchIndexDefinition def = new SearchIndexDefinition();
            def.Name = "pf8";
            def.Prefixes.Add("pf8:");
            def.Fields.Add(Field("t", 0, SearchFieldTypeEnum.Text, 0));
            def.Fields.Add(Field("c", 1, SearchFieldTypeEnum.Tag, -1));
            SearchFieldDefinition g = Field("g", 2, SearchFieldTypeEnum.Tag, -1);
            g.CaseSensitive = true;
            def.Fields.Add(g);
            def.Fields.Add(Field("p", 3, SearchFieldTypeEnum.Numeric, -1));
            SearchFieldDefinition v = Field("v", 4, SearchFieldTypeEnum.Vector, -1);
            v.VectorAlgorithm = "FLAT";
            v.VectorType = "FLOAT32";
            v.VectorDimension = 4;
            v.VectorDistanceMetric = "L2";
            def.Fields.Add(v);
            return def;
        }

        private static SearchFieldDefinition Field(string name, int index, SearchFieldTypeEnum type, int textId)
        {
            SearchFieldDefinition f = new SearchFieldDefinition();
            f.Name = name;
            f.Path = name;
            f.Index = index;
            f.Type = type;
            f.TextFieldId = textId;
            return f;
        }

        #endregion
    }
}
