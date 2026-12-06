namespace Test.Shared.Suites.Search
{
    using PepperX.Core.Enums;

    /// <summary>
    /// T-FTS vector parity scripts (binary vector arguments, so built in code).
    /// </summary>
    internal static class FtsVectorScripts
    {
        #region Internal-Methods

        /// <summary>
        /// KNN, range, and hybrid (prefiltered) vector queries over FLAT and HNSW fields.
        /// </summary>
        /// <returns>Script.</returns>
        internal static RedisScript Knn()
        {
            RedisScript s = new RedisScript("T-FTS-P28");
            s.AddLine("FT.CREATE {p}v PREFIX 1 {p}v: SCHEMA t TEXT g TAG v VECTOR FLAT 6 TYPE FLOAT32 DIM 2 DISTANCE_METRIC L2 h VECTOR HNSW 6 TYPE FLOAT32 DIM 2 DISTANCE_METRIC COSINE");
            float[][] points = new float[][]
            {
                new float[] { 1, 0 }, new float[] { 0, 1 }, new float[] { 1, 1 }, new float[] { 2, 2 }, new float[] { -1, 0.5f }, new float[] { 0.2f, 0.1f }
            };
            for (int i = 0; i < points.Length; i++)
            {
                string key = "{p}v:" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                byte[] blob = FtsKit.Vec(points[i]);
                s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("HSET"), FtsKit.B(key), FtsKit.B("t"), FtsKit.B(i % 2 == 0 ? "even doc" : "odd doc"),
                    FtsKit.B("g"), FtsKit.B(i % 2 == 0 ? "e" : "o"), FtsKit.B("v"), blob, FtsKit.B("h"), blob);
            }
            byte[] q = FtsKit.Vec(1, 0.2f);
            s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("FT.SEARCH"), FtsKit.B("{p}v"), FtsKit.B("*=>[KNN 3 @v $q]"), FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), q,
                FtsKit.B("RETURN"), FtsKit.B("1"), FtsKit.B("__v_score"), FtsKit.B("DIALECT"), FtsKit.B("2"));
            s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("FT.SEARCH"), FtsKit.B("{p}v"), FtsKit.B("*=>[KNN 2 @h $q AS dist]"), FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), q,
                FtsKit.B("SORTBY"), FtsKit.B("dist"), FtsKit.B("RETURN"), FtsKit.B("1"), FtsKit.B("dist"), FtsKit.B("DIALECT"), FtsKit.B("2"));
            s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("FT.SEARCH"), FtsKit.B("{p}v"), FtsKit.B("(@g:{e})=>[KNN 2 @v $q]"), FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), q,
                FtsKit.B("NOCONTENT"), FtsKit.B("DIALECT"), FtsKit.B("2"));
            s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("FT.SEARCH"), FtsKit.B("{p}v"), FtsKit.B("@v:[VECTOR_RANGE 0.5 $q]"), FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), q,
                FtsKit.B("NOCONTENT"), FtsKit.B("DIALECT"), FtsKit.B("2"));
            s.AddBinary(RedisCompareModeEnum.Exact, FtsKit.B("FT.SEARCH"), FtsKit.B("{p}v"), FtsKit.B("*=>[KNN 2 @v $q]"), FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), FtsKit.Vec(1),
                FtsKit.B("NOCONTENT"), FtsKit.B("DIALECT"), FtsKit.B("2"));
            s.AddBinary(RedisCompareModeEnum.Length, FtsKit.B("FT.HYBRID"), FtsKit.B("{p}v"), FtsKit.B("SEARCH"), FtsKit.B("even"), FtsKit.B("VSIM"), FtsKit.B("@v"), FtsKit.B("$q"),
                FtsKit.B("PARAMS"), FtsKit.B("2"), FtsKit.B("q"), q);
            return s;
        }

        #endregion
    }
}
