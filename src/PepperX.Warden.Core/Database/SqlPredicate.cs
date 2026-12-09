namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A <c>WHERE</c> predicate assembled from typed filter members: clauses joined with <c>AND</c>, each value bound as
    /// a parameter, never concatenated. Column names come only from code, never from input. Not thread-safe; build one
    /// per call.
    /// </summary>
    public class SqlPredicate
    {
        /// <summary>
        /// The predicate text, or empty when there are no clauses. Never null.
        /// </summary>
        public string Text
        {
            get
            {
                return _Clauses.Count == 0 ? String.Empty : String.Join(" AND ", _Clauses);
            }
        }

        /// <summary>
        /// Parameter values, keyed without the leading <c>@</c>. Never null.
        /// </summary>
        public Dictionary<string, object?> Parameters { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

        private readonly List<string> _Clauses = new List<string>();

        /// <summary>
        /// Add a clause.
        /// </summary>
        /// <param name="clause">Clause text using <c>@name</c> parameters.</param>
        /// <returns>This predicate.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="clause"/> is null or empty.</exception>
        public SqlPredicate Add(string clause)
        {
            if (String.IsNullOrWhiteSpace(clause)) throw new ArgumentNullException(nameof(clause));
            _Clauses.Add("(" + clause + ")");
            return this;
        }

        /// <summary>
        /// Add a parameter value.
        /// </summary>
        /// <param name="name">Name without the <c>@</c>.</param>
        /// <param name="value">Value.</param>
        /// <returns>This predicate.</returns>
        public SqlPredicate With(string name, object? value)
        {
            Parameters[name] = value;
            return this;
        }

        /// <summary>
        /// Add an equality clause when the value is not null.
        /// </summary>
        /// <param name="column">Column name (from code).</param>
        /// <param name="parameter">Parameter name without the <c>@</c>.</param>
        /// <param name="value">Value, or null to add nothing.</param>
        /// <returns>This predicate.</returns>
        public SqlPredicate Equal(string column, string parameter, object? value)
        {
            if (value == null) return this;
            Add(column + " = @" + parameter);
            return With(parameter, value);
        }

        /// <summary>
        /// The predicate as a <c>WHERE</c> clause with a leading space, or empty.
        /// </summary>
        /// <returns>The clause. Never null.</returns>
        public string Where()
        {
            string text = Text;
            return text.Length == 0 ? String.Empty : " WHERE " + text;
        }

        /// <summary>
        /// Bind every parameter to a statement.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <returns>The statement.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="statement"/> is null.</exception>
        public SqlStatement Bind(SqlStatement statement)
        {
            ArgumentNullException.ThrowIfNull(statement);
            foreach (KeyValuePair<string, object?> p in Parameters) statement.With(p.Key, p.Value);
            return statement;
        }

        /// <summary>
        /// Bind every parameter to an enumeration plan.
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="plan"/> is null.</exception>
        public EnumerationPlan Bind(EnumerationPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            foreach (KeyValuePair<string, object?> p in Parameters) plan.With(p.Key, p.Value);
            return plan;
        }
    }
}
