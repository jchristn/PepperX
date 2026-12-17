namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using PepperX.Core.Memory;

    /// <summary>
    /// The hash fields that an index definition reads: those of its schema, the language, score, and payload fields, and what its
    /// <c>FILTER</c> uses. A write to a hash with many fields loads only these.
    /// </summary>
    internal sealed class SearchHashFields
    {
        #region Internal-Members

        /// <summary>The definition.</summary>
        internal SearchIndexDefinition Definition { get; }

        /// <summary>The fields, or null when a name is not valid UTF-8: such a name cannot be turned back into its bytes.</summary>
        internal List<ByteKey>? Names { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="definition">Index definition.</param>
        /// <param name="filter">The parsed <c>FILTER</c>, or null.</param>
        internal SearchHashFields(SearchIndexDefinition definition, ApplyExpression? filter)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SearchFieldDefinition field in definition.Fields) names.Add(field.Path);
            if (definition.LanguageField != null) names.Add(definition.LanguageField);
            names.Add(definition.ScoreField ?? "__score");
            names.Add(definition.PayloadField ?? "__payload");
            if (filter != null) names.UnionWith(filter.Properties);
            List<ByteKey> keys = new List<ByteKey>(names.Count);
            foreach (string name in names)
            {
                if (name.Contains('\uFFFD')) return;
                keys.Add(new ByteKey(Encoding.UTF8.GetBytes(name)));
            }
            Names = keys;
        }

        #endregion
    }
}
